using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;

namespace CoenRigs.Video.Tests
{
    [TestClass]
    public class UsbCameraTests
    {
        string root;

        [TestInitialize]
        public void MakeRoot()
        {
            root = Path.Combine(Path.GetTempPath(), "UsbCameraTests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(root, Environment.MachineName));
        }

        [TestCleanup]
        public void RemoveRoot()
        {
            Directory.Delete(root, true);
        }

        // Without rig.yml the rig's own cameras are unknown, so none may be passed over: refused, never a guess.
        [TestMethod]
        public void WithoutRigYmlTheRigsOwnCamerasAreRefused()
        {
            var error = Assert.ThrowsException<InvalidOperationException>(() => UsbCamera.RigSerials(root));
            StringAssert.StartsWith(error.Message, "The calibration camera cannot be told from the rig's own: no rig.yml at " + Path.Combine(root, Environment.MachineName, "rig.yml"));
            StringAssert.EndsWith(error.Message, "Give the camera's DevicePath, or fix rig.yml.");
        }

        [TestMethod]
        public void AnUnreadableRigYmlIsRefused()
        {
            File.WriteAllText(Path.Combine(root, Environment.MachineName, "rig.yml"), "camera: [unclosed");
            var error = Assert.ThrowsException<InvalidOperationException>(() => UsbCamera.RigSerials(root));
            StringAssert.Contains(error.Message, "could not be read");
        }

        // A FLIR serial is in its USB device path as 8 hex digits, so both forms are the rig's own.
        [TestMethod]
        public void RigYmlsCameraSerialsAreTheRigsOwn()
        {
            File.WriteAllText(Path.Combine(root, Environment.MachineName, "rig.yml"),
                "camera:\n  face:\n    serialNumber: '22183000'\n  zapit:\n    serialNumber: '40123456'\nspeaker:\n  left:\n    channel: 0\n");
            var serials = UsbCamera.RigSerials(root);
            CollectionAssert.AreEqual(new[] { "22183000", "01527c58", "40123456", "02643c40" }, serials);
            Assert.IsTrue(UsbCamera.IsRigOwn(@"\\?\USB#VID_0BDA&PID_5843#01527C58#{guid}", serials));
            Assert.IsFalse(UsbCamera.IsRigOwn(@"\\?\usb#vid_046d&pid_0825&mi_00#7&1a2b3c&0&0000#{guid}", serials));
            Assert.IsTrue(UsbCamera.IsRigOwn(@"\\?\usb#vid_1e10&pid_4000#anything#{guid}", serials));
            Assert.IsTrue(UsbCamera.IsRigOwn("", serials));
        }
    }
}
