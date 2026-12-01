using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace OpenRigs.Zapit.Tests
{
    // The Zapit camera's frame rate from its experiment .pfs, as BLUE-OPTO-2's (1 Dec 2026) writes these lines.
    [TestClass]
    public class ZapitFrameRateTests
    {
        static string Pfs(string trigger = "Off", string enable = "1", string rate = "30.00030", string exposure = "30000.0") =>
            "# {05D8C294-F295-4dfb-9D01-096BD04049F4}\r\n# GenApi persistence file (version 3.5.0)\r\n" +
            $"ExposureTime\t{exposure}\r\n" +
            "TriggerMode\t{TriggerSelector=FrameBurstStart}\tOff\r\n" +
            $"TriggerMode\t{{TriggerSelector=FrameStart}}\t{trigger}\r\n" +
            $"AcquisitionFrameRateEnable\t{enable}\r\n" +
            $"AcquisitionFrameRate\t{rate}\r\n";

        static string Refusal(string pfs) =>
            Assert.ThrowsException<InvalidOperationException>(() => ZapitFrameRate.Read("Zapit-Experiment.pfs", pfs)).Message;

        [TestMethod]
        public void AFreeRunningCameraRecordsAtItsAcquisitionFrameRate() =>
            Assert.AreEqual(30.0003, ZapitFrameRate.Read("Zapit-Experiment.pfs", Pfs()), 1e-9);

        [TestMethod]
        public void ATriggeredCameraStopsTheWorkflow() => StringAssert.Contains(Refusal(Pfs(trigger: "On")), "TriggerMode On");

        [TestMethod]
        public void AFrameRateLeftOffStopsTheWorkflow() => StringAssert.Contains(Refusal(Pfs(enable: "0")), "does not enable AcquisitionFrameRate");

        [TestMethod]
        public void AZeroFrameRateStopsTheWorkflow() => StringAssert.Contains(Refusal(Pfs(rate: "0")), "no AcquisitionFrameRate above 0");

        [TestMethod]
        public void AnExposureLongerThanAFrameStopsTheWorkflow() =>
            StringAssert.Contains(Refusal(Pfs(exposure: "40000.0")), "ExposureTime of 40000 us, longer than one frame");
    }
}
