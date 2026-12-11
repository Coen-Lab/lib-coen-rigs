using System;
using System.Reactive.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using CoenRigs.Devices.Zapit;

namespace CoenRigs.Devices.Tests
{
    [TestClass]
    public class ZapitTests
    {
        [TestMethod]
        public void LineMessagesSetAndClearTheLine()
        {
            var set = ZapitTrial.LineMessage(Harp.Behavior.DigitalOutputs.DO3, true);
            Assert.AreEqual(Harp.Behavior.OutputSet.Address, set.Address);
            Assert.AreEqual(Harp.Behavior.DigitalOutputs.DO3, Harp.Behavior.OutputSet.GetPayload(set));
            var clear = new ZapitLineMessage().Process(Observable.Return(Harp.Behavior.DigitalOutputs.DO3)).Wait();
            Assert.AreEqual(Harp.Behavior.OutputClear.Address, clear.Address);
            Assert.AreEqual(Bonsai.Harp.MessageType.Write, clear.MessageType);
        }

        // A rig without a ZapitTrigger line has None (WiredOutput): Zapit setting it stops the workflow, naming the fix.
        [TestMethod]
        public void NoLineIsRefused()
        {
            var ex = Assert.ThrowsException<InvalidOperationException>(() => ZapitTrial.LineMessage(default(Harp.Behavior.DigitalOutputs), true));
            StringAssert.Contains(ex.Message, "DO3: { device: ZapitTrigger }");
        }
    }
}
