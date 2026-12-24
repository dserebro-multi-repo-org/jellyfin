using System;
using System.Reflection;
using Jellyfin.Server.Integration.Tests;
using Xunit.v3;

[assembly: VerdictTestTracker]

namespace Jellyfin.Server.Integration.Tests
{
    /// <summary>
    /// Tells <see cref="VerdictEvidence"/> which test is running.
    /// </summary>
    [AttributeUsage(AttributeTargets.Assembly)]
    public sealed class VerdictTestTrackerAttribute : BeforeAfterTestAttribute
    {
        /// <inheritdoc />
        public override void Before(MethodInfo methodUnderTest, IXunitTest test)
            => VerdictEvidence.CurrentTest = test.TestDisplayName;

        /// <inheritdoc />
        public override void After(MethodInfo methodUnderTest, IXunitTest test)
            => VerdictEvidence.CurrentTest = null;
    }
}
