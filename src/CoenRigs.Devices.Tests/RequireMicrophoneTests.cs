using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CoenRigs.Devices.Tests
{
    [TestClass]
    public class RequireMicrophoneTests
    {
        // WASAPI's capture devices on a lab rig, 2 Dec 2026.
        static readonly string[] Devices = { "Microphone (Realtek(R) Audio)", "Microphone (UltraMic 192K 16 bit r4)" };

        // rig.yml holds the name cut to 31 characters, as OpenAL listed it; Windows' full name finds the device too.
        [TestMethod]
        public void TheCutOrTheFullNamePasses()
        {
            RequireMicrophone.Check("Microphone-UltraMic", "Microphone (UltraMic 192K 16 bi", Devices);
            RequireMicrophone.Check("Microphone-UltraMic", "Microphone (UltraMic 192K 16 bit r4)", Devices);
        }

        [TestMethod]
        public void ANameNoDeviceHasStopsNamingTheEntryAndTheDevicesThereAre()
        {
            var error = Assert.ThrowsException<InvalidOperationException>(() => RequireMicrophone.Check("Microphone-UltraMic", "Microphone (UltraMic 250K", Devices));
            StringAssert.Contains(error.Message, "rig.yml's microphone ultraMic (Microphone-UltraMic) has deviceName 'Microphone (UltraMic 250K'. No capture device on this PC has the name");
            StringAssert.Contains(error.Message, "WASAPI lists: 'Microphone (Realtek(R) Audio)', 'Microphone (UltraMic 192K 16 bit r4)'.");
            error = Assert.ThrowsException<InvalidOperationException>(() => RequireMicrophone.Check("Microphone-UltraMic", "Mic", new string[0]));
            StringAssert.Contains(error.Message, "WASAPI lists no capture device.");
        }

        // Two UltraMics plugged in: the cut name is both, so it must be given in full.
        [TestMethod]
        public void ACutNameTwoDevicesHaveStops()
        {
            var error = Assert.ThrowsException<InvalidOperationException>(() =>
                RequireMicrophone.Check("Microphone-UltraMic", "Microphone (UltraMic 192K 16 bi", new[] { "Microphone (UltraMic 192K 16 bit r4)", "Microphone (UltraMic 192K 16 bit r5)" }));
            StringAssert.Contains(error.Message, "More than one capture device");
        }
    }
}
