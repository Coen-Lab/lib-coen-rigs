using System;
using System.Linq;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using System.Threading;
using Bonsai;
using Bonsai.Harp;
using CoenRigs.Tests;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CoenRigs.Devices.Tests
{
    /// <summary>
    /// HarpClockAgrees.bonsai as a rig builds it (Pieces\HarpClockAgrees.bonsai), in this process: the rig's clock and a board's
    /// heartbeats agree, Go comes, then the board's clock drifts and comes back. Its ReadyStages announcement and its HarpClockOff
    /// and HarpClockBack Events rows, which HarpClockAgreesTests' operator test does not reach, are what the include's wiring makes of them.
    /// The board then sends nothing more, as one that hung: its HarpDeviceSilent row is HarpDeviceSilence.bonsai's.
    /// </summary>
    [TestClass]
    public class HarpClockAgreesWiringTests
    {
        [TestMethod]
        public void DriftAfterGoItsReturnAndTheBoardsSilenceAreOneRowEachInEventsAndTheDeviceIsAnnouncedOnce()
        {
            var xml = System.IO.File.ReadAllText(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(typeof(HarpClockAgreesWiringTests).Assembly.Location), "Pieces", "HarpClockAgrees.bonsai"));
            HarpClockScript.Reset();
            var run = InProcessWorkflow.Run(xml, 13);   // the script plays at 1 s, its last heartbeat then: silent at 6 s, and only once
            Assert.IsNull(run.Item2, InProcessWorkflow.Innermost(run.Item2));
            CollectionAssert.AreEqual(new[] { "ReadyStages BehaviorBoard-Main", "Events HarpClockOff,BehaviorBoard-Main,10.8", "Events HarpClockBack,BehaviorBoard-Main,0", "Events HarpDeviceSilent,BehaviorBoard-Main,5" }, run.Item1, string.Join(" | ", run.Item1));
        }

        // HarpDeviceSilence.bonsai as both clocks include it: the clock's silence after Go, and its time frozen
        // while its heartbeats go on, is each its row in Events, then the stop, naming it.
        [DataTestMethod]
        [DataRow(0, "HarpDeviceSilent", "has sent no heartbeat for 3 s")]
        [DataRow(5, "HarpClockFrozen", "sends heartbeats but its time (Timestamp) has not moved for 3 of them")]
        public void TheClocksSilenceOrFreezeAfterGoIsItsRowInEventsThenTheStop(int frozenBeats, string row, string said)
        {
            var xml = System.IO.File.ReadAllText(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(typeof(HarpClockAgreesWiringTests).Assembly.Location), "Pieces", "HarpClockAgrees.bonsai"));
            var given = System.Text.RegularExpressions.Regex.Replace(xml, "HarpClockAgrees.bonsai\">.*?</Expression>",
                    "HarpDeviceSilence.bonsai\"><Name>BehaviorBoard-Main</Name><GapSeconds>3</GapSeconds><StopAfterGo>true</StopAfterGo></Expression>", System.Text.RegularExpressions.RegexOptions.Singleline)
                .Replace("</Nodes>", "<Expression xsi:type=\"SubscribeSubject\"><Name>BehaviorBoard-Main.Data</Name></Expression></Nodes>")
                .Replace("<Edges>", "<Edges><Edge From=\"17\" To=\"10\" Label=\"Source1\" />");
            HarpClockScript.Reset(frozenBeats);
            var run = InProcessWorkflow.Run(given, 13);
            CollectionAssert.AreEqual(new[] { "Events " + row + ",BehaviorBoard-Main,3" }, run.Item1, string.Join(" | ", run.Item1));
            StringAssert.StartsWith(InProcessWorkflow.Innermost(run.Item2), "BehaviorBoard-Main " + said);
        }
    }

    /// <summary>The device's subject as the include reads it: its Name.</summary>
    public class HarpClockScriptDevice
    {
        /// <summary>The device's name.</summary>
        public string Name { get; set; }
    }

    /// <summary>
    /// One script for the three sources, played on one thread once all three are subscribed and the workflow has settled:
    /// each step Go (when due), then the rig's clock, then the board's heartbeat, as HarpClockAgreesTests' Drift.
    /// </summary>
    static class HarpClockScript
    {
        const double Now = 3.8e9;
        static readonly double[][] Steps = { new[] { Now, Now }, new[] { Now + 1, Now + 1 }, new[] { Now + 2, Now + 2 },
            new[] { Now + 3, Now + 13.6 }, new[] { Now + 4, Now + 14.7 }, new[] { Now + 5, Now + 15.8 }, new[] { Now + 6, Now + 16.9 },
            new[] { Now + 7, Now + 7 }, new[] { Now + 8, Now + 8 }, new[] { Now + 9, Now + 9 } };
        const int GoAt = 3;

        internal static Subject<double> Clock;
        internal static Subject<HarpMessage> Beats;
        internal static Subject<bool> Go;
        static int subscribed, frozen;

        internal static void Reset(int frozenBeats = 0)
        {
            Clock = new Subject<double>();
            Beats = new Subject<HarpMessage>();
            Go = new Subject<bool>();
            subscribed = 0;
            frozen = frozenBeats;
        }

        internal static IObservable<T> Played<T>(IObservable<T> source) => Observable.Defer(() =>
        {
            if (Interlocked.Increment(ref subscribed) == 3)
                new Thread(Play) { IsBackground = true }.Start();
            return source;
        });

        static void Play()
        {
            Thread.Sleep(1000);   // every subscriber in the include is in place
            for (var i = 0; i < Steps.Length; i++)
            {
                if (i == GoAt) { Go.OnNext(true); Go.OnCompleted(); }   // ExperimentGo is an AsyncSubject: Go is its one value and its end
                Clock.OnNext(Steps[i][0]);
                Beats.OnNext(HarpMessage.FromUInt32(TimestampSeconds.Address, Steps[i][1], MessageType.Event, (uint)Steps[i][1]));
            }
            for (var i = 0; i < frozen; i++) Beats.OnNext(HarpMessage.FromUInt32(TimestampSeconds.Address, Now + 10 + i, MessageType.Event, (uint)(Now + 10 + i)));
        }
    }

    /// <summary>The rig's clock in seconds, as ClockFromTimestampGenerator's Timestamp.</summary>
    public class HarpClockScriptClock : Source<double>
    {
        /// <summary>The script's clock.</summary>
        public override IObservable<double> Generate() => HarpClockScript.Played(HarpClockScript.Clock);
    }

    /// <summary>The board's heartbeats.</summary>
    public class HarpClockScriptBeats : Source<HarpMessage>
    {
        /// <summary>The script's heartbeats.</summary>
        public override IObservable<HarpMessage> Generate() => HarpClockScript.Played(HarpClockScript.Beats);
    }

    /// <summary>Go, once.</summary>
    public class HarpClockScriptGo : Source<bool>
    {
        /// <summary>The script's Go.</summary>
        public override IObservable<bool> Generate() => HarpClockScript.Played(HarpClockScript.Go);
    }

    /// <summary>The device's subject's one value.</summary>
    public class HarpClockScriptNamed : Source<HarpClockScriptDevice>
    {
        /// <summary>The device, named BehaviorBoard-Main.</summary>
        public override IObservable<HarpClockScriptDevice> Generate() => Observable.Return(new HarpClockScriptDevice { Name = "BehaviorBoard-Main" }).Concat(Observable.Never<HarpClockScriptDevice>());
    }
}
