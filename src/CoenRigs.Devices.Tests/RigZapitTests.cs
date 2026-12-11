using System;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using CoenRigs.Devices.Rigs;

namespace CoenRigs.Devices.Tests
{
    /// <summary>rig.yml's zapit block as the workflow reads it at Start: the four rigs' files as they are on the share (no zapit
    /// block), and a blue rig carrying ZapitDaq's fields.</summary>
    [TestClass]
    public class RigZapitTests
    {
        static LabRig Fixture(string rig)
        {
            var folder = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (!File.Exists(Path.Combine(folder.FullName, "CoenRigs.sln"))) folder = folder.Parent;
            return LabRigTests.Deserialize(File.ReadAllText(Path.Combine(folder.FullName, "fixtures", "rig-yml", rig + ".yml")));
        }

        [TestMethod]
        public void TheRigsFilesAsTheyAreHaveNoZapitBlock()
        {
            foreach (var rig in new[] { "B1", "B2", "G1", "G2" })
            {
                Assert.IsNull(Fixture(rig).Zapit, rig + ": no ZapitDaq, so ConnectForTaskZapitDaq opens nothing");
            }
        }

        // ZapitDaq's channels joined from the device and each line in one place (Rigs.ZapitRig).
        [TestMethod]
        public void ABlueRigGivesZapitDaqsChannelPaths()
        {
            var zapit = Fixture("B2-both").Zapit;
            Assert.AreEqual("Dev1/ao0", zapit.GalvoXChannelPath);
            Assert.AreEqual("Dev1/ao1", zapit.GalvoYChannelPath);
            Assert.AreEqual("Dev1/ao2", zapit.LaserChannelPath);
            Assert.AreEqual("Dev1/ao3", zapit.LedChannelPath);
            Assert.AreEqual("Dev1/ai0", zapit.PhotodiodeChannelPath);
            CollectionAssert.AreEqual(new[] { 0.3, -0.12, 0.25 }, zapit.BlankingTimesMs.ToArray());
            Assert.AreEqual("/Dev1/PFI0", zapit.TriggerTerminal);
            Assert.AreEqual(100000.0, zapit.SampleRate);
            Assert.AreEqual("Camera-Zapit", zapit.Camera);
            Assert.AreEqual("calibration/Zapit-Calibration.pfs", zapit.CalibrationPfsPath);
            Assert.AreEqual(1.0, zapit.ViewWhiteMargin);
            Assert.AreEqual(5.0, zapit.LaserMaxControlVolts);
            Assert.AreEqual("", zapit.LaserEnableChannelPath, "no laserEnableChannel: no line");
            zapit.LaserEnableChannel = "port0/line0";
            Assert.AreEqual("Dev1/port0/line0", zapit.LaserEnableChannelPath);
        }

        // A lost ceilingMw or laserMinMaxControlVolts fails safe: the laser disabled, no laser volts allowed.
        [TestMethod]
        public void AMissingCeilingOrControlRangeDisablesTheLaser()
        {
            var zapit = Fixture("B2-both").Zapit;
            zapit.CeilingMw = null;
            zapit.LaserMinMaxControlVolts = null;
            Assert.AreEqual(0.0, zapit.LaserCeilingMw);
            Assert.AreEqual(0.0, zapit.LaserMaxControlVolts);
            Assert.AreEqual(0.0, zapit.LaserOffControlVolts);
        }

        // ZapitDaq's off level: 0 mW on the linear line (coen_rigs.zapit's laser_off_volts without a curve), within the
        // control range, never above 0 V. One rig's [0, 50.1] mW over [-0.04, 5] V puts it at -0.04 V; a line from 0 V keeps 0 V.
        [TestMethod]
        public void TheLaserIsOffAtTheLinearLinesZeroMwVolts()
        {
            var zapit = Fixture("B2-both").Zapit;
            Assert.AreEqual(-0.04, zapit.LaserOffControlVolts, 1e-12);
            zapit.LaserMinMaxControlVolts = new System.Collections.Generic.List<double> { 0.0, 5.0 };
            Assert.AreEqual(0.0, zapit.LaserOffControlVolts);
            zapit.LaserMinMaxMw = new System.Collections.Generic.List<double> { -1.0, 49.0 };   // 0 mW at +0.1 V: 0 V
            Assert.AreEqual(0.0, zapit.LaserOffControlVolts);
            zapit.LaserMinMaxControlVolts = new System.Collections.Generic.List<double> { -0.04, 5.0 };
            zapit.LaserMinMaxMw = new System.Collections.Generic.List<double> { 1.0, 50.0 };   // 0 mW below the range: its foot
            Assert.AreEqual(-0.04, zapit.LaserOffControlVolts, 1e-12);
        }
    }
}
