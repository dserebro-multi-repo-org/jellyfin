using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests
{
    /// <summary>
    /// Records every HTTP exchange the running test makes as an <c>http</c> observation in
    /// <c>$VERDICT_ARTIFACTS/&lt;test&gt;/evidence.jsonl</c>. Does nothing when <c>VERDICT_ARTIFACTS</c> is not set.
    /// </summary>
    public static partial class VerdictEvidence
    {
        private const int MaxBodyLength = 64 * 1024;

        private static readonly HashSet<string> _redactedHeaders = new(StringComparer.OrdinalIgnoreCase)
        {
            "Authorization", "Cookie", "Set-Cookie", "X-Emby-Authorization", "X-Emby-Token", "X-MediaBrowser-Token", "X-Api-Key"
        };

        private static readonly Lock _lock = new();

        private static volatile string? _currentTest;

        /// <summary>
        /// Gets or sets the display name of the running test. The server pipeline runs outside the test's execution
        /// context, so <see cref="TestContext"/> is empty there. Tests do not run in parallel in this assembly.
        /// </summary>
        public static string? CurrentTest
        {
            get => _currentTest;
            set => _currentTest = value;
        }

        /// <summary>
        /// Adds the recording middleware as the first step of the request pipeline.
        /// </summary>
        /// <param name="services">The service collection of the test host.</param>
        public static void Register(IServiceCollection services)
        {
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("VERDICT_ARTIFACTS")))
            {
                services.AddSingleton<IStartupFilter, Filter>();
            }
        }

        private static async Task Record(HttpContext context, Func<Task> next)
        {
            var root = Environment.GetEnvironmentVariable("VERDICT_ARTIFACTS");
            var test = CurrentTest;
            if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(test) || context.WebSockets.IsWebSocketRequest)
            {
                await next().ConfigureAwait(false);
                return;
            }

            context.Request.EnableBuffering();
            string? requestBody = null;
            using (var reader = new StreamReader(context.Request.Body, Encoding.UTF8, leaveOpen: true))
            {
                requestBody = await reader.ReadToEndAsync().ConfigureAwait(false);
                context.Request.Body.Position = 0;
            }

            var original = context.Response.Body;
            await using var buffer = new MemoryStream();
            context.Response.Body = buffer;
            var stopwatch = Stopwatch.StartNew();
            try
            {
                await next().ConfigureAwait(false);
            }
            finally
            {
                stopwatch.Stop();
                buffer.Position = 0;
                await buffer.CopyToAsync(original).ConfigureAwait(false);
                context.Response.Body = original;
                Write(root, test, context, requestBody, buffer.ToArray(), stopwatch.ElapsedMilliseconds);
            }
        }

        private static void Write(string root, string test, HttpContext context, string? requestBody, byte[] responseBody, long ms)
        {
            try
            {
                var data = new
                {
                    method = context.Request.Method,
                    url = context.Request.Path + context.Request.QueryString,
                    status = context.Response.StatusCode,
                    ms,
                    request = new { headers = Headers(context.Request.Headers), body = Cut(requestBody) },
                    response = new { headers = Headers(context.Response.Headers), body = Cut(Encoding.UTF8.GetString(responseBody)) }
                };
                var line = JsonSerializer.Serialize(new { v = 1, kind = "http", data, t = DateTime.UtcNow.ToString("O") });
                var folder = Path.Combine(root, UnsafeChars().Replace(test, "_"));
                lock (_lock)
                {
                    Directory.CreateDirectory(folder);
                    File.AppendAllText(Path.Combine(folder, "evidence.jsonl"), line + "\n", new UTF8Encoding(false));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Evidence is best effort and must never change a test's outcome.
            }
        }

        private static Dictionary<string, string> Headers(IHeaderDictionary headers)
            => headers.ToDictionary(
                h => h.Key,
                h => _redactedHeaders.Contains(h.Key) ? "[redacted]" : h.Value.ToString(),
                StringComparer.OrdinalIgnoreCase);

        private static string? Cut(string? body)
            => body is not null && body.Length > MaxBodyLength
                ? body[..MaxBodyLength] + $"... [cut {body.Length - MaxBodyLength} chars]"
                : body;

        [GeneratedRegex("[^A-Za-z0-9_.@-]+")]
        private static partial Regex UnsafeChars();

        private sealed class Filter : IStartupFilter
        {
            public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
                => app =>
                {
                    app.Use(Record);
                    next(app);
                };
        }
    }
}
