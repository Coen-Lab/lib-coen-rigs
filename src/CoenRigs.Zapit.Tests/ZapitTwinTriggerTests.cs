using System;
using System.Collections.Generic;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CoenRigs.Zapit.Tests
{
    public partial class ZapitDaqTests
    {
        // ZapitTwinTrigger, as ZapitDaqTrials and ZapitSetup wire it: one bare Trigger per loop trigger, which starts the
        // simulated twin's armed trial as the line starts the NI DAQ's.
        [TestMethod]
        public void ZapitTwinTriggerStartsTheTwinsArmedTrial()
        {
            var sent = new List<ZapitDaqCommand>();
            new ZapitTwinTrigger().Process(Observable.Range(0, 3)).Subscribe(sent.Add);
            Assert.AreEqual(3, sent.Count);
            foreach (var command in sent)
            {
                Assert.AreEqual(ZapitDaqCommandKind.Trigger, command.Kind);
                Assert.AreEqual(0, command.Trial, "a Trigger names no trial: the armed one starts");
            }

            using var h = new Harness();
            var loop = new Subject<string>();
            using var wired = new ZapitTwinTrigger().Process(loop).Subscribe(h.Send);
            h.Send(Load(Unpack()));
            h.Next(ZapitDaqEventKind.BankLoaded);
            h.Send(Arm(1, 1, true, 2.0, 0.05));
            h.Next(ZapitDaqEventKind.Armed);
            h.Now = 0.5;
            h.NothingNext();   // armed, waiting on its trigger
            loop.OnNext("Trigger");
            h.Now = 0.501;
            Assert.AreEqual(1, h.Next(ZapitDaqEventKind.Started).Trial);
            h.Now = 1.5;
            Assert.AreEqual(1, h.Next(ZapitDaqEventKind.Ended).Trial);
            Assert.IsNull(h.Error);
        }
    }
}
