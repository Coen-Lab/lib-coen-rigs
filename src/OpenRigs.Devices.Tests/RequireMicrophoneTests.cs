using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace OpenRigs.Devices.Tests
{
    [TestClass]
    public class RequireMicrophoneTests
    {
        [TestMethod]
        public void ANameOpenALListsPasses()
        {
            RequireMicrophone.Check("Microphone (UltraMic 192K 16 bi", new[] { "Headset", "Microphone (UltraMic 192K 16 bi" });
        }

        // AudioCapture opens the PC's default microphone for a name OpenAL does not list, saying nothing.
        [TestMethod]
        public void ANameOpenALDoesNotListStopsNamingItAndTheDevicesThereAre()
        {
            var error = Assert.ThrowsException<InvalidOperationException>(() =>
                RequireMicrophone.Check("Microphone (UltraMic 192K 16 bit r4)", new[] { "Microphone (UltraMic 192K 16 bi" }));
            StringAssert.Contains(error.Message, "rig.yml's microphone.deviceName is 'Microphone (UltraMic 192K 16 bit r4)'");
            StringAssert.Contains(error.Message, "OpenAL lists: 'Microphone (UltraMic 192K 16 bi'.");
            error = Assert.ThrowsException<InvalidOperationException>(() => RequireMicrophone.Check("Mic", new string[0]));
            StringAssert.Contains(error.Message, "OpenAL lists no capture device.");
        }
    }
}
