using System;
using System.IO;
using Bonsai.Expressions;
using System.Reactive.Linq;
using System.Reflection;
using Harp.Behavior;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using CoenRigs.Devices.Rigs;

namespace CoenRigs.Devices.Tests
{
    /// <summary>The lab's rig template read as every lab workflow reads rig.yml: the generated DeserializeFromYaml,
    /// whose objects refuse a key the C# lacks, so a template a workflow would stop on at Start fails here.</summary>
    [TestClass]
    public class LabRigTests
    {
        internal static LabRig Deserialize(string text)
        {
            var process = typeof(DeserializeFromYaml).GetMethod("Process", BindingFlags.NonPublic | BindingFlags.Static).MakeGenericMethod(typeof(LabRig));
            return ((IObservable<LabRig>)process.Invoke(null, new object[] { Observable.Return(text) })).Wait();
        }

        static string Template()
        {
            var folder = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (!File.Exists(Path.Combine(folder.FullName, "src", "coen_rigs", "rigs", "rig-template.yml"))) folder = folder.Parent;
            return File.ReadAllText(Path.Combine(folder.FullName, "src", "coen_rigs", "rigs", "rig-template.yml"));
        }

        [TestMethod]
        public void TheTemplateDeserializes()
        {
            var rig = Deserialize(Template());
            Assert.AreEqual(3, rig.Camera.Count);
            Assert.AreEqual(2, rig.SpeakerArray.PenaltySoundChannel);
            Assert.AreEqual("../shared/sounds/background_noise.wav", rig.SpeakerArray.BackgroundNoise);
            Assert.IsNull(rig.Zapit);
            Assert.IsNull(rig.Microphone);
        }

        // A rig without a microphone has none, and its piece records nothing; the template's example, uncommented, reads as
        // microphone ultraMic (Microphone-UltraMic); a key the microphone lacks, or the old unnamed form, stops the workflow.
        [TestMethod]
        public void TheMicrophonesAreOptionalNamedAndRefuseAKeyTheyLack()
        {
            var template = Template().Replace("\r\n", "\n");
            var withMicrophone = System.Text.RegularExpressions.Regex.Replace(template, "(?m)^# (microphone:|  ultraMic:|    deviceName:|    sampleRate:|    bufferLengthMs:)", "$1");
            var microphone = Deserialize(withMicrophone).Microphone["ultraMic"];
            Assert.AreEqual("Microphone (UltraMic 192K 16 bi", microphone.DeviceName);
            Assert.AreEqual(192000, microphone.SampleRate);
            Assert.AreEqual(100, microphone.BufferLengthMs);
            Assert.AreEqual(192000, Deserialize(template + "\nmicrophone:\n  ultraMic:\n    deviceName: Mic\n").Microphone["ultraMic"].SampleRate);
            Assert.ThrowsException<YamlDotNet.Core.YamlException>(() => Deserialize(withMicrophone.Replace("    bufferLengthMs: 100", "    bufferLength: 100")));
            Assert.ThrowsException<YamlDotNet.Core.YamlException>(() => Deserialize(template + "\nmicrophone:\n  deviceName: Mic\n"));
        }

        [TestMethod]
        public void EachVideoEncoderCodecIsReadByItsFFmpegName()
        {
            // A C# enum here took only its C# names (H264Nvenc), so rig.yml's h264_nvenc stopped the workflow at Start.
            foreach (var codec in new[] { "libx264", "h264_nvenc", "h264_qsv" })
            {
                Assert.AreEqual(codec, Deserialize(Template().Replace("codec: h264_nvenc", "codec: " + codec)).VideoEncoder.Codec);
            }
        }

        // A third valve on a port line, and a valve on a second board: each valve's name and its line's calibrated output
        // read by the generated C#, as at Start (DO0 and DOPort0 to 2 are outputs only when given).
        [TestMethod]
        public void ValvesOnAnyPulsedLineOfAnyBoardDeserialize()
        {
            var rig = Deserialize(Template()
                .Replace("      DO3: { discriminatorType: TaskPulse }",
                         "      DO3: { discriminatorType: TaskPulse }\n        DOPort0: { discriminatorType: CalibratedPulse, artefact: calibration/RewardValve-Centre.json }")
                .Replace("      DO2: { device: RewardValve, name: right }",
                         "      DO2: { device: RewardValve, name: right }\n      DOPort0: { device: RewardValve, name: centre }"));
            var main = rig.BehaviorBoard["main"];
            Assert.AreEqual("centre", main.Wiring.DOPort0.Name);
            Assert.AreEqual("left", main.Wiring.DO1.Name);
            Assert.IsInstanceOfType(main.PulseController.Outputs.DOPort0, typeof(CalibratedPulse));
            Assert.IsNull(main.PulseController.Outputs.DO0);
            Assert.AreEqual(DigitalOutputs.DOPort0, WiredOutputs.Find(rig, "BehaviorBoard-Main", "RewardValve") & DigitalOutputs.DOPort0);
        }

        const string Cameras = "camera:\n" +
            "  face: { discriminatorType: SpinnakerCamera, serialNumber: '1', exposureUs: 19000, gainDb: 0, binning: 1 }\n" +
            "  zapit: { discriminatorType: PylonCamera, serialNumber: '24876055', pfsPath: calibration/Zapit-Experiment.pfs, recordingWhiteCounts: 128 }\n";

        static CoenRigs.Core.NamedDevice<RigCamera> Camera(LabRig rig, string name)
        {
            return new CoenRigs.Core.NamedDevice<RigCamera>(name, CoenRigs.Core.RigDevice.Find(rig.Camera, name));
        }

        // Each camera entry is of its kind (discriminatorType), and each piece's step takes only its own kind (M3, M8).
        [TestMethod]
        public void EachCameraEntryIsOfItsKindAndEachStepTakesOnlyItsOwn()
        {
            var rig = Deserialize(Cameras);
            var zapit = PylonCameraEntry.Take(Camera(rig, "Camera-Zapit"));
            Assert.AreEqual("24876055", zapit.Settings.SerialNumber);
            Assert.AreEqual("calibration/Zapit-Experiment.pfs", zapit.Settings.PfsPath);
            Assert.AreEqual(128, zapit.Settings.RecordingWhiteCounts);
            Assert.AreEqual(19000, SpinnakerCameraEntry.Take(Camera(rig, "Camera-Face")).Settings.ExposureUs);
            var m8 = Assert.ThrowsException<InvalidOperationException>(() => SpinnakerCameraEntry.Take(Camera(rig, "Camera-Zapit")));
            Assert.AreEqual("Camera-Zapit is a PylonCamera: the SpinnakerCamera piece opens only SpinnakerCamera entries", m8.Message);
            var m3 = Assert.ThrowsException<InvalidOperationException>(() => PylonCameraEntry.Take(new CoenRigs.Core.NamedDevice<RigCamera>("Camera-Zapit", rig.Camera["face"])));
            Assert.AreEqual("camera: zapit: is a SpinnakerCamera: the Zapit camera is a Basler opened through Pylon (discriminatorType: PylonCamera)", m3.Message);
            Assert.AreEqual(4095, ((PylonCamera)Deserialize("camera:\n  zapit: { discriminatorType: PylonCamera, serialNumber: '1', pfsPath: a.pfs }\n").Camera["zapit"]).RecordingWhiteCounts);
        }

        // A camera entry without discriminatorType, or a key of the other kind, stops the workflow at Start. The Python
        // validators say M7 first; this pins what the C# reader says: an untyped entry is read as the bare RigCamera, which
        // takes no keys, so its first key is refused.
        [TestMethod]
        public void ACameraWithoutItsKindOrWithTheOtherKindsKeyIsRefused()
        {
            var untyped = Assert.ThrowsException<YamlDotNet.Core.YamlException>(() => Deserialize("camera:\n  face: { serialNumber: '1', exposureUs: 19000 }\n"));
            StringAssert.Contains(untyped.Message, "Property 'serialNumber' not found on type 'CoenRigs.Devices.Rigs.RigCamera'");
            Assert.ThrowsException<YamlDotNet.Core.YamlException>(() => Deserialize("camera:\n  zapit: { discriminatorType: PylonCamera, serialNumber: '1', pfsPath: a.pfs, exposureUs: 19000 }\n"));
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

        // zapit.camera is exactly Camera-Zapit (M2), checked in ReadLabRig, before any piece or workflow opens the camera.
        [TestMethod]
        public void ZapitCameraNamingAnythingButCameraZapitIsRefused()
        {
            var other = Deserialize(Cameras + "zapit:\n  camera: Camera-Face\n");
            var m2 = Assert.ThrowsException<InvalidOperationException>(() => CheckZapitCamera.Check(other));
            Assert.AreEqual("zapit.camera is Camera-Face: the Zapit camera is camera: zapit:, so zapit.camera is Camera-Zapit", m2.Message);
            var named = Deserialize(Cameras + "zapit:\n  camera: Camera-Zapit\n");
            Assert.AreSame(named, CheckZapitCamera.Check(named));
            var none = Deserialize(Cameras);
            Assert.AreSame(none, CheckZapitCamera.Check(none));
        }

        [TestMethod]
        public void ReadLabRigStopsOnAZapitCameraNamingAnythingButCameraZapit()
        {
            var root = Path.Combine(Path.GetTempPath(), "LabRigTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(root, Environment.MachineName));
            try
            {
                File.WriteAllText(Path.Combine(root, Environment.MachineName, "rig.yml"), Cameras + "zapit:\n  camera: Camera-Face\n");
                var xml = @"<?xml version=""1.0"" encoding=""utf-8""?>
<WorkflowBuilder Version=""2.9.0"" xmlns:xsi=""http://www.w3.org/2001/XMLSchema-instance"" xmlns=""https://bonsai-rx.org/2018/workflow"">
  <Workflow>
    <Nodes>
      <Expression xsi:type=""IncludeWorkflow"" Path=""CoenRigs.Devices:ReadLabRig.bonsai""><ConfigRoot>" + System.Security.SecurityElement.Escape(root) + @"</ConfigRoot></Expression>
      <Expression xsi:type=""WorkflowOutput"" />
    </Nodes>
    <Edges><Edge From=""0"" To=""1"" Label=""Source1"" /></Edges>
  </Workflow>
</WorkflowBuilder>";
                Bonsai.WorkflowBuilder builder;
                using (var reader = System.Xml.XmlReader.Create(new StringReader(xml)))
                {
                    builder = (Bonsai.WorkflowBuilder)Bonsai.WorkflowBuilder.Serializer.Deserialize(reader);
                }
                var run = System.Linq.Expressions.Expression.Lambda<Func<IObservable<LabRig>>>(builder.Workflow.Build()).Compile()();
                var error = Assert.ThrowsException<InvalidOperationException>(() => run.Wait());
                Assert.AreEqual("zapit.camera is Camera-Face: the Zapit camera is camera: zapit:, so zapit.camera is Camera-Zapit", error.Message);
            }
            finally
            {
                try { Directory.Delete(root, true); } catch (IOException) { }
            }
        }

        [TestMethod]
        public void AKeyTheCSharpLacksIsRefused()
        {
            Assert.ThrowsException<YamlDotNet.Core.YamlException>(() => Deserialize(Template() + "\nrewardValves: { left: DO1, right: DO2 }\n"));
        }
    }
}
