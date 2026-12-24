using System;
using System.Collections.Generic;
using System.Reactive.Subjects;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CoenRigs.Core.Tests
{
    [TestClass]
    public class HarpNowTests
    {
        // Nothing before the clock's first tick; after it, each value at the latest tick plus the little time since.
        [TestMethod]
        public void AValueBeforeTheFirstTickIsDropped_LaterOnesCarryTheLatestTick()
        {
            var values = new Subject<string>();
            var clock = new Subject<double>();
            var output = new List<Bonsai.Harp.Timestamped<string>>();
            new HarpNow().Process(values, clock).Subscribe(output.Add);
            values.OnNext("early");
            clock.OnNext(100);
            values.OnNext("a");
            clock.OnNext(101);
            values.OnNext("b");
            Assert.AreEqual(2, output.Count);
            Assert.AreEqual("a", output[0].Value);
            Assert.AreEqual(100, output[0].Seconds, 0.05);
            Assert.AreEqual("b", output[1].Value);
            Assert.AreEqual(101, output[1].Seconds, 0.05);
        }

        // The clock's error comes on the clock's thread: it waits for a value being passed on, never overlaps it.
        [TestMethod]
        public void TheClocksErrorNeverOverlapsAValue()
        {
            var values = new Subject<int>();
            var clock = new Subject<double>();
            var entered = new ManualResetEventSlim();
            var release = new ManualResetEventSlim();
            var inValue = false;
            var overlapped = false;
            new HarpNow().Process(values, clock).Subscribe(
                _ => { inValue = true; entered.Set(); release.Wait(5000); inValue = false; },
                _ => overlapped = inValue);
            clock.OnNext(100);
            var value = Task.Run(() => values.OnNext(1));
            Assert.IsTrue(entered.Wait(5000));
            var error = Task.Run(() => clock.OnError(new InvalidOperationException("clock gone")));
            Assert.IsFalse(error.Wait(200), "the error was passed on while a value was");
            release.Set();
            Assert.IsTrue(Task.WaitAll(new[] { value, error }, 5000));
            Assert.IsFalse(overlapped);
        }
    }
}
