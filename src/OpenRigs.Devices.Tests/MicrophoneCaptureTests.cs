using System;
using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace OpenRigs.Devices.Tests
{
    [TestClass]
    public class MicrophoneCaptureTests
    {
        // WASAPI's capture devices on GREEN-DOME-1, 2 Dec 2026, with a second UltraMic added.
        static readonly List<string> Devices = new List<string>
        {
            "Microphone (Realtek(R) Audio)",
            "Microphone (UltraMic 192K 16 bit r4)",
        };

        [TestMethod]
        public void TheFullNameFindsTheDevice()
        {
            Assert.AreEqual(1, MicrophoneCapture.FindDevice(Devices, "Microphone (UltraMic 192K 16 bit r4)"));
        }

        [TestMethod]
        public void OpenALsCutNameFindsTheDevice()
        {
            Assert.AreEqual(1, MicrophoneCapture.FindDevice(Devices, "Microphone (UltraMic 192K 16 bi"));
        }

        [TestMethod]
        public void ANameNoDeviceHasStopsListingTheDevices()
        {
            var error = Assert.ThrowsException<InvalidOperationException>(() => MicrophoneCapture.FindDevice(Devices, "Microphone (UltraMic 250K"));
            StringAssert.Contains(error.Message, "No capture device on this PC has the name 'Microphone (UltraMic 250K'.");
            StringAssert.Contains(error.Message, "'Microphone (UltraMic 192K 16 bit r4)'");
        }

        [TestMethod]
        public void NoDevicesSaysSo()
        {
            var error = Assert.ThrowsException<InvalidOperationException>(() => MicrophoneCapture.FindDevice(new List<string>(), "Microphone (UltraMic 192K 16 bi"));
            StringAssert.Contains(error.Message, "WASAPI lists no capture device.");
        }

        [TestMethod]
        public void TwoDevicesWithTheCutNameStop()
        {
            var two = new List<string>(Devices) { "Microphone (UltraMic 192K 16 bit r5)" };
            var error = Assert.ThrowsException<InvalidOperationException>(() => MicrophoneCapture.FindDevice(two, "Microphone (UltraMic 192K 16 bi"));
            StringAssert.Contains(error.Message, "More than one capture device");
        }

        [TestMethod]
        public void AFullNameWinsOverAnotherDevicesCutName()
        {
            var two = new List<string>(Devices) { "Microphone (UltraMic 192K 16 bi" };
            Assert.AreEqual(2, MicrophoneCapture.FindDevice(two, "Microphone (UltraMic 192K 16 bi"));
        }
    }
}
