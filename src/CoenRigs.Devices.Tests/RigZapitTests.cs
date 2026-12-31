using System;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using CoenRigs.Rigs;

namespace CoenRigs.Devices.Tests
{
    /// <summary>rig.yml as the workflow reads it at Start: every fixture, including five rigs' files copied byte for byte
    /// from the share, last on 19 Dec 2026 and recopied whenever the model changes a key (a reversed motor, the Zapit camera and
    /// zapit block on both blue rigs, one with a laser enable line, a microphone and the sync square with its height on each,
    /// and the LED arena), and a blue rig carrying ZapitDaq's fields.</summary>
    [TestClass]
    public class RigZapitTests
    {
        static string Fixtures()
        {
            var folder = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (!File.Exists(Path.Combine(folder.FullName, "CoenRigs.sln"))) folder = folder.Parent;
            return Path.Combine(folder.FullName, "fixtures", "rig-yml");
        }

        static LabRig Fixture(string rig)
        {
            return LabRigTests.Deserialize(File.ReadAllText(Path.Combine(Fixtures(), rig + ".yml")));
        }

        [TestMethod]
        public void EveryFixtureDeserializes()
        {
            foreach (var path in Directory.GetFiles(Fixtures(), "*.yml"))
            {
                Assert.IsNotNull(LabRigTests.Deserialize(File.ReadAllText(path)).BehaviorBoard, path);
            }
        }

        [TestMethod]
        public void TheCopiesKeepAReversedMotorTheZapitCameraAMicrophoneAndTheSyncSquare()
        {
            foreach (var (rig, reversed, zapit) in new[] { ("B1", (bool?)true, true), ("B2", null, true), ("G1", true, false), ("G2", null, false) })
            {
                var model = Fixture(rig);
                Assert.AreEqual(reversed, model.StepperDriver["a"].Wiring.Motor0.Reversed, rig);
                Assert.AreEqual(zapit, model.Zapit != null, rig + ": a zapit block, so ConnectForTaskZapitDaq opens ZapitDaq");
                Assert.AreEqual(zapit, model.Camera.TryGetValue("zapit", out var camera) && camera is PylonCamera, rig);
                Assert.AreEqual(192000, model.Microphone["ultraMic"].SampleRate, rig);
                var square = model.Projector.SyncSquare;
                Assert.AreEqual((130.0, -22.5, 30.0, (double?)40), (square.Azimuth, square.Elevation, square.Size, square.Height), rig);
            }
        }

        // The copies' laser enable line, as ZapitDaq takes it, and the arena's tiles.
        [TestMethod]
        public void TheCopiesKeepTheLaserEnableLineAndTheArenasTiles()
        {
            Assert.AreEqual("Dev1/port0/line2", Fixture("B1").Zapit.LaserEnableChannelPath);
            Assert.AreEqual("", Fixture("B2").Zapit.LaserEnableChannelPath);
            Assert.AreEqual(25, Fixture("A1").LedArena["main"].Tiles.Count);
        }

        // ZapitDaq's channels joined from the device and each line in one place (Rigs.ZapitRig).
        [TestMethod]
        public void ABlueRigGivesZapitDaqsChannelPaths()
        {
            var zapit = Fixture("B2-both").Zapit;
            Assert.AreEqual("Dev1/ao0", zapit.GalvoXChannelPath);
            Assert.AreEqual("Dev1/ao1", zapit.GalvoYChannelPath);
            Assert.AreEqual("Dev1/ao2", zapit.LaserChannelPath);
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

        // zapit.ledChannel is no longer used: a rig.yml that still has it (both blue rigs' copies) loads as one without it does.
        [TestMethod]
        public void ARigYmlLoadsWithAndWithoutTheUnusedLedChannel()
        {
            Assert.AreEqual("ao3", Fixture("B1").Zapit.LedChannel);
            Assert.AreEqual("ao3", Fixture("B2").Zapit.LedChannel);
            Assert.IsNull(Fixture("B2-both").Zapit.LedChannel);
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
