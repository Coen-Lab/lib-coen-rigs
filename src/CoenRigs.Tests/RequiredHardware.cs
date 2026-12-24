using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CoenRigs.Tests
{
    /// <summary>
    /// A test that cannot run on this PC for want of what a rig has (the Spinnaker SDK, a display with OpenGL 3.3, ffmpeg):
    /// skipped (Inconclusive) as in CI, but failed when <see cref="Variable"/> is 1, which scripts\release.ps1 sets, so a
    /// release never passes on tests that did not run.
    /// </summary>
    public static class RequiredHardware
    {
        /// <summary>The environment variable that makes a missing requirement a failure.</summary>
        public const string Variable = "COENRIGS_REQUIRE_HARDWARE";

        /// <summary>Ends the test: failed, saying <paramref name="why"/>, when <see cref="Variable"/> is 1, else inconclusive.</summary>
        public static void Missing(string why)
        {
            if (Environment.GetEnvironmentVariable(Variable) == "1") Assert.Fail(why + " (" + Variable + " is 1: a release runs every test, so run it on a PC that has this)");
            Assert.Inconclusive(why);
        }
    }
}
