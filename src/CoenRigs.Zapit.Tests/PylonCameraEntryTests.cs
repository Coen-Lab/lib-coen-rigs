using System;
using System.Reactive.Linq;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using CoenRigs.Core;
using CoenRigs.Devices.Rigs;

namespace CoenRigs.Zapit.Tests
{
    /// <summary>rig.yml's camera: zapit: entry as the Zapit pieces take it (PylonCameraEntry), read as every lab workflow reads rig.yml.</summary>
    [TestClass]
    public class PylonCameraEntryTests
    {
        internal static LabRig Deserialize(string text)
        {
            var process = typeof(DeserializeFromYaml).GetMethod("Process", BindingFlags.NonPublic | BindingFlags.Static).MakeGenericMethod(typeof(LabRig));
            return ((IObservable<LabRig>)process.Invoke(null, new object[] { Observable.Return(text) })).Wait();
        }

        const string Cameras = "camera:\n" +
            "  face: { discriminatorType: SpinnakerCamera, serialNumber: '1', exposureUs: 19000, gainDb: 0, binning: 1 }\n" +
            "  zapit: { discriminatorType: PylonCamera, serialNumber: '24876055', pfsPath: calibration/Zapit-Experiment.pfs, recordingWhiteCounts: 128 }\n";

        static NamedDevice<RigCamera> Camera(LabRig rig, string name)
        {
            return new NamedDevice<RigCamera>(name, RigDevice.Find(rig.Camera, name));
        }

        // The entry step takes only a PylonCamera (M3).
        [TestMethod]
        public void TheEntryIsTakenAsAPylonCameraAndAnotherKindIsRefused()
        {
            var rig = Deserialize(Cameras);
            var zapit = PylonCameraEntry.Take(Camera(rig, "Camera-Zapit"));
            Assert.AreEqual("24876055", zapit.Settings.SerialNumber);
            Assert.AreEqual("calibration/Zapit-Experiment.pfs", zapit.Settings.PfsPath);
            Assert.AreEqual(128, zapit.Settings.RecordingWhiteCounts);
            var m3 = Assert.ThrowsException<InvalidOperationException>(() => PylonCameraEntry.Take(new NamedDevice<RigCamera>("Camera-Zapit", rig.Camera["face"])));
            Assert.AreEqual("camera: zapit: is a SpinnakerCamera: the Zapit camera is a Basler opened through Pylon (discriminatorType: PylonCamera)", m3.Message);
        }

        // Pylon opens the first Basler it finds for a blank serial, so the entry step refuses a missing or blank one. The
        // reader gives no default: missing and empty are null, quoted empty is "".
        [TestMethod]
        public void AZapitCameraWithNoSerialIsRefused()
        {
            const string blank = "camera: zapit: serialNumber is missing or blank in rig.yml: write the Zapit camera's serial number, as on its Basler label";
            foreach (var serial in new[] { "", "serialNumber: '', ", "serialNumber: ' ', ", "serialNumber: , " })
            {
                var rig = Deserialize("camera:\n  zapit: { discriminatorType: PylonCamera, " + serial + "pfsPath: a.pfs }\n");
                var read = ((PylonCamera)rig.Camera["zapit"]).SerialNumber;
                Assert.IsTrue(string.IsNullOrWhiteSpace(read), "the reader made up a serial: " + read);
                var error = Assert.ThrowsException<InvalidOperationException>(() => PylonCameraEntry.Take(Camera(rig, "Camera-Zapit")), serial);
                Assert.AreEqual(blank, error.Message);
            }
        }
    }
}
