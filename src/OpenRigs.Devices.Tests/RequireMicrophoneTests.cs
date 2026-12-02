using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using OpenRigs.Devices.Rigs;

namespace OpenRigs.Devices.Tests
{
    [TestClass]
    public class RequireMicrophoneTests
    {
        // PKEY_AudioEngine_DeviceFormat as a PC's registry holds it (MMDevices\Audio\Capture\{id}\Properties), read from a desk's
        // capture endpoints: a headset at 8000 Hz mono 16-bit, a Yeti at 48000 Hz stereo 16-bit, a webcam at 48000 Hz stereo 24-bit.
        const string Headset8k = "4100000001000000feff0100401f0000803e00000200100016001000040000000100000000001000800000aa00389b71";
        const string Yeti48k = "4100000001000000feff020080bb000000ee02000400100016001000030000000100000000001000800000aa00389b71";
        const string Webcam48k24 = "4100000001000000feff020080bb0000006504000600180016001800030000000100000000001000800000aa00389b71";
        // The headset's blob at 192000 Hz (its rate and bytes a second changed): an UltraMic set as the microphone records.
        const string UltraMic192k = "4100000001000000feff010000ee020000dc05000200100016001000040000000100000000001000800000aa00389b71";

        static byte[] Blob(string hex)
        {
            return Enumerable.Range(0, hex.Length / 2).Select(i => Convert.ToByte(hex.Substring(2 * i, 2), 16)).ToArray();
        }

        static readonly Microphone UltraMic = new Microphone { DeviceName = "Microphone (UltraMic 192K 16 bi", SampleRate = 192000 };

        static List<CaptureEndpoint> Endpoints(string ultraMicFormat)
        {
            return new List<CaptureEndpoint>
            {
                new CaptureEndpoint { Name = "Microphone (Yeti Stereo Microphone)", Format = Blob(Yeti48k) },
                new CaptureEndpoint { Name = "Microphone (UltraMic 192K 16 bit r4)", Format = ultraMicFormat == null ? null : Blob(ultraMicFormat) },
            };
        }

        [TestMethod]
        public void ANameOpenALListsPasses()
        {
            RequireMicrophone.Check("Microphone-UltraMic", "Microphone (UltraMic 192K 16 bi", new[] { "Headset", "Microphone (UltraMic 192K 16 bi" });
        }

        // AudioCapture opens the PC's default microphone for a name OpenAL does not list, saying nothing.
        [TestMethod]
        public void ANameOpenALDoesNotListStopsNamingItAndTheDevicesThereAre()
        {
            var error = Assert.ThrowsException<InvalidOperationException>(() =>
                RequireMicrophone.Check("Microphone-UltraMic", "Microphone (UltraMic 192K 16 bit r4)", new[] { "Microphone (UltraMic 192K 16 bi" }));
            StringAssert.Contains(error.Message, "rig.yml's microphone ultraMic (Microphone-UltraMic) has deviceName 'Microphone (UltraMic 192K 16 bit r4)'");
            StringAssert.Contains(error.Message, "OpenAL lists: 'Microphone (UltraMic 192K 16 bi'.");
            error = Assert.ThrowsException<InvalidOperationException>(() => RequireMicrophone.Check("Microphone-UltraMic", "Mic", new string[0]));
            StringAssert.Contains(error.Message, "OpenAL lists no capture device.");
        }

        [TestMethod]
        public void ADefaultFormatIsReadFromTheRegistrysBlob()
        {
            Assert.AreEqual("1 channel, 16 bit, 8000 Hz", RequireMicrophone.ParseFormat(Blob(Headset8k)).ToString());
            Assert.AreEqual("2 channel, 16 bit, 48000 Hz", RequireMicrophone.ParseFormat(Blob(Yeti48k)).ToString());
            Assert.AreEqual("2 channel, 24 bit, 48000 Hz", RequireMicrophone.ParseFormat(Blob(Webcam48k24)).ToString());
            Assert.IsNull(RequireMicrophone.ParseFormat(null));
            Assert.IsNull(RequireMicrophone.ParseFormat(Blob(Yeti48k).Skip(8).ToArray()), "a WAVEFORMATEX with no property type before it");
        }

        [TestMethod]
        public void TheMicrophoneSetAsItIsRecordedPasses()
        {
            RequireMicrophone.CheckFormat("Microphone-UltraMic", UltraMic, Endpoints(UltraMic192k));
        }

        // Windows converts a shared-mode capture to its Default Format: at 48 kHz the WAV labelled 192 kHz holds nothing above 24 kHz.
        [TestMethod]
        public void AMicrophoneWindowsConvertsStopsSayingWhatToSet()
        {
            var error = Assert.ThrowsException<InvalidOperationException>(() => RequireMicrophone.CheckFormat("Microphone-UltraMic", UltraMic, Endpoints(Yeti48k)));
            StringAssert.Contains(error.Message, "rig.yml's microphone ultraMic (Microphone-UltraMic) records 1 channel, 16 bit, 192000 Hz, and Windows' Default Format for 'Microphone (UltraMic 192K 16 bit r4)' is 2 channel, 16 bit, 48000 Hz");
            StringAssert.Contains(error.Message, "so nothing above 24 kHz would be recorded");
            StringAssert.Contains(error.Message, "In Sound > Recording, select 'Microphone (UltraMic 192K 16 bit r4)', open Properties > Advanced, set Default Format to 1 channel, 16 bit, 192000 Hz and click OK");
            error = Assert.ThrowsException<InvalidOperationException>(() => RequireMicrophone.CheckFormat("Microphone-UltraMic", UltraMic, Endpoints(Webcam48k24)));
            StringAssert.Contains(error.Message, "is 2 channel, 24 bit, 48000 Hz");
            error = Assert.ThrowsException<InvalidOperationException>(() => RequireMicrophone.CheckFormat("Microphone-UltraMic", UltraMic, Endpoints(null)));
            StringAssert.Contains(error.Message, "is unreadable");
            error = Assert.ThrowsException<InvalidOperationException>(() =>
                RequireMicrophone.CheckFormat("Microphone-UltraMic", new Microphone { DeviceName = "Microphone (UltraMic 192K 16 bi", SampleRate = 96000 }, Endpoints(UltraMic192k)));
            StringAssert.Contains(error.Message, "records 1 channel, 16 bit, 96000 Hz, and Windows' Default Format for 'Microphone (UltraMic 192K 16 bit r4)' is 1 channel, 16 bit, 192000 Hz");
        }

        [TestMethod]
        public void AMicrophoneTheRegistryLacksStops()
        {
            var error = Assert.ThrowsException<InvalidOperationException>(() =>
                RequireMicrophone.CheckFormat("Microphone-UltraMic", UltraMic, Endpoints(UltraMic192k).Take(1)));
            StringAssert.Contains(error.Message, "Windows' registry has no active capture device by that name");
        }

        // The names OpenAL lists are Windows' cut to 31 characters: each active endpoint this PC's registry has, so named, is one.
        [TestMethod]
        public void ThisPCsActiveEndpointsAreTheCaptureDevicesOpenALLists()
        {
            var named = RequireMicrophone.CaptureEndpoints().Select(e => RequireMicrophone.OpenALName(e.Name)).OrderBy(n => n, StringComparer.Ordinal).ToList();
            var listed = OpenTK.Audio.AudioCapture.AvailableDevices.Where(n => n.Length > 0).OrderBy(n => n, StringComparer.Ordinal).ToList();
            if (listed.Count == 0) Assert.Inconclusive("OpenAL lists no capture device in this test run, so there is nothing to compare; registry: " + string.Join(", ", named));
            CollectionAssert.AreEqual(listed, named, "OpenAL: " + string.Join(", ", listed) + "; registry: " + string.Join(", ", named));
        }
    }
}
