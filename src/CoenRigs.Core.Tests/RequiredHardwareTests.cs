using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using CoenRigs.Tests;

namespace CoenRigs.Core.Tests
{
    /// <summary>RequiredHardware: a hardware test that cannot run is skipped as in CI, and failed at a release.</summary>
    [TestClass]
    public class RequiredHardwareTests
    {
        // The variable is the process's, so this test runs alone.
        [DoNotParallelize]
        [TestMethod]
        public void AMissingRequirementIsSkippedUnlessTheReleaseRequiresIt()
        {
            var was = Environment.GetEnvironmentVariable(RequiredHardware.Variable);
            try
            {
                Environment.SetEnvironmentVariable(RequiredHardware.Variable, null);
                Assert.ThrowsException<AssertInconclusiveException>(() => RequiredHardware.Missing("No display here."));
                Environment.SetEnvironmentVariable(RequiredHardware.Variable, "1");
                var failed = Assert.ThrowsException<AssertFailedException>(() => RequiredHardware.Missing("No display here."));
                StringAssert.Contains(failed.Message, "No display here. (COENRIGS_REQUIRE_HARDWARE is 1");
            }
            finally
            {
                Environment.SetEnvironmentVariable(RequiredHardware.Variable, was);
            }
        }
    }
}
