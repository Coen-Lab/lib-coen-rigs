using System;
using System.Threading;
using CoenRigs.Tests;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CoenRigs.Devices.Tests
{
    /// <summary>OwnProcess, which the projector window tests run in: a crash there fails one test, and the run goes on.</summary>
    [TestClass]
    public class OwnProcessTests
    {
        [TestMethod]
        public void ACrashOnAnotherThreadFailsTheOneTestQuotingIt()
        {
            var failed = Assert.ThrowsException<AssertFailedException>(() => OwnProcess.Run(typeof(OwnProcessChecks), nameof(OwnProcessChecks.CrashOnAnotherThread)));
            StringAssert.Contains(failed.Message, "OwnProcessChecks.CrashOnAnotherThread's own process crashed");
            StringAssert.Contains(failed.Message, "Unhandled on the thread 'Render': System.InvalidOperationException: the render thread's error");
        }

        [TestMethod]
        public void AFailedOrInconclusiveBodyIsTheTestsResult()
        {
            var failed = Assert.ThrowsException<AssertFailedException>(() => OwnProcess.Run(typeof(OwnProcessChecks), nameof(OwnProcessChecks.Fails)));
            StringAssert.Contains(failed.Message, "the check's own words");
            var inconclusive = Assert.ThrowsException<AssertInconclusiveException>(() => OwnProcess.Run(typeof(OwnProcessChecks), nameof(OwnProcessChecks.NoWindowHere)));
            StringAssert.Contains(inconclusive.Message, "no window here");
            OwnProcess.Run(typeof(OwnProcessChecks), nameof(OwnProcessChecks.Passes));
        }
    }

    /// <summary>OwnProcessTests' bodies, each run in a process of its own.</summary>
    public class OwnProcessChecks
    {
        public void CrashOnAnotherThread()
        {
            var render = new Thread(() => throw new InvalidOperationException("the render thread's error")) { Name = "Render" };
            render.Start();
            render.Join();
            Thread.Sleep(10000);
        }

        public void Fails() { Assert.Fail("the check's own words"); }

        public void NoWindowHere() { Assert.Inconclusive("no window here"); }

        public void Passes() { }
    }
}
