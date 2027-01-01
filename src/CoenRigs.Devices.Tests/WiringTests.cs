using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reactive.Concurrency;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using Bonsai.Harp;
using Harp.Behavior;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CoenRigs.Devices.Tests
{
    [TestClass]
    public class WiringTests
    {
        static string Rig(string wiring)
        {
            var path = Path.GetTempFileName();
            File.WriteAllText(path, "rootPath: x\nbehaviorBoard:\n  main:\n    portName: COM1\n    wiring:\n" + wiring);
            return path;
        }

        [TestMethod]
        public void FindsTheOneLineWiredToTheDevice()
        {
            var rig = Rig("      DO1: { device: RewardValve, name: left }\n      DO3: { device: ZapitTrigger }\n");
            Assert.AreEqual(DigitalOutputs.DO3, WiredOutput.Find(rig, "BehaviorBoard-Main", "ZapitTrigger"));
        }

        // A rig without Zapit has no ZapitTrigger line: None, which SetZapitTriggerLine refuses (ZapitTests).
        [TestMethod]
        public void NoLineWiredToTheDeviceIsNone()
        {
            Assert.AreEqual(default(DigitalOutputs), WiredOutput.Find(Rig("      DO1: { device: RewardValve }\n"), "BehaviorBoard-Main", "ZapitTrigger"));
        }

        [DataTestMethod]
        [DataRow("      DO2: { device: ZapitTrigger }\n      DO3: { device: ZapitTrigger }\n", "has 2 lines with device ZapitTrigger (DO2, DO3); it needs at most one")]
        [DataRow("      DO0: { device: ZapitTrigger }\n", "is on DO0")]
        public void RefusesAnythingButOnePulseLine(string wiring, string message)
        {
            var ex = Assert.ThrowsException<InvalidOperationException>(() => WiredOutput.Find(Rig(wiring), "BehaviorBoard-Main", "ZapitTrigger"));
            StringAssert.Contains(ex.Message, message);
        }

        static Rigs.LabRig LabRig(string wiring)
        {
            return LabRigTests.Deserialize("behaviorBoard:\n  main:\n    portName: COM1\n    wiring:\n" + wiring);
        }

        [TestMethod]
        public void FindsEveryLineWiredToTheDevice()
        {
            var rig = LabRig("      DO1: { device: RewardValve, name: left }\n      DO2: { device: RewardValve, name: right }\n      DO3: { device: ZapitTrigger }\n");
            Assert.AreEqual(DigitalOutputs.DO1 | DigitalOutputs.DO2, WiredOutputs.Find(rig, "BehaviorBoard-Main", "RewardValve"));
        }

        [TestMethod]
        public void FindsAValveOnAnyLineTheBoardPulses()
        {
            var rig = LabRig("      DO0: { device: RewardValve, name: left }\n      DOPort2: { device: RewardValve, name: right }\n");
            Assert.AreEqual(DigitalOutputs.DO0 | DigitalOutputs.DOPort2, WiredOutputs.Find(rig, "BehaviorBoard-Main", "RewardValve"));
        }

        [DataTestMethod]
        [DataRow("      DO3: { device: ZapitTrigger }\n", "has no line with device RewardValve")]
        [DataRow("      DI3: { device: RewardValve, name: left }\n", "puts a RewardValve on DI3")]
        public void RefusesNoLineOrALineOffThePulseLines(string wiring, string message)
        {
            var ex = Assert.ThrowsException<InvalidOperationException>(() => WiredOutputs.Find(LabRig(wiring), "BehaviorBoard-Main", "RewardValve"));
            StringAssert.Contains(ex.Message, message);
        }

        // No board by default: a workflow names the board, so an unset one stops at start rather than reading main's.
        [TestMethod]
        public void AnUnsetBoardIsRefused()
        {
            var rig = LabRig("      DO1: { device: RewardValve, name: left }\n");
            var ex = Assert.ThrowsException<ArgumentException>(() => System.Reactive.Linq.Observable.Wait(
                new WiredOutputs { Device = "RewardValve" }.Process(System.Reactive.Linq.Observable.Return(rig))));
            StringAssert.Contains(ex.Message, "RigDevice's Name is ''");
        }

        [TestMethod]
        public void RefusesABoardRigYmlLacks()
        {
            Assert.ThrowsException<System.Collections.Generic.KeyNotFoundException>(() => WiredOutputs.Find(LabRigTests.Deserialize("rootPath: x\n"), "BehaviorBoard-Main", "RewardValve"));
        }

        static Rigs.LabRig TwoBoards()
        {
            return LabRigTests.Deserialize(
                "behaviorBoard:\n  main:\n    portName: COM1\n    wiring:\n      DO1: { device: RewardValve, name: left }\n      DO3: { device: ZapitTrigger }\n" +
                "  arena:\n    portName: COM2\n    wiring:\n      DOPort1: { device: RewardValve, name: corner }\n");
        }

        [DataTestMethod]
        [DataRow("RewardValve-Left", "BehaviorBoard-Main", DigitalOutputs.DO1)]
        [DataRow("RewardValve-Corner", "BehaviorBoard-Arena", DigitalOutputs.DOPort1)]
        [DataRow("RewardValve-corner", "BehaviorBoard-Arena", DigitalOutputs.DOPort1)]
        public void FindsAValveByNameOnWhicheverBoardWiresIt(string valve, string board, DigitalOutputs line)
        {
            var wired = WiredRewardValve.Find(TwoBoards(), valve);
            Assert.AreEqual(board, wired.Board);
            Assert.AreEqual(line, wired.Line);
            Assert.AreEqual(valve.ToLowerInvariant(), wired.Valve.ToLowerInvariant());
        }

        [TestMethod]
        public void TheCombinatorReadsEachRig()
        {
            var wired = System.Reactive.Linq.Observable.Wait(
                new WiredRewardValve { Valve = "RewardValve-Corner" }.Process(System.Reactive.Linq.Observable.Return(TwoBoards())));
            Assert.AreEqual("BehaviorBoard-Arena", wired.Board);
        }

        [DataTestMethod]
        [DataRow("RewardValve-Right", null, "has no RewardValve named right (RewardValve-Right); it needs exactly one. Its valves: RewardValve-Left (DO1 on BehaviorBoard-Main), RewardValve-Corner (DOPort1 on BehaviorBoard-Arena)")]
        [DataRow("RewardValve-Corner", "BehaviorBoard-Main", "RewardValve-Corner (DOPort1 on BehaviorBoard-Arena) is not on BehaviorBoard-Main")]
        public void RefusesAValveItCannotFire(string valve, string board, string message)
        {
            var ex = Assert.ThrowsException<InvalidOperationException>(() => WiredRewardValve.Find(TwoBoards(), valve, board));
            StringAssert.Contains(ex.Message, message);
        }

        [TestMethod]
        public void RefusesAValveOnTwoBoardsOrOffThePulseLines()
        {
            var twice = LabRigTests.Deserialize(
                "behaviorBoard:\n  main:\n    portName: COM1\n    wiring:\n      DO1: { device: RewardValve, name: left }\n" +
                "  arena:\n    portName: COM2\n    wiring:\n      DO2: { device: RewardValve, name: left }\n");
            StringAssert.Contains(Assert.ThrowsException<InvalidOperationException>(() => WiredRewardValve.Find(twice, "RewardValve-Left")).Message, "has 2 RewardValve named left");
            StringAssert.Contains(Assert.ThrowsException<InvalidOperationException>(() => WiredRewardValve.Find(LabRig("      DI3: { device: RewardValve, name: left }\n"), "RewardValve-Left")).Message,
                "RewardValve-Left (DI3 on BehaviorBoard-Main) is not on a line the board can pulse");
        }

        [DataTestMethod]
        [DataRow(null)]
        [DataRow("DO1")]
        [DataRow("RewardValve-")]
        public void RefusesAValveThatIsNotAPieceName(string valve)
        {
            StringAssert.Contains(Assert.ThrowsException<ArgumentException>(() => WiredRewardValve.Find(TwoBoards(), valve)).Message, "such as RewardValve-Left");
        }

        const string ZapitWiring = "      DO1: { device: RewardValve, name: left }\n      DO2: { device: RewardValve, name: right }\n      DO3: { device: ZapitTrigger }\n";

        static Rigs.LabRig PulsedRig(string enabled, string wiring, string zapitOutput = "{ discriminatorType: TaskPulse }")
        {
            return LabRigTests.Deserialize("behaviorBoard:\n  main:\n    portName: COM1\n    pulseController:\n      outputPulseEnable: " + enabled +
                "\n      outputs:\n        DO1: { discriminatorType: CalibratedPulse, artefact: a.json }\n        DO2: { discriminatorType: CalibratedPulse, artefact: b.json }\n        DO3: " + zapitOutput +
                "\n    wiring:\n" + wiring);
        }

        [TestMethod]
        public void PulseLinesKeepTheZapitTriggerLine()
        {
            var rig = PulsedRig("DO1, DO2, DO3", ZapitWiring);
            Assert.AreEqual(DigitalOutputs.DO1 | DigitalOutputs.DO2 | DigitalOutputs.DO3, PulseEnabledLines.Find(rig, "BehaviorBoard-Main"));
        }

        // A Zapit line out of pulse mode, or with no width, would stay high, and its masking light on, if the workflow died.
        [DataTestMethod]
        [DataRow("DO1, DO2", "{ discriminatorType: TaskPulse }", "puts the ZapitTrigger on DO3, which its pulseController.outputPulseEnable does not pulse")]
        [DataRow("DO1, DO2, DO3", "{ discriminatorType: FixedPulse, pulseWidthMs: 10000 }", "ZapitTrigger on DO3 needs a TaskPulse")]
        [DataRow("DO1, DO2, DO3", "{ discriminatorType: CalibratedPulse, artefact: c.json }", "ZapitTrigger on DO3 needs a TaskPulse")]
        public void RefusesAZapitLineTheBoardWouldNotEnd(string enabled, string zapitOutput, string message)
        {
            var ex = Assert.ThrowsException<InvalidOperationException>(() => PulseEnabledLines.Find(PulsedRig(enabled, ZapitWiring, zapitOutput), "BehaviorBoard-Main"));
            StringAssert.Contains(ex.Message, message);
        }

        [TestMethod]
        public void SetupWritesTheZapitLineWidthBeforeEnablingIt()
        {
            var all = PulseSetupWrites.Writes(PulsedRig("DO1, DO2, DO3", ZapitWiring), "BehaviorBoard-Main");
            CollectionAssert.AreEqual(new[] { 35, 59, 45 }, all.Select(w => w.Address).ToArray());
            Assert.AreEqual((ushort)PulseEnabledLines.ZapitSetupPulseWidthMs, all[1].GetPayloadUInt16(), "PulseDO3, the ZapitTrigger's width before Go: the longest Zapit trial and a second");
            Assert.AreEqual((ushort)0x3800, all[2].GetPayloadUInt16(), "DO1 to DO3 pulse-enabled");
        }

        // What the setup sends, each write answered as the board does (a reply carries its register's content) unless
        // lost; with what became of it.
        static Tuple<List<int>, Exception, bool> Confirm(Func<HarpMessage, HarpMessage> answer)
        {
            var scheduler = new HistoricalScheduler();
            var board = new Subject<HarpMessage>();
            var sent = new List<HarpMessage>();
            Exception error = null;
            var completed = false;
            PulseSetupWrites.Confirmed(PulseSetupWrites.Writes(PulsedRig("DO1, DO2, DO3", ZapitWiring), "BehaviorBoard-Main"), "BehaviorBoard-Main", board, scheduler)
                .Subscribe(sent.Add, e => error = e, () => completed = true);
            for (var i = 0; i < 1000 && !completed && error == null; i++)
            {
                var before = sent.Count;
                var reply = answer(sent[before - 1]);
                if (reply != null) board.OnNext(reply);
                if (sent.Count == before && !completed && error == null) scheduler.AdvanceBy(ConfirmedCommand.ConfirmInterval);
            }
            return Tuple.Create(sent.Select(m => m.Address).ToList(), error, completed);
        }

        [TestMethod]
        public void SetupSendsEachConfirmedWriteOnce()
        {
            var run = Confirm(write => write);
            CollectionAssert.AreEqual(new[] { 35, 59, 45 }, run.Item1);
            Assert.IsTrue(run.Item3);
        }

        [DataTestMethod]
        [DataRow(35, "OutputClear")]
        [DataRow(59, "PulseDO3")]
        [DataRow(45, "OutputPulseEnable")]
        public void ASetupWriteLostOnceIsSentAgainAndLostEveryTimeStops(int address, string register)
        {
            var lost = false;
            var once = Confirm(write => { if (write.Address == address && !lost) { lost = true; return null; } return write; });
            CollectionAssert.AreEqual(new[] { 35, 59, 45 }.SelectMany(a => Enumerable.Repeat(a, a == address ? 2 : 1)).ToArray(), once.Item1);
            Assert.IsTrue(once.Item3);

            var never = Confirm(write => write.Address == address ? null : write);
            Assert.IsInstanceOfType(never.Item2, typeof(TimeoutException));
            StringAssert.Contains(never.Item2.Message, "BehaviorBoard-Main did not confirm " + register + " within 5 s");
            Assert.AreEqual(address, never.Item1.Last(), "nothing follows it");
            Assert.IsFalse(never.Item3);
        }

        [TestMethod]
        public void AReplyWithOtherPulsedLinesIsNoConfirmation()
        {
            var run = Confirm(write => write.Address == 45 ? HarpMessage.FromUInt16(45, MessageType.Write, 0) : write);
            StringAssert.Contains(run.Item2.Message, "did not confirm OutputPulseEnable");
        }

        // A board's reply is timestamped; the write it answers is not.
        [TestMethod]
        public void ATimestampedReplyConfirmsOnlyItsOwnValue()
        {
            var write = HarpMessage.FromUInt16(45, MessageType.Write, 0x3800);
            Assert.IsTrue(ConfirmedCommand.Echoes(HarpMessage.FromUInt16(45, 12.5, MessageType.Write, 0x3800), write));
            Assert.IsFalse(ConfirmedCommand.Echoes(HarpMessage.FromUInt16(45, 12.5, MessageType.Write, 0x1800), write));
            Assert.IsTrue(Confirm(sent => HarpMessage.FromUInt16(sent.Address, 12.5, MessageType.Write, sent.GetPayloadUInt16())).Item3);
        }

        [TestMethod]
        public void RepliesThatEndConfirmNothing()
        {
            var scheduler = new HistoricalScheduler();
            Exception error = null;
            PulseSetupWrites.Confirmed(PulseSetupWrites.Writes(PulsedRig("DO1, DO2, DO3", ZapitWiring), "BehaviorBoard-Main"), "BehaviorBoard-Main", Observable.Empty<HarpMessage>(), scheduler)
                .Subscribe(_ => { }, e => error = e);
            scheduler.AdvanceBy(ConfirmedCommand.StartConfirmLimit);
            StringAssert.Contains(error.Message, "did not confirm OutputClear");
        }

        [TestMethod]
        public void PulseLinesNeedNoZapitTrigger()
        {
            var rig = PulsedRig("DO1", "      DO1: { device: RewardValve, name: left }\n");
            Assert.AreEqual(DigitalOutputs.DO1, PulseEnabledLines.Find(rig, "BehaviorBoard-Main"));
        }

        // A valve on a line the board does not pulse would be opened by a reward and left open.
        [TestMethod]
        public void RefusesAValveLineThatIsNotPulsed()
        {
            var rig = PulsedRig("DO1", "      DO1: { device: RewardValve, name: left }\n      DO2: { device: RewardValve, name: right }\n");
            var ex = Assert.ThrowsException<InvalidOperationException>(() => PulseEnabledLines.Find(rig, "BehaviorBoard-Main"));
            StringAssert.Contains(ex.Message, "puts a RewardValve on DO2");
        }

        [TestMethod]
        public void HarpClockAgreesOnlyNearUtc()
        {
            var now = new DateTime(2026, 11, 13, 12, 0, 0, DateTimeKind.Utc);
            var harp = (now - new DateTime(1904, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
            Assert.IsTrue(HarpClockSet.Agrees(harp + 1.5, now, 2));
            Assert.IsFalse(HarpClockSet.Agrees(harp - 3, now, 2));
            Assert.IsFalse(HarpClockSet.Agrees(3600, now, 2), "a clock counting from power-on");
        }
    }
}
