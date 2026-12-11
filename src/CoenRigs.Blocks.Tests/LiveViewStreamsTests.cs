using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NetMQ;
using Newtonsoft.Json.Linq;
using OpenCV.Net;
using CoenRigs.Tests;

namespace CoenRigs.Blocks.Tests
{
    /// <summary>What StreamDevices sends of the display's copy and the microphone's spectrum, on ports of its own.</summary>
    [TestClass]
    public class LiveViewStreamsTests
    {
        // StreamDevices' Display template, on ports of its own, with a stand-in for the copies: each is sent as it comes,
        // JPEG at its own size, never cut to a camera's tile.
        [TestMethod]
        public void TheLiveViewSendsEachCopyWhole()
        {
            NetMQMessage message = null;
            LiveViewDeviceEndTests.WithRig(root => message = LiveViewDeviceEndTests.AssertSeen(root, true, "Projector-Display.video", w =>
                LiveViewDeviceEndTests.Publish(w, "Projector-Display.Data", new StandInCamera())));
            var header = JObject.Parse(message[1].ConvertToString());
            Assert.AreEqual("jpeg", (string)header["enc"], header.ToString());
            Assert.IsNull(header["trim"], "the copy was cut as a camera's frame: " + header);
            using (var image = CV.DecodeImage(Mat.FromArray(message[2].ToByteArray()), LoadImageFlags.Unchanged))
            {
                Assert.AreEqual(new OpenCV.Net.Size(64, 48), image.Size);
            }
        }

        // On a rig whose rig.yml has the microphone, StreamDevices sends each buffer's spectrum on the data port as
        // Microphone-UltraMic.spectrum: the bytes as the payload, and the header saying how to read them.
        [TestMethod]
        public void StreamDevicesSendsTheSpectrumWithAHeaderSayingHowToReadIt()
        {
            NetMQMessage message = null;
            LiveViewDeviceEndTests.WithRig(root =>
            {
                var rig = Path.Combine(root, Environment.MachineName, "rig.yml");
                File.WriteAllText(rig, Microphones.WithMicrophone(File.ReadAllText(rig)));
                message = LiveViewDeviceEndTests.AssertSeen(root, false, "Microphone-UltraMic.spectrum", w =>
                {
                    LiveViewDeviceEndTests.Publish(w, "Timestamp", new StandInHarpTime(), latest: true);
                    LiveViewDeviceEndTests.Publish(w, "Microphone-UltraMic.Data", new StandInMicrophone());
                });
            });

            Assert.AreEqual(3, message.FrameCount);
            var header = JObject.Parse(message[1].ConvertToString());
            Assert.AreEqual("Microphone-UltraMic.spectrum", (string)header["stream"], header.ToString());
            Assert.AreEqual("raw", (string)header["enc"], header.ToString());
            Assert.AreEqual("SpectrumColumns", (string)header["type"], header.ToString());
            Assert.AreEqual("spectrum", (string)header["kind"], header.ToString());
            Assert.AreEqual(12.4, (double)header["harpTime"], 1e-9, header.ToString());
            Assert.AreEqual(0.01, (double)header["columnSeconds"], header.ToString());
            Assert.AreEqual(96, (int)header["bands"], header.ToString());
            Assert.AreEqual(1000, (int)header["bandHz"], header.ToString());
            Assert.AreEqual(-128, (double)header["dbMin"], header.ToString());
            Assert.AreEqual(0.5, (double)header["dbStep"], header.ToString());
            Assert.IsNotNull(header["rigId"], "the fields every message has are kept");

            var payload = message[2].ToByteArray();
            Assert.AreEqual(960, payload.Length, "10 columns x 96 bands");
            Assert.AreEqual(-6.02, -128 + 0.5 * payload[5 * 96 + 30], 0.5, "column 5, band 30");
        }
    }
}
