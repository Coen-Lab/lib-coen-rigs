using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using CoenRigs.Core;
using CoenRigs.Devices.Rigs;

namespace CoenRigs.Zapit.Tests
{
    // The Zapit camera's frame rate: its experiment .pfs (written as a Basler USB camera's .pfs writes these lines) says
    // whether the board triggers it (its trigger's frequency) or it runs on its own (the .pfs's AcquisitionFrameRate).
    [TestClass]
    public class ZapitFrameRateTests
    {
        const string Trigger = "    cameraTriggerController: { trigger0Enabled: true, trigger0Frequency: 50, trigger1Enabled: false, trigger1Frequency: 60 }\n";
        const string Others = "    wiring:\n      DO0: { device: CameraTrigger, targets: [Camera-Face] }\n";
        const string WithZapit = "    wiring:\n      DO0: { device: CameraTrigger, targets: [Camera-Face, Camera-Zapit] }\n";

        static string Pfs(string trigger = "Off", string enable = "1", string rate = "30.00030", string exposure = "30000.0",
                          string burst = "Off", string auto = "Off", string source = "Line1") =>
            "# {05D8C294-F295-4dfb-9D01-096BD04049F4}\r\n# GenApi persistence file (version 3.5.0)\r\n" +
            $"ExposureAuto\t{auto}\r\n" +
            $"ExposureTime\t{exposure}\r\n" +
            $"TriggerMode\t{{TriggerSelector=FrameBurstStart}}\t{burst}\r\n" +
            $"TriggerMode\t{{TriggerSelector=FrameStart}}\t{trigger}\r\n" +
            "TriggerSource\t{TriggerSelector=FrameBurstStart}\tLine1\r\n" +
            $"TriggerSource\t{{TriggerSelector=FrameStart}}\t{source}\r\n" +
            $"AcquisitionFrameRateEnable\t{enable}\r\n" +
            $"AcquisitionFrameRate\t{rate}\r\n";

        static double Rate(string pfs, string wiring = Others)
        {
            var rig = PylonCameraEntryTests.Deserialize("behaviorBoard:\n  main:\n    portName: COM1\n" + wiring + Trigger);
            var board = new NamedDevice<BehaviorBoard>("BehaviorBoard-Main", RigDevice.Find(rig.BehaviorBoard, "BehaviorBoard-Main"));
            return ZapitFrameRate.Read("Zapit-Experiment.pfs", pfs, board);
        }

        static string Refusal(string pfs, string wiring = Others) =>
            Assert.ThrowsException<InvalidOperationException>(() => Rate(pfs, wiring)).Message;

        [TestMethod]
        public void AFreeRunningCameraRecordsAtItsAcquisitionFrameRate() => Assert.AreEqual(30.0003, Rate(Pfs()), 1e-9);

        [TestMethod]
        public void ATriggeredCameraRecordsAtItsTriggersFrequency()
        {
            Assert.AreEqual(50, Rate(Pfs(trigger: "On", exposure: "15000.0", enable: "0"), WithZapit));
            Assert.AreEqual(50, Rate(Pfs(burst: "On", exposure: "15000.0", enable: "0") + "AcquisitionBurstFrameCount\t1\r\n", WithZapit),
                "any TriggerMode On is triggered");
            StringAssert.Contains(Refusal(Pfs(burst: "On", exposure: "15000.0", enable: "0") + "AcquisitionBurstFrameCount\t2\r\n", WithZapit),
                "AcquisitionBurstFrameCount of 2");
        }

        [TestMethod]
        public void ATriggeredCameraNeedsOneTriggerLineAndAnExposureThatFits()
        {
            StringAssert.Contains(Refusal(Pfs(trigger: "On", exposure: "15000.0")), "has 0 CameraTrigger lines naming Camera-Zapit");
            StringAssert.Contains(Refusal(Pfs(trigger: "On", enable: "0", exposure: "19500.0"), WithZapit),
                "longer than 19000 us, the most that fits one period of its 50 Hz board trigger less 1000 us");
            StringAssert.Contains(Refusal(Pfs(trigger: "On", enable: "0", exposure: "15000.0", source: "Software"), WithZapit),
                "TriggerSource is Software, not a Line");
            StringAssert.Contains(Refusal(Pfs(trigger: "On", exposure: "15000.0", enable: "1", rate: "30"), WithZapit),
                "caps the camera at an AcquisitionFrameRate of 30 Hz, below its 50 Hz board trigger");
            Assert.AreEqual(50, Rate(Pfs(trigger: "On", exposure: "15000.0", rate: "60"), WithZapit), "a cap above the trigger is fine");
        }

        [TestMethod]
        public void AFreeRunningCameraNamedOnATriggerLineStopsTheWorkflow() =>
            StringAssert.Contains(Refusal(Pfs(), WithZapit), "names Camera-Zapit as a CameraTrigger target (DO0)");

        [TestMethod]
        public void AFreeRunningCameraNeedsAFrameRateAndAnExposureThatFits()
        {
            StringAssert.Contains(Refusal(Pfs(enable: "0")), "does not enable AcquisitionFrameRate");
            StringAssert.Contains(Refusal(Pfs(rate: "0")), "no AcquisitionFrameRate above 0");
            StringAssert.Contains(Refusal(Pfs(exposure: "40000.0")), "ExposureTime of 40000 us, longer than one frame");
        }

        [TestMethod]
        public void ANoExposureTimeStopsTheWorkflow() =>
            StringAssert.Contains(Refusal(Pfs().Replace("ExposureTime\t30000.0", "ExposureTimeAbs\t30000.0")), "has no ExposureTime");

        [TestMethod]
        public void AutoExposureStopsTheWorkflow()
        {
            StringAssert.Contains(Refusal(Pfs(auto: "Continuous")), "ExposureAuto Continuous");
            StringAssert.Contains(Refusal(Pfs(trigger: "On", auto: "Continuous"), WithZapit), "ExposureAuto Continuous");
        }
    }
}
