using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reactive.Subjects;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

namespace CoenRigs.Zapit.Tests
{
    [TestClass]
    public partial class ZapitDaqTests
    {
        const string Trigger = "/Dev1/PFI0";
        static readonly string DataFolder = Path.Combine(AppContext.BaseDirectory, "Data");

        // The contract bank (the contract fixture, Data/make_fixture.py) unpacked into a new folder.
        static string Unpack()
        {
            var folder = Path.Combine(Path.GetTempPath(), "ZapitDaqTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            foreach (var name in new[] { "Settings_ZapitBank_T.json", "contract_conditions.yml" })
                File.Copy(Path.Combine(DataFolder, name), Path.Combine(folder, name));
            File.WriteAllBytes(Path.Combine(folder, "Settings_ZapitBank_T.bin"), Gunzip("Settings_ZapitBank_T.bin.gz"));
            return Path.Combine(folder, "Settings_ZapitBank_T.json");
        }

        static byte[] Gunzip(string name)
        {
            using var input = new GZipStream(File.OpenRead(Path.Combine(DataFolder, name)), CompressionMode.Decompress);
            using var output = new MemoryStream();
            input.CopyTo(output);
            return output.ToArray();
        }

        static ZapitDaqCommand Load(string path) => new ZapitDaqCommand { Kind = ZapitDaqCommandKind.LoadBank, Path = path };

        static ZapitDaqCommand Arm(int trial, int condition, bool laserOn, double powerMw, double durationSeconds) => new ZapitDaqCommand
        {
            Kind = ZapitDaqCommandKind.Arm, Trial = trial, Condition = condition, LaserOn = laserOn, PowerMw = powerMw, DurationSeconds = durationSeconds,
        };

        static ZapitDaqCommand EarlyStop(int trial) => new ZapitDaqCommand { Kind = ZapitDaqCommandKind.EarlyStop, Trial = trial };

        // A trial an EarlyStop may end, with a duration: streamed.
        static ZapitDaqCommand ArmUntilStopped(int trial, int condition, bool laserOn, double powerMw, double durationSeconds)
        {
            var arm = Arm(trial, condition, laserOn, powerMw, durationSeconds);
            arm.UntilStopped = true;
            return arm;
        }

        // The node on the simulated twin, on a clock the test moves. The twin refuses a write NI's would block on (one rig's
        // USB-6453: about 8000 samples past the generation), and Now moves the clock in 10 ms steps, each once the feeder has
        // 5000 samples written ahead, as the host's clock lets it; Jump moves it at once (an underflow, if a trial streams).
        sealed class Harness : IDisposable
        {
            double now;
            readonly Subject<ZapitDaqCommand> commands = new Subject<ZapitDaqCommand>();
            readonly BlockingCollection<ZapitDaqEvent> events = new BlockingCollection<ZapitDaqEvent>();
            readonly IDisposable subscription;
            public readonly SimulatedZapitDevice Device = new SimulatedZapitDevice { AutoTrigger = false, WriteAheadLimitSamples = 8000 };
            public readonly ZapitDaq Node;
            // Set on whichever thread delivers it: the monitor's Deliver can win the race to send a command's refusal (L2-M2).
            volatile Exception error;
            public Exception Error => error;

            // laserCeilingVolts: null is LaserMaxVolts; DefaultCeiling leaves LaserCeilingVolts unset, its default (0) as a launch without it.
            public const double DefaultCeiling = double.NaN;

            // wrap: a device over the twin, to inject a failure. laserEnable: a laser-enable line wired.
            public Harness(double sampleRate = 100000, double ceilingMw = double.PositiveInfinity, double laserMaxVolts = 5, double? laserCeilingVolts = null, long onboardSamples = 0, Func<SimulatedZapitDevice, IZapitDevice> wrap = null, double laserOffVolts = 0, bool laserEnable = false)
            {
                Device.Clock = () => Volatile.Read(ref now);
                Device.LaserEnableWired = laserEnable;
                Device.OnboardSamples = onboardSamples;
                var node = Node = new ZapitDaq
                {
                    SampleRate = sampleRate,
                    TriggerTerminal = Trigger, CeilingMw = ceilingMw, LaserMaxVolts = laserMaxVolts, LaserOffVolts = laserOffVolts, DeviceFactory = () => wrap == null ? Device : wrap(Device),
                };
                if (laserCeilingVolts == null) node.LaserCeilingVolts = laserMaxVolts;
                else if (!double.IsNaN(laserCeilingVolts.Value)) node.LaserCeilingVolts = laserCeilingVolts.Value;
                subscription = node.Process(commands).Subscribe(events.Add, e => error = e);
            }

            public double Now
            {
                set
                {
                    var at = Volatile.Read(ref now);
                    do
                    {
                        at = Math.Min(value, at + 0.01);
                        Volatile.Write(ref now, at);
                        Assert.IsTrue(Device.AwaitWritesAhead(5000), $"The feeder fell behind at {at} s.");
                    }
                    while (at < value);
                }
            }

            public double Jump { set => Volatile.Write(ref now, value); }

            public void Send(ZapitDaqCommand command) => commands.OnNext(command);

            public ZapitDaqEvent Next(ZapitDaqEventKind kind)
            {
                Assert.IsTrue(events.TryTake(out var e, 5000), $"No {kind} event came.");
                Assert.AreEqual(kind, e.Kind);
                return e;
            }

            public void NothingNext() => Assert.IsFalse(events.TryTake(out var e, 50), $"Unexpected {e?.Kind}.");

            public string ErrorMessage(ZapitDaqCommand command)
            {
                Send(command);
                Assert.IsTrue(SpinWait.SpinUntil(() => error != null, 5000), $"{command} was not refused.");
                return Error.Message;
            }

            // A refusal as an event (Refused): the experiment runs on.
            public string Refusal(ZapitDaqCommand command)
            {
                Send(command);
                var detail = Next(ZapitDaqEventKind.Refused).Detail;
                Assert.IsNull(Error, $"{command} stopped the experiment: {Error?.Message}");
                return detail;
            }

            public void Dispose() => subscription.Dispose();
        }

        static void AssertZeros(double[] volts) => CollectionAssert.AreEqual(new double[4], volts);

        static double[] Column(double[,] samples, int i) => Enumerable.Range(0, 4).Select(c => samples[c, i]).ToArray();

        [TestMethod]
        public void TrialsMatchTheAppsWaveforms()
        {
            var bank = ZapitBank.Load(Unpack());
            var expected = JObject.Parse(File.ReadAllText(Path.Combine(DataFolder, "contract_expected.json")));
            var floats = Gunzip("contract_expected.bin.gz");
            int at = 0;
            foreach (var c in expected["cases"])
            {
                int condition = (int)c["condition"], cycles = (int)c["cycles"], rows = (int)c["rows"];
                var got = bank.Assemble(condition, bank.Variant(condition, (bool)c["laser_on"], (double)c["power_mw"]), cycles);
                Assert.AreEqual(rows, got.GetLength(1), c.ToString());
                for (int row = 0; row < rows; row++)
                    for (int channel = 0; channel < 4; channel++)
                        Assert.AreEqual(BitConverter.ToSingle(floats, (at + row * 4 + channel) * 4), got[channel, row], 1e-5, $"{c} row {row} channel {channel}");
                at += rows * 4;
            }
            Assert.AreEqual(floats.Length, at * 4);
        }

        [TestMethod]
        public void ATrialArmsOnTheTriggerLineAndZeroesAtItsEnd()
        {
            using var h = new Harness();
            h.Send(Load(Unpack()));
            var bank = h.Next(ZapitDaqEventKind.BankLoaded).Bank;
            Assert.AreEqual(3, bank.Conditions.Count);
            Assert.AreEqual(2, bank.Conditions[0].PointCount);

            h.Send(Arm(1, 1, true, 8.0, 0.05));
            var armed = h.Next(ZapitDaqEventKind.Armed);
            Assert.AreEqual(30000, armed.Samples);   // 2 cycles of 2500 and the 250 ms ramp
            Assert.AreEqual(8.0, armed.PowerMw);
            Assert.IsTrue(armed.ArmSeconds >= 0);
            Assert.IsTrue(h.Device.HasClockedTask);
            Assert.AreEqual(Trigger, h.Device.LastTriggerTerminal);
            AssertZeros(h.Device.OnDemandWrites.Last());
            var buffer = h.Device.LastBuffer;
            var expected = bank.Assemble(1, bank.Variant(1, true, 8.0), 2);
            CollectionAssert.AreEqual(expected.Cast<double>().ToArray(), buffer.Cast<double>().ToArray());
            h.NothingNext();   // no trigger yet

            h.Device.Trigger();
            h.Now = 0.001;
            Assert.AreEqual(1, h.Next(ZapitDaqEventKind.Started).Trial);
            h.Now = 1;
            var ended = h.Next(ZapitDaqEventKind.Ended);
            Assert.AreEqual(30000, ended.SamplesGenerated);
            Assert.IsFalse(h.Device.HasClockedTask);
            AssertZeros(h.Device.OnDemandWrites.Last());
            AssertZeros(new[] { 0, 0, buffer[2, 29999], buffer[3, 29999] });
            Assert.IsNull(h.Error);
        }

        [TestMethod]
        public void ATrialNeverTriggeredIsStoppedByTheNextArmButAPlayingOneRefusesIt()
        {
            using var h = new Harness();
            h.Send(Load(Unpack()));
            h.Next(ZapitDaqEventKind.BankLoaded);
            h.Send(Arm(1, 2, false, 0, 0.05));
            h.Next(ZapitDaqEventKind.Armed);
            h.Send(Arm(2, 2, true, 2.0, 0.05));
            Assert.AreEqual(1, h.Next(ZapitDaqEventKind.Stopped).Trial);
            Assert.AreEqual(2, h.Next(ZapitDaqEventKind.Armed).Trial);
            h.Device.Trigger();
            h.Now = 0.001;
            h.Next(ZapitDaqEventKind.Started);
            StringAssert.Contains(h.ErrorMessage(Arm(3, 1, true, 2.0, 0.05)), "Trial 3 cannot arm while trial 2 still plays");
        }

        // Audit F F1: an Arm the moment the last trial's samples are all generated raced the monitor's 1 ms poll and stopped
        // the workflow (30 of 30 probe runs); Arm now looks for itself. The Trigger command is the twin's line.
        [TestMethod]
        public void AnArmAsTheLastTrialEndsFindsItEnded()
        {
            for (int rep = 0; rep < 20; rep++)
            {
                using var h = new Harness();
                h.Send(Load(Unpack()));
                h.Next(ZapitDaqEventKind.BankLoaded);
                h.Send(Arm(1, 1, true, 2.0, 0.1));
                var armed = h.Next(ZapitDaqEventKind.Armed);
                Assert.AreEqual(0.35, armed.TrialSeconds, 1e-12, "4 whole 25 ms cycles and the 250 ms ramp");
                h.Now = 1.0;
                h.Send(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Trigger });
                h.Now = 1.001;
                h.Next(ZapitDaqEventKind.Started);
                h.Now = 1.0 + armed.TrialSeconds;
                h.Send(Arm(2, 2, false, 0, 0.1));
                Assert.IsNull(h.Error, $"rep {rep}: {h.Error?.Message}");
                Assert.AreEqual(1, h.Next(ZapitDaqEventKind.Ended).Trial);
                Assert.AreEqual(2, h.Next(ZapitDaqEventKind.Armed).Trial);
            }
        }

        [TestMethod]
        public void AnEarlyStopRampsThenEndsAtZeroOnLaserAndLed()
        {
            using var h = new Harness();
            h.Send(Load(Unpack()));
            var bank = h.Next(ZapitDaqEventKind.BankLoaded).Bank;
            var variant = bank.Variant(1, true, 40.0);
            h.Send(ArmUntilStopped(4, 1, true, 40.0, 0.75));   // until stopped: 0.75 s and the ramp, 1 s, streamed
            var armed = h.Next(ZapitDaqEventKind.Armed);
            Assert.AreEqual(100000, armed.Samples);
            Assert.IsTrue(armed.Streamed);
            // The first window before the start: Arm writes to the last laser sample at 0 V within the 6253 the feeder keeps
            // ahead (the 10000-sample lead less the longest write, 1247 samples to a laser sample at 0 V, and the 2500-sample
            // cycle). The feeder, woken before Armed, may already have topped that up by one write while below 6253, so up to
            // 6253 + 1247 ahead, which still keeps an early stop's ramp within the lead: read here, either can be seen.
            Assert.IsTrue(h.Device.SamplesWritten > 6253 - 1247 && h.Device.SamplesWritten <= 6253 + 1247, $"first window {h.Device.SamplesWritten}");
            Assert.AreEqual(0, h.Device.MaxLaserAtWriteEnd);
            var whole = bank.Assemble(1, variant, 30);
            h.Device.Trigger();
            h.Now = 0.1234;
            h.Next(ZapitDaqEventKind.Started);

            h.Send(EarlyStop(3));   // another trial's: ignored
            h.Send(EarlyStop(4));
            h.NothingNext();
            // 12340 generated, the feeder 5000 to 7500 samples ahead: the ramp starts on the first cycle boundary at or after
            // the samples written, within ZapitDaq.EarlyStopLeadSeconds (10000 samples), and lasts 25000 samples.
            h.Now = 0.5;
            var stopped = h.Next(ZapitDaqEventKind.Stopped);
            Assert.AreEqual(12340, stopped.EarlyStopAt);
            long from = stopped.RampFrom;
            Assert.IsTrue(from % 2500 == 0 && from - 12340 >= 5000 && from - 12340 < 10000, $"ramp from {from}");
            Assert.IsTrue(stopped.SamplesGenerated >= from + 25000 && stopped.SamplesGenerated < 100000);
            var cut = bank.Assemble(1, variant, (int)(from / 2500));
            Assert.AreEqual(from + 25000, cut.GetLength(1));
            var buffer = h.Device.LastBuffer;
            for (int i = 0; i < from; i++) CollectionAssert.AreEqual(Column(whole, i), Column(buffer, i), $"sample {i}");
            for (long i = from; i < cut.GetLength(1); i++) CollectionAssert.AreEqual(Column(cut, (int)i), Column(buffer, (int)i), $"sample {i}");
            for (long i = from + 24999; i < h.Device.LastSamplesGenerated; i++) Assert.IsTrue(buffer[2, i] == 0 && buffer[3, i] == 0, $"Sample {i} is not dark.");
            Assert.IsTrue(Enumerable.Range((int)from, 1000).Any(i => buffer[2, i] > 0), "The ramp has no light.");
            Assert.IsTrue(h.Device.LargestStartedWrite <= 1247, $"a write of {h.Device.LargestStartedWrite} samples");
            Assert.IsTrue(h.Device.MaxLaserAtWriteEnd <= 1e-4, $"a write ended with the laser at {h.Device.MaxLaserAtWriteEnd} V");
            Assert.IsTrue(stopped.MinSamplesAhead >= 4000, $"min ahead {stopped.MinSamplesAhead}");
            Assert.IsFalse(h.Device.HasClockedTask);
            AssertZeros(h.Device.OnDemandWrites.Last());
            AssertZeros(h.Device.Outputs);
            Assert.AreEqual(from + 25000, stopped.SamplesGenerated, "nothing written past the ramp: the DAQ stops itself there");
            Assert.IsNull(h.Error);
        }

        // The early stop lands within the lead and in phase with the scan wherever in a cycle it comes, on one rig's FIFO; the
        // trial is Stopped once its ramp has played, not before.
        [TestMethod]
        public void AnEarlyStopRampsWithinTheLeadOnACycleBoundaryWhereverItComes()
        {
            var path = Unpack();
            for (long at = 20000; at < 22500; at += 250)
                using (var h = new Harness(onboardSamples: 4095))
                {
                    h.Send(Load(path));
                    h.Next(ZapitDaqEventKind.BankLoaded);
                    h.Send(ArmUntilStopped(1, 1, true, 8.0, 2.0));
                    Assert.IsTrue(h.Next(ZapitDaqEventKind.Armed).Streamed);
                    h.Device.Trigger();
                    h.Now = at / 100000.0;
                    h.Next(ZapitDaqEventKind.Started);
                    h.Send(EarlyStop(1));
                    h.NothingNext();
                    // The ramp is 25000 samples from a boundary under 10000 past `at`: no Stopped before 25000 + `at` is generated.
                    h.Now = (at + 25000) / 100000.0;
                    h.NothingNext();
                    h.Now = (at + 10000 + 25000) / 100000.0;
                    var stopped = h.Next(ZapitDaqEventKind.Stopped);
                    Assert.AreEqual(at, stopped.EarlyStopAt);
                    Assert.IsTrue(stopped.RampFrom % 2500 == 0 && stopped.RampFrom >= at && stopped.RampFrom - at < 10000, $"{at}: ramp from {stopped.RampFrom}");
                    Assert.IsTrue(stopped.SamplesGenerated >= stopped.RampFrom + 25000, $"{at}: stopped at {stopped.SamplesGenerated}");
                    Assert.IsNull(h.Error, $"{at}: {h.Error?.Message}");
                    Assert.AreEqual(stopped.RampFrom + 25000, stopped.SamplesGenerated, $"{at}: the DAQ stops itself at the ramp's end");
                    AssertZeros(h.Device.Outputs);
                }
        }

        // A trial whose end is fixed at Arm (a duration, not UntilStopped) is written whole, as it ran on a rig; an EarlyStop once
        // it plays writes nothing (NI's write into its running buffer waits until those samples are generated, holding the
        // gate): its own ramp ends it where it was armed to.
        [TestMethod]
        public void ATimedTrialIsWrittenWholeAndAnEarlyStopLeavesItsOwnRamp()
        {
            using var h = new Harness(onboardSamples: 4095);
            h.Send(Load(Unpack()));
            h.Next(ZapitDaqEventKind.BankLoaded);
            h.Send(Arm(1, 1, true, 8.0, 0.5));
            var armed = h.Next(ZapitDaqEventKind.Armed);
            Assert.IsFalse(armed.Streamed);
            Assert.AreEqual(75000, armed.Samples);
            Assert.AreEqual(75000, h.Device.SamplesWritten);
            var before = (double[,])h.Device.LastBuffer.Clone();
            h.Device.Trigger();
            h.Now = 0.1;
            h.Next(ZapitDaqEventKind.Started);
            h.Send(EarlyStop(1));
            h.Now = 0.7;
            h.NothingNext();
            h.Now = 0.76;
            var ended = h.Next(ZapitDaqEventKind.Ended);
            Assert.AreEqual(75000, ended.SamplesGenerated);
            Assert.AreEqual(-1, ended.RampFrom);
            CollectionAssert.AreEqual(before.Cast<double>().ToArray(), h.Device.LastBuffer.Cast<double>().ToArray());
            Assert.IsNull(h.Error);
        }

        // An underflow (the DAQ's generation catches up with the feeder: NI stops it, the lines holding the last sample written,
        // which has the laser at 0 V) zeroes every line at once and is logged as the trial's Underflowed event, its last; the
        // experiment runs on (26 Nov 2026: zero, log, carry on), and the next trials arm and play. The experiment's third
        // underflow (ZapitDaq.UnderflowLimit) stops the workflow.
        [TestMethod]
        public void AnUnderflowZeroesTheLinesAndTheExperimentRunsOnUntilTheThird()
        {
            Assert.AreEqual(3, ZapitDaq.UnderflowLimit);
            using var h = new Harness(onboardSamples: 4095);
            h.Send(Load(Unpack()));
            h.Next(ZapitDaqEventKind.BankLoaded);
            double at = 0;
            int trial = 0;
            ZapitDaqEvent Underflow()
            {
                h.Send(ArmUntilStopped(++trial, 1, true, 40.0, 0.75));
                h.Next(ZapitDaqEventKind.Armed);
                h.Device.Trigger();
                h.Now = at + 0.05;
                h.Next(ZapitDaqEventKind.Started);
                h.Jump = at += 0.5;   // a 450 ms stall of the feeder
                var underflowed = h.Next(ZapitDaqEventKind.Underflowed);
                Assert.AreEqual(trial, underflowed.Trial);
                Assert.AreEqual(0, underflowed.MinSamplesAhead);
                Assert.IsTrue(underflowed.SamplesGenerated < underflowed.Samples);
                StringAssert.Contains(underflowed.Detail, $"ZapitDaq's trial {trial} failed at sample");
                StringAssert.Contains(underflowed.Detail, "every line was zeroed at once, the laser ending without its ramp");
                StringAssert.Contains(underflowed.Detail, "prevent the regeneration of old samples");
                Assert.AreEqual(0, h.Device.HeldAtUnderflow[2], "the DAQ held a sample with the laser on");
                Assert.IsFalse(h.Device.HasClockedTask);
                AssertZeros(h.Device.OnDemandWrites.Last());
                AssertZeros(h.Device.Outputs);
                return underflowed;
            }

            for (int n = 1; n <= 2; n++)
            {
                var underflowed = Underflow();
                Assert.AreEqual(n, underflowed.Underflows);
                StringAssert.Contains(underflowed.Detail, $"and the experiment runs on (underflow {n} of the 3 that stop it)");
                h.NothingNext();
                Assert.IsNull(h.Error, $"underflow {n} stopped the experiment: {h.Error?.Message}");
                Assert.AreEqual(n, h.Device.Underflows);
            }
            // The experiment ran on: a timed trial and a streamed one play to their ends, the count carried on their events.
            h.Send(Arm(++trial, 2, false, 0, 0.1));
            Assert.AreEqual(2, h.Next(ZapitDaqEventKind.Armed).Underflows);
            h.Device.Trigger();
            h.Now = at += 0.5;
            h.Next(ZapitDaqEventKind.Started);
            Assert.AreEqual(2, h.Next(ZapitDaqEventKind.Ended).Underflows);
            h.Send(ArmUntilStopped(++trial, 1, true, 8.0, 0.2));
            Assert.IsTrue(h.Next(ZapitDaqEventKind.Armed).Streamed);
            h.Device.Trigger();
            h.Now = at += 0.6;
            h.Next(ZapitDaqEventKind.Started);
            var ended = h.Next(ZapitDaqEventKind.Ended);
            Assert.AreEqual(ended.Samples, ended.SamplesGenerated);
            Assert.IsNull(h.Error, h.Error?.Message);

            var third = Underflow();
            Assert.AreEqual(3, third.Underflows);
            StringAssert.Contains(third.Detail, "and the workflow stopped at the experiment's underflow 3 (ZapitDaq.UnderflowLimit)");
            for (int i = 0; i < 500 && h.Error == null; i++) Thread.Sleep(10);
            Assert.IsNotNull(h.Error, "the third underflow was not an error");
            Assert.AreEqual(third.Detail, h.Error.Message);
            Assert.AreEqual(3, h.Device.Underflows);
        }

        // A device whose writes fail once Fail is set (a USB card unplugged, say): not an underflow.
        sealed class WriteFails : IZapitDevice
        {
            public readonly SimulatedZapitDevice Twin;
            public volatile bool Fail;
            public WriteFails(SimulatedZapitDevice twin) => Twin = twin;
            public void WriteOnDemand(double[] volts) => Twin.WriteOnDemand(volts);
            public void ArmFinite(double[,] samples, double sampleRate, string triggerTerminal) => Twin.ArmFinite(samples, sampleRate, triggerTerminal);
            public void CreateFinite(long samples, double sampleRate, string triggerTerminal) => Twin.CreateFinite(samples, sampleRate, triggerTerminal);
            public void Write(double[,] samples)
            {
                if (Fail) throw new InvalidOperationException("DAQmx: the device was removed.");
                Twin.Write(samples);
            }
            public void StartClocked() => Twin.StartClocked();
            public double LaserEnableAboveVolts { get => Twin.LaserEnableAboveVolts; set => Twin.LaserEnableAboveVolts = value; }
            public long SamplesGenerated => Twin.SamplesGenerated;
            public long OnboardSamples => Twin.OnboardSamples;
            public bool HasClockedTask => Twin.HasClockedTask;
            public bool IsDone => Twin.IsDone;
            public void StopClocked() => Twin.StopClocked();
            public double[] Staircase(double[,] samples, double sampleRate) => Twin.Staircase(samples, sampleRate);
            public void Dispose() => Twin.Dispose();
        }

        // Any other failure of a streamed trial's DAQ before its ramp's end is zeroed and logged the same way, but stops the
        // workflow at once and is not counted as an underflow.
        [TestMethod]
        public void AStreamedTrialsOtherDaqFailureIsAnErrorAtOnce()
        {
            WriteFails device = null;
            using var h = new Harness(onboardSamples: 4095, wrap: twin => device = new WriteFails(twin));
            h.Send(Load(Unpack()));
            h.Next(ZapitDaqEventKind.BankLoaded);
            h.Send(ArmUntilStopped(1, 1, true, 40.0, 0.75));
            h.Next(ZapitDaqEventKind.Armed);
            h.Device.Trigger();
            h.Now = 0.05;
            h.Next(ZapitDaqEventKind.Started);
            device.Fail = true;
            h.Jump = 0.06;
            var failed = h.Next(ZapitDaqEventKind.Underflowed);
            Assert.AreEqual(0, failed.Underflows);
            StringAssert.Contains(failed.Detail, "every line was zeroed at once, the laser ending without its ramp, and the workflow stopped: DAQmx: the device was removed.");
            for (int i = 0; i < 500 && h.Error == null; i++) Thread.Sleep(10);
            Assert.IsNotNull(h.Error, "the failure was not an error");
            Assert.AreEqual(failed.Detail, h.Error.Message);
            Assert.AreEqual(0, h.Device.Underflows);
            Assert.IsFalse(h.Device.HasClockedTask);
            AssertZeros(h.Device.Outputs);
        }

        // Zero (the workflow's, and Zapit-Main.LaserOff's) cuts a trial at once, written whole or streamed, started or not:
        // unlike an EarlyStop, which a timed trial ignores once started (decided 26 Nov 2026).
        [TestMethod]
        public void AZeroCutsAStartedTrialAtOnceStreamedOrWrittenWhole()
        {
            foreach (var streamed in new[] { false, true })
            {
                using var h = new Harness(onboardSamples: 4095);
                h.Send(Load(Unpack()));
                h.Next(ZapitDaqEventKind.BankLoaded);
                h.Send(streamed ? ArmUntilStopped(1, 1, true, 8.0, 0.5) : Arm(1, 1, true, 8.0, 0.5));
                Assert.AreEqual(streamed, h.Next(ZapitDaqEventKind.Armed).Streamed);
                h.Device.Trigger();
                h.Now = 0.1;
                h.Next(ZapitDaqEventKind.Started);
                h.Send(EarlyStop(1));
                if (!streamed) h.NothingNext();
                h.Send(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Zero });
                var zeroed = h.Next(ZapitDaqEventKind.Zeroed);
                Assert.AreEqual(1, zeroed.Trial, $"streamed {streamed}");
                Assert.IsTrue(zeroed.SamplesGenerated < 20000, $"streamed {streamed}: zeroed at {zeroed.SamplesGenerated}");
                h.Send(EarlyStop(1));   // the trial loop's LaserBackstop after the stop's Zero: the trial is over, so nothing
                h.NothingNext();
                Assert.IsFalse(h.Device.HasClockedTask);
                AssertZeros(h.Device.Outputs);
                Assert.IsNull(h.Error, h.Error?.Message);
            }
        }

        // 26 Nov 2026: a DAQ that runs out of samples holds the last one written, so every write ends on a laser sample at
        // 0 V (the galvos' blanking: in one rig's bank two 43-sample runs per 2500-sample cycle, whose last sample has the laser on).
        // An underflow wherever it comes, in each laser-on condition of the contract bank (condition 3's runs are 4 to 6
        // samples long), holds the laser at 0 V.
        [TestMethod]
        public void AnUnderflowAnywhereHoldsTheLaserAtZero()
        {
            var path = Unpack();
            foreach (var condition in new[] { 1, 2, 3 })
                for (double at = 0.05; at < 0.08; at += 0.0017)
                    using (var h = new Harness(onboardSamples: 4095))
                    {
                        h.Send(Load(path));
                        h.Next(ZapitDaqEventKind.BankLoaded);
                        h.Send(ArmUntilStopped(1, condition, true, 40.0, 0.75));
                        h.Next(ZapitDaqEventKind.Armed);
                        h.Device.Trigger();
                        h.Now = at;
                        h.Next(ZapitDaqEventKind.Started);
                        h.Jump = at + 0.2;
                        h.Next(ZapitDaqEventKind.Underflowed);
                        Assert.IsTrue(h.Device.HeldAtUnderflow[2] <= 1e-4, $"condition {condition} at {at} s: held the laser at {h.Device.HeldAtUnderflow[2]} V");
                        Assert.IsTrue(h.Device.MaxLaserAtWriteEnd <= 1e-4, $"condition {condition}: a write ended with the laser at {h.Device.MaxLaserAtWriteEnd} V");
                        AssertZeros(h.Device.Outputs);
                    }
        }

        // A bank whose laser cycle has no sample at 0 V cannot end its writes with the laser off: its streamed trials are
        // refused before any task exists, saying why; its timed trials (written whole) still run.
        [TestMethod]
        public void ABankWithNoLaserZeroInACycleIsRefusedForStreamedTrials()
        {
            var path = Unpack();
            var index = JObject.Parse(File.ReadAllText(path));
            var cycle = index["conditions"][2]["variants"][0]["laser_cycle"];   // condition 3 at 2 mW
            int scanRows = (int)index["scan_rows"], offset = (int)cycle["offset"], length = (int)cycle["length"];
            var bin = Path.ChangeExtension(path, ".bin");
            var raw = File.ReadAllBytes(bin);
            for (int i = 0; i < length; i++)
            {
                int at = (scanRows * 3 + offset + i) * 4;
                if (BitConverter.ToSingle(raw, at) <= 1e-4) BitConverter.GetBytes(0.01f).CopyTo(raw, at);
            }
            File.WriteAllBytes(bin, raw);
            using (var sha = System.Security.Cryptography.SHA256.Create())
                index["hashes"]["bin"] = string.Concat(sha.ComputeHash(raw).Select(b => b.ToString("x2")));
            File.WriteAllText(path, index.ToString());
            using (var h = new Harness(onboardSamples: 4095))
            {
                h.Send(Load(path));
                h.Next(ZapitDaqEventKind.BankLoaded);
                h.Send(Arm(1, 1, true, 8.0, 0.05));
                Assert.IsFalse(h.Next(ZapitDaqEventKind.Armed).Streamed);
                var message = h.ErrorMessage(ArmUntilStopped(2, 1, true, 8.0, 0.75));
                StringAssert.Contains(message, "The Zapit bank's condition 3 at 2 mW has no laser sample at 0 V in its scan cycle, so a streamed trial's DAQ could hold the laser on");
                Assert.IsFalse(h.Device.HasClockedTask);
                AssertZeros(h.Device.Outputs);
            }
        }

        // An underflow once the ramp has played (only laser and LED at 0 V were left to write) is a clean Stopped.
        [TestMethod]
        public void AnUnderflowAfterTheRampsEndIsAStop()
        {
            using var h = new Harness(onboardSamples: 4095);
            h.Send(Load(Unpack()));
            h.Next(ZapitDaqEventKind.BankLoaded);
            h.Send(ArmUntilStopped(1, 1, true, 40.0, 0.75));
            h.Next(ZapitDaqEventKind.Armed);
            h.Device.Trigger();
            h.Now = 0.2;
            h.Next(ZapitDaqEventKind.Started);
            h.Send(EarlyStop(1));
            h.NothingNext();
            // Written 25000 to 27500 at the EarlyStop: the ramp from 25000 or 27500 ends at 50000 or 52500. At 48000 generated,
            // short of both, the feeder (5000 or more ahead) has written past both.
            h.Now = 0.48;
            h.NothingNext();
            h.Jump = 0.99;
            var stopped = h.Next(ZapitDaqEventKind.Stopped);
            Assert.IsTrue(stopped.SamplesGenerated >= stopped.RampFrom + 25000, $"stopped at {stopped.SamplesGenerated}, ramp from {stopped.RampFrom}");
            Assert.AreEqual(1, h.Device.Underflows);
            Assert.IsNull(h.Error, h.Error?.Message);
            AssertZeros(h.Device.OnDemandWrites.Last());
            AssertZeros(h.Device.Outputs);
        }

        // 26 Nov 2026: a trial cut short ran out of samples at its ramp's end but NI's count stayed short of it, and the
        // trial never ended (no Stopped in 6 s). With all its samples written the feeder asks whether the task is done, which
        // reports the run-out: Stopped.
        [TestMethod]
        public void ACutTrialEndsThoughTheDaqsCountStaysShortOfItsEnd()
        {
            using var h = new Harness(onboardSamples: 4095);
            h.Device.UnderflowCountShortSamples = 100;
            h.Send(Load(Unpack()));
            h.Next(ZapitDaqEventKind.BankLoaded);
            h.Send(ArmUntilStopped(1, 1, true, 40.0, 0.75));
            h.Next(ZapitDaqEventKind.Armed);
            h.Device.Trigger();
            h.Now = 0.2;
            h.Next(ZapitDaqEventKind.Started);
            h.Send(EarlyStop(1));
            h.Now = 0.6;
            var stopped = h.Next(ZapitDaqEventKind.Stopped);
            Assert.AreEqual(stopped.RampFrom + 25000, stopped.SamplesGenerated);
            Assert.IsNull(h.Error, h.Error?.Message);
            AssertZeros(h.Device.Outputs);
        }

        // Every streamed sample comes from the trial checked at Arm: a ceiling lowered after LoadBank refuses the trial
        // before any task exists.
        [TestMethod]
        public void AStreamedTrialsSamplesAreCheckedAgainstTheCeilingAtArm()
        {
            using var h = new Harness();
            h.Send(Load(Unpack()));
            h.Next(ZapitDaqEventKind.BankLoaded);
            h.Node.LaserCeilingVolts = 0.01;
            StringAssert.Contains(h.ErrorMessage(ArmUntilStopped(1, 1, true, 40.0, 0.75)), "Trial 1's bank samples drive the laser to");
            Assert.IsFalse(h.Device.HasClockedTask);
            Assert.AreEqual(0, h.Device.SamplesWritten);
            AssertZeros(h.Device.Outputs);
        }

        [TestMethod]
        public void AnEarlyStopBeforeTheTriggerStopsAtOnce()
        {
            using var h = new Harness();
            h.Send(Load(Unpack()));
            h.Next(ZapitDaqEventKind.BankLoaded);
            h.Send(ArmUntilStopped(1, 3, true, 2.0, 0.75));
            h.Next(ZapitDaqEventKind.Armed);
            h.Send(EarlyStop(1));
            Assert.AreEqual(0, h.Next(ZapitDaqEventKind.Stopped).SamplesGenerated);
            Assert.IsFalse(h.Device.HasClockedTask);
            AssertZeros(h.Device.OnDemandWrites.Last());
        }

        [TestMethod]
        public void UnsubscribingZeroesEveryLine()
        {
            var h = new Harness();
            h.Send(Load(Unpack()));
            h.Next(ZapitDaqEventKind.BankLoaded);
            h.Send(ArmUntilStopped(1, 1, true, 40.0, 0.75));
            h.Next(ZapitDaqEventKind.Armed);
            h.Device.Trigger();
            h.Now = 0.01;
            h.Next(ZapitDaqEventKind.Started);
            var writes = h.Device.OnDemandWrites.Count;
            h.Dispose();
            Assert.IsFalse(h.Device.HasClockedTask);
            Assert.AreEqual(writes + 1, h.Device.OnDemandWrites.Count);
            AssertZeros(h.Device.OnDemandWrites.Last());
        }

        // LaserOff during a grid run: a Zero on one thread, its Zeroed waiting for the setup node's lock, which the camera's
        // thread holds as it sends the next Point. No event is sent under ZapitDaq's own lock, so the Point goes through
        // (its Pointed delivered by the thread already delivering) and both threads finish.
        [TestMethod]
        public void AZeroWhoseEventWaitsOnASubscriberDoesNotBlockAnotherThreadsPoint()
        {
            var node = new ZapitDaq { SampleRate = 100000, CeilingMw = 1e9, LaserMaxVolts = 5, LaserCeilingVolts = 5, Simulated = true };
            var commands = new Subject<ZapitDaqCommand>();
            var setupLock = new object();
            var zeroedWaits = new ManualResetEventSlim();
            var kinds = new BlockingCollection<ZapitDaqEventKind>();
            var subscription = node.Process(commands).Subscribe(e =>
            {
                if (e.Kind == ZapitDaqEventKind.Zeroed)
                {
                    zeroedWaits.Set();
                    lock (setupLock) { }
                }
                kinds.Add(e.Kind);
            });
            var pointSent = new ManualResetEventSlim();
            var camera = new Thread(() =>
            {
                lock (setupLock)
                {
                    zeroedWaits.Wait(5000);
                    commands.OnNext(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Point, GalvoXVolts = 1, GalvoYVolts = 2, LaserVolts = 0.5 });
                    pointSent.Set();
                }
            }) { IsBackground = true };
            camera.Start();
            var laserOff = new Thread(() => commands.OnNext(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Zero })) { IsBackground = true };
            laserOff.Start();
            Assert.IsTrue(pointSent.Wait(5000), "the Point waited on ZapitDaq while its Zeroed waited on the Point's sender: deadlock");
            Assert.IsTrue(laserOff.Join(5000) && camera.Join(5000));
            Assert.IsTrue(kinds.TryTake(out var first, 5000));
            Assert.IsTrue(kinds.TryTake(out var second, 5000));
            CollectionAssert.AreEqual(new[] { ZapitDaqEventKind.Zeroed, ZapitDaqEventKind.Pointed }, new[] { first, second }, "in the order ZapitDaq did them");
            subscription.Dispose();   // only once the threads are free: a deadlocked experiment would hold its lock for ever
        }

        // The monitor delivers a trial's Started to a subscriber waiting on a lock the disposing thread holds (as a node
        // disposed on an error path under its own lock): Dispose returns once its wait on the monitor runs out.
        [TestMethod]
        public void DisposeDoesNotWaitForeverOnAMonitorHeldBySubscriber()
        {
            var node = new ZapitDaq { SampleRate = 100000, CeilingMw = 1e9, LaserMaxVolts = 5, LaserCeilingVolts = 5, Simulated = true };
            var commands = new Subject<ZapitDaqCommand>();
            var setupLock = new object();
            var monitorWaits = new ManualResetEventSlim();
            var subscription = node.Process(commands).Subscribe(e =>
            {
                if (Thread.CurrentThread.Name != "ZapitDaq" || monitorWaits.IsSet) return;
                monitorWaits.Set();
                lock (setupLock) { }
            });
            commands.OnNext(Load(Unpack()));
            lock (setupLock)
            {
                commands.OnNext(Arm(1, 1, true, 2.0, 0.05));
                commands.OnNext(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Trigger });
                Assert.IsTrue(monitorWaits.Wait(5000), "the monitor delivered no event");
                var disposer = new Thread(subscription.Dispose) { IsBackground = true };
                disposer.Start();
                Assert.IsTrue(disposer.Join(5000), "Dispose waited on the monitor, which waited on this thread's lock");
            }
        }

        // The twin whose count read fails once Fail is set, so the monitor's poll sends an error from its own thread.
        sealed class PollFails : IZapitDevice
        {
            public readonly SimulatedZapitDevice Twin = new SimulatedZapitDevice { AutoTrigger = false };
            public volatile bool Fail;
            public void WriteOnDemand(double[] volts) => Twin.WriteOnDemand(volts);
            public void ArmFinite(double[,] samples, double sampleRate, string triggerTerminal) => Twin.ArmFinite(samples, sampleRate, triggerTerminal);
            public void CreateFinite(long samples, double sampleRate, string triggerTerminal) => Twin.CreateFinite(samples, sampleRate, triggerTerminal);
            public void Write(double[,] samples) => Twin.Write(samples);
            public void StartClocked() => Twin.StartClocked();
            public double LaserEnableAboveVolts { get => Twin.LaserEnableAboveVolts; set => Twin.LaserEnableAboveVolts = value; }
            public long SamplesGenerated => Fail ? throw new InvalidOperationException("DAQmx: the device was removed.") : Twin.SamplesGenerated;
            public long OnboardSamples => Twin.OnboardSamples;
            public bool HasClockedTask => Twin.HasClockedTask;
            public bool IsDone => Twin.IsDone;
            public void StopClocked() => Twin.StopClocked();
            public double[] Staircase(double[,] samples, double sampleRate) => Twin.Staircase(samples, sampleRate);
            public void Dispose() => Twin.Dispose();
        }

        // A subscriber that throws from OnError on the monitor's thread is written to the log, not left to end the process.
        [TestMethod]
        public void ASubscriberThrowingFromOnErrorOnTheMonitorDoesNotEndTheProcess()
        {
            var device = new PollFails();
            var node = new ZapitDaq { SampleRate = 100000, CeilingMw = 1e9, LaserMaxVolts = 5, LaserCeilingVolts = 5, DeviceFactory = () => device };
            var commands = new Subject<ZapitDaqCommand>();
            var thrown = new ManualResetEventSlim();
            var log = new StringWriter();
            var stderr = Console.Error;
            Console.SetError(log);
            try
            {
                using (node.Process(commands).Subscribe(_ => { }, e => { thrown.Set(); throw new InvalidOperationException("the subscriber's own failure"); }))
                {
                    commands.OnNext(Load(Unpack()));
                    commands.OnNext(Arm(1, 1, true, 2.0, 0.05));
                    device.Fail = true;
                    Assert.IsTrue(thrown.Wait(5000), "the monitor sent no error");
                    for (int i = 0; i < 100 && !log.ToString().Contains("the subscriber's own failure"); i++) Thread.Sleep(10);
                }
            }
            finally { Console.SetError(stderr); }
            StringAssert.Contains(log.ToString(), "ZapitDaq: a subscriber threw from OnError on the monitor thread");
        }

        // NI reports a generation error at Stop: the twin, its clocked task stopping with an error, as NI's does.
        sealed class StopFails : IZapitDevice
        {
            public readonly SimulatedZapitDevice Twin = new SimulatedZapitDevice();
            public void WriteOnDemand(double[] volts) => Twin.WriteOnDemand(volts);
            public void ArmFinite(double[,] samples, double sampleRate, string triggerTerminal) => Twin.ArmFinite(samples, sampleRate, triggerTerminal);
            public void CreateFinite(long samples, double sampleRate, string triggerTerminal) => Twin.CreateFinite(samples, sampleRate, triggerTerminal);
            public void Write(double[,] samples) => Twin.Write(samples);
            public void StartClocked() => Twin.StartClocked();
            public double LaserEnableAboveVolts { get => Twin.LaserEnableAboveVolts; set => Twin.LaserEnableAboveVolts = value; }
            public long SamplesGenerated => Twin.SamplesGenerated;
            public long OnboardSamples => Twin.OnboardSamples;
            public bool HasClockedTask => Twin.HasClockedTask;
            public bool IsDone => false;
            public void StopClocked()
            {
                var had = Twin.HasClockedTask;
                Twin.StopClocked();
                if (had) throw new InvalidOperationException("DAQmx: the generation failed.");
            }
            public double[] Staircase(double[,] samples, double sampleRate) => Twin.Staircase(samples, sampleRate);
            public void Dispose() => Twin.Dispose();
        }

        [TestMethod]
        public void UnsubscribingZeroesEveryLineEvenWhenStoppingFails()
        {
            var device = new StopFails();
            var node = new ZapitDaq { SampleRate = 100000, CeilingMw = 1e9, LaserMaxVolts = 5, LaserCeilingVolts = 5, DeviceFactory = () => device };
            var commands = new Subject<ZapitDaqCommand>();
            var events = new BlockingCollection<ZapitDaqEvent>();
            var subscription = node.Process(commands).Subscribe(events.Add, e => { });
            commands.OnNext(Load(Unpack()));
            commands.OnNext(ArmUntilStopped(1, 1, true, 40.0, 0.75));
            Assert.IsTrue(device.Twin.HasClockedTask);
            var writes = device.Twin.OnDemandWrites.Count;
            try { subscription.Dispose(); } catch (InvalidOperationException) { }
            Assert.AreEqual(writes + 1, device.Twin.OnDemandWrites.Count, "No zero was written after Stop failed.");
            AssertZeros(device.Twin.OnDemandWrites.Last());
        }

        // A teardown held up never disposes the experiment, and ControlServer's watchdog ends Bonsai: at its exit, a grid run's
        // Point (the laser on) and an experiment armed with a trial are zeroed, though a thread held up holds the device gate.
        [TestMethod]
        public void BonsaiExitingZeroesAnExperimentNeverDisposed()
        {
            using var pointing = new Harness();
            pointing.Send(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Point, GalvoXVolts = 1, GalvoYVolts = 2, LaserVolts = 0.5 });
            pointing.Next(ZapitDaqEventKind.Pointed);
            using var armed = new Harness();
            armed.Send(Load(Unpack()));
            armed.Next(ZapitDaqEventKind.BankLoaded);
            armed.Send(Arm(1, 1, true, 2.0, 0.05));
            armed.Next(ZapitDaqEventKind.Armed);
            Assert.IsTrue(armed.Device.HasClockedTask);
            var gate = typeof(ZapitDaq).GetNestedType("Experiment", System.Reflection.BindingFlags.NonPublic)
                .GetField("deviceGate", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            var experiments = (System.Collections.IEnumerable)typeof(ZapitDaq).GetField("Live", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).GetValue(null);
            var held = experiments.Cast<object>().Select(s => gate.GetValue(s)).ToList();
            var holding = new ManualResetEventSlim();
            var release = new ManualResetEventSlim();
            var holder = new Thread(() =>
            {
                foreach (var g in held) Monitor.Enter(g);
                holding.Set();
                release.Wait(10000);
                foreach (var g in held) Monitor.Exit(g);
            }) { IsBackground = true };
            holder.Start();
            Assert.IsTrue(holding.Wait(5000));
            var watch = System.Diagnostics.Stopwatch.StartNew();
            ZapitDaq.ZeroUndisposed();
            release.Set();
            // .NET Framework gives every process-exit handler 2 s together: the two held gates are waited on 1 s in all, not 1 s
            // each, and again 0.7 s in all for the zeros under them: 1.7 s nominal (per experiment it would be 3.4 s), loose
            // above for a loaded runner.
            Assert.IsTrue(watch.Elapsed.TotalSeconds < 2.5, $"the exit waited {watch.Elapsed.TotalSeconds:0.0} s on the held device gates");
            AssertZeros(pointing.Device.OnDemandWrites.Last());
            AssertZeros(armed.Device.OnDemandWrites.Last());
            Assert.IsFalse(armed.Device.HasClockedTask, "the armed trial's task was left");
        }

        // ControlServer's watchdog and EndAfterStop (CoenRigs.Control) end Bonsai with Environment.Exit, after which the
        // process-exit handlers share 2 s: they first run TeardownWatchdog.BeforeExit, with no such limit,
        // which zeroes every experiment not disposed.
        [TestMethod]
        public void TheWatchdogsZeroAnExperimentNeverDisposedBeforeTheyEndBonsai()
        {
            using var h = new Harness();
            h.Send(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Point, GalvoXVolts = 1, GalvoYVolts = 2, LaserVolts = 0.5 });
            h.Next(ZapitDaqEventKind.Pointed);
            var beforeExit = CoenRigs.Control.TeardownWatchdog.BeforeExit;
            Assert.IsNotNull(beforeExit, "ZapitDaq added nothing to TeardownWatchdog.BeforeExit");
            beforeExit();
            AssertZeros(h.Device.OnDemandWrites.Last());
        }

        // The one live experiment's device gate, the lock every device call is made under.
        static object DeviceGate()
        {
            var gateField = typeof(ZapitDaq).GetNestedType("Experiment", System.Reflection.BindingFlags.NonPublic)
                .GetField("deviceGate", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            var live = (System.Collections.IEnumerable)typeof(ZapitDaq).GetField("Live", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).GetValue(null);
            return live.Cast<object>().Select(s => gateField.GetValue(s)).Single();
        }

        // A Point already past Handle's disposed check, waiting for the device gate as Bonsai exits, wrote its volts after
        // ZeroAtExit's zeros (the audit of 28 Nov 2026): it looks again under the device gate (Open), and writes nothing.
        // ZeroAtExit takes the gate within its wait here, so no re-zeroing (ZeroIfExiting) follows to hide a late write: the
        // test's thread holds the gate and runs the exit's zeroing itself (the gate is reentrant), so the Point can enter
        // only after the zeros.
        [TestMethod]
        public void APointPastHandlesCheckWritesNothingAfterTheExitsZeros()
        {
            using var h = new Harness();
            h.Send(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Point, GalvoXVolts = 0.1, GalvoYVolts = 0.1, LaserVolts = 0 });
            h.Next(ZapitDaqEventKind.Pointed);
            var g = DeviceGate();
            Thread pointer;
            Monitor.Enter(g);
            try
            {
                pointer = new Thread(() => h.Send(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Point, GalvoXVolts = 1, GalvoYVolts = 2, LaserVolts = 0.5 })) { IsBackground = true };
                pointer.Start();
                // Past Handle's check, waiting for the device gate.
                for (var w = System.Diagnostics.Stopwatch.StartNew(); (pointer.ThreadState & ThreadState.WaitSleepJoin) == 0 && w.ElapsedMilliseconds < 5000;) Thread.Sleep(10);
                Assert.IsTrue((pointer.ThreadState & ThreadState.WaitSleepJoin) != 0, "the Point waits for the device gate");
                ZapitDaq.ZeroUndisposed();   // as at the process's exit, the gate entered within the wait
                AssertZeros(h.Device.OnDemandWrites.Last());
            }
            finally { Monitor.Exit(g); }
            Assert.IsTrue(pointer.Join(5000));
            AssertZeros(h.Device.OnDemandWrites.Last());
            Assert.IsNull(h.Error, h.Error?.Message);
            h.NothingNext();
        }

        // The same Point with the gate held past the exit's 1 s wait, as by a thread held up in a device call: ZeroAtExit zeroes
        // without the gate, and the lines are at 0 V once the Point is let go (Open refuses it; were it written, ZeroIfExiting
        // would zero the lines again as it left the gate).
        [TestMethod]
        public void APointInFlightPastTheExitsWaitLeavesTheLinesAtZero()
        {
            using var h = new Harness();
            h.Send(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Point, GalvoXVolts = 0.1, GalvoYVolts = 0.1, LaserVolts = 0 });
            h.Next(ZapitDaqEventKind.Pointed);
            var g = DeviceGate();
            var holding = new ManualResetEventSlim();
            var release = new ManualResetEventSlim();
            // A thread in a device call (a held-up teardown's, or a slow NI write), holding the device gate.
            var holder = new Thread(() => { Monitor.Enter(g); holding.Set(); release.Wait(10000); Monitor.Exit(g); }) { IsBackground = true };
            holder.Start();
            Assert.IsTrue(holding.Wait(5000));
            // The camera thread's next grid point, sent before the exit: past the disposed check, it waits for the device gate.
            var pointer = new Thread(() => h.Send(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Point, GalvoXVolts = 1, GalvoYVolts = 2, LaserVolts = 0.5 })) { IsBackground = true };
            pointer.Start();
            Thread.Sleep(300);
            ZapitDaq.ZeroUndisposed();   // as at the process's exit, the gate held past its wait
            AssertZeros(h.Device.OnDemandWrites.Last());
            release.Set();
            Assert.IsTrue(pointer.Join(5000));
            AssertZeros(h.Device.OnDemandWrites.Last());
            Assert.IsNull(h.Error, h.Error?.Message);
            h.NothingNext();
        }

        // The twin whose write with the laser on takes until Release, as an on-demand write on a slow USB card: it lands then.
        sealed class SlowLaserWrite : IZapitDevice
        {
            public readonly SimulatedZapitDevice Twin;
            public readonly ManualResetEventSlim Writing = new ManualResetEventSlim(), Release = new ManualResetEventSlim();
            public SlowLaserWrite(SimulatedZapitDevice twin) => Twin = twin;
            public void WriteOnDemand(double[] volts)
            {
                if (volts[2] > 0)
                {
                    Writing.Set();
                    Release.Wait(10000);
                }
                Twin.WriteOnDemand(volts);
            }
            public void ArmFinite(double[,] samples, double sampleRate, string triggerTerminal) => Twin.ArmFinite(samples, sampleRate, triggerTerminal);
            public void CreateFinite(long samples, double sampleRate, string triggerTerminal) => Twin.CreateFinite(samples, sampleRate, triggerTerminal);
            public void Write(double[,] samples) => Twin.Write(samples);
            public void StartClocked() => Twin.StartClocked();
            public double LaserEnableAboveVolts { get => Twin.LaserEnableAboveVolts; set => Twin.LaserEnableAboveVolts = value; }
            public long SamplesGenerated => Twin.SamplesGenerated;
            public long OnboardSamples => Twin.OnboardSamples;
            public bool HasClockedTask => Twin.HasClockedTask;
            public bool IsDone => Twin.IsDone;
            public void StopClocked() => Twin.StopClocked();
            public double[] Staircase(double[,] samples, double sampleRate) => Twin.Staircase(samples, sampleRate);
            public void Dispose() => Twin.Dispose();
        }

        // ZeroAtExit waits 1 s for the device gate, then zeroes without it: a Point whose device call was already inside the
        // gate and lands after that (a slow card) put its volts back on the lines after the zeros (re-audit RA-L2, 28 Nov
        // 2026). Its thread zeroes them again as it leaves the gate. The write here lands past both of the exit's waits (1 s,
        // then 0.7 s for the zeros under the gate), as an NI call that never returns would: the exit goes on after them.
        [TestMethod]
        public void APointWhoseWriteLandsAfterTheExitsZerosIsZeroedAgain()
        {
            SlowLaserWrite slow = null;
            using var h = new Harness(wrap: twin => slow = new SlowLaserWrite(twin));
            var pointer = new Thread(() => h.Send(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Point, GalvoXVolts = 1, GalvoYVolts = 2, LaserVolts = 0.5 })) { IsBackground = true };
            pointer.Start();
            Assert.IsTrue(slow.Writing.Wait(5000), "the Point never reached its write");
            var watch = System.Diagnostics.Stopwatch.StartNew();
            ZapitDaq.ZeroUndisposed();   // the gate held past both of the exit's waits by the Point's own write
            var seconds = watch.Elapsed.TotalSeconds;
            Assert.IsTrue(seconds >= 1.6 && seconds < 2.5, $"the exit waited {seconds:0.00} s");   // 1.7 s nominal; loose above for a loaded runner
            AssertZeros(h.Device.OnDemandWrites.Last());
            slow.Release.Set();
            Assert.IsTrue(pointer.Join(5000));
            CollectionAssert.Contains(h.Device.OnDemandWrites.Select(v => v[2]).ToList(), 0.5, "the slow write never landed (the test shows nothing)");
            AssertZeros(h.Device.OnDemandWrites.Last());
        }

        // The watchdog's End runs the zeroing before Environment.Exit (TeardownWatchdog.BeforeExit), then the process-exit handler
        // runs it again. With the gate held past both of the first pass's waits, the second pass waited 0.7 s more for it
        // (review of #17, 29 Nov 2026): 0.5 s + 1.0 s + 0.7 s + 0.7 s = 2.9 s against End's 3 s kill. The second wait is
        // made once per exit: the process-exit pass after it waits on no gate, so End takes 2.2 s at most.
        [TestMethod]
        public void TheProcessExitAfterTheWatchdogsBeforeExitWaitsOnNoGateAgain()
        {
            SlowLaserWrite slow = null;
            using var h = new Harness(wrap: twin => slow = new SlowLaserWrite(twin));
            var pointer = new Thread(() => h.Send(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Point, GalvoXVolts = 1, GalvoYVolts = 2, LaserVolts = 0.5 })) { IsBackground = true };
            pointer.Start();
            Assert.IsTrue(slow.Writing.Wait(5000), "the Point never reached its write");
            var beforeExit = CoenRigs.Control.TeardownWatchdog.BeforeExit;
            Assert.IsNotNull(beforeExit, "ZapitDaq added nothing to TeardownWatchdog.BeforeExit");
            var watch = System.Diagnostics.Stopwatch.StartNew();
            beforeExit();   // the watchdog's End, the gate held past both of its waits by the Point's own write
            var first = watch.Elapsed.TotalSeconds;
            AssertZeros(h.Device.OnDemandWrites.Last());
            watch.Restart();
            ZapitDaq.ZeroUndisposed();   // then the process-exit handler, the gate still held
            var second = watch.Elapsed.TotalSeconds;
            Assert.IsTrue(first >= 1.6, $"the BeforeExit pass waited {first:0.00} s, not both of its waits");
            // The gate waits are Monitor.TryEnter on the wall clock, which no test scheduler reaches: the bound is set below the
            // 0.7 s second wait it guards against, with the rest left for a loaded machine.
            Assert.IsTrue(second < 0.6, $"the process-exit pass waited {second:0.00} s on a gate the BeforeExit pass had waited on already");
            AssertZeros(h.Device.OnDemandWrites.Last());
            slow.Release.Set();
            Assert.IsTrue(pointer.Join(5000));
            AssertZeros(h.Device.OnDemandWrites.Last());
        }

        // The twin whose write with the laser on takes until Release and then lands, and which takes no call that starts once
        // the process has ended (Ended): an NI call in flight finishes in the driver, a thread's next call never runs.
        sealed class SlowLaserWriteThenExit : IZapitDevice
        {
            public readonly SimulatedZapitDevice Twin;
            public readonly ManualResetEventSlim Writing = new ManualResetEventSlim(), Release = new ManualResetEventSlim();
            public volatile bool Ended;
            public SlowLaserWriteThenExit(SimulatedZapitDevice twin) => Twin = twin;
            public void WriteOnDemand(double[] volts)
            {
                if (Ended) return;
                if (volts[2] > 0)
                {
                    Writing.Set();
                    Release.Wait(10000);
                }
                Twin.WriteOnDemand(volts);
            }
            public void ArmFinite(double[,] samples, double sampleRate, string triggerTerminal) => Twin.ArmFinite(samples, sampleRate, triggerTerminal);
            public void CreateFinite(long samples, double sampleRate, string triggerTerminal) => Twin.CreateFinite(samples, sampleRate, triggerTerminal);
            public void Write(double[,] samples) => Twin.Write(samples);
            public void StartClocked() => Twin.StartClocked();
            public double LaserEnableAboveVolts { get => Twin.LaserEnableAboveVolts; set => Twin.LaserEnableAboveVolts = value; }
            public long SamplesGenerated => Twin.SamplesGenerated;
            public long OnboardSamples => Twin.OnboardSamples;
            public bool HasClockedTask => Twin.HasClockedTask;
            public bool IsDone => Twin.IsDone;
            public void StopClocked() { if (!Ended) Twin.StopClocked(); }
            public double[] Staircase(double[,] samples, double sampleRate) => Twin.Staircase(samples, sampleRate);
            public void Dispose() { if (!Ended) Twin.Dispose(); }
        }

        // The same slow Point's write lands 1.3 s into the exit, past the 1 s gate wait (independent audit of #17, 29 Nov
        // 2026): had the exit returned at its ungated zeros, Environment.Exit could end the process before the Point's thread
        // zeroed the lines again, the laser left on. The exit waits for the gate again (0.7 s more at most) and zeroes under
        // it, so the lines are at 0 V when it returns, whatever runs after.
        [TestMethod]
        public void AnExitWaitsForTheGateAgainAfterZeroingWithoutIt()
        {
            SlowLaserWriteThenExit slow = null;
            using var h = new Harness(wrap: twin => slow = new SlowLaserWriteThenExit(twin));
            var pointer = new Thread(() => h.Send(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Point, GalvoXVolts = 1, GalvoYVolts = 2, LaserVolts = 0.5 })) { IsBackground = true };
            pointer.Start();
            Assert.IsTrue(slow.Writing.Wait(5000), "the Point never reached its write");
            var releaser = new Thread(() => { Thread.Sleep(1300); slow.Release.Set(); }) { IsBackground = true };
            var watch = System.Diagnostics.Stopwatch.StartNew();
            releaser.Start();
            ZapitDaq.ZeroUndisposed();
            slow.Ended = true;   // Environment.Exit: nothing the Point's thread calls after this reaches the lines
            Assert.IsTrue(watch.Elapsed.TotalSeconds < 2.0, $"the exit waited {watch.Elapsed.TotalSeconds:0.0} s");
            Assert.IsTrue(releaser.Join(5000));
            Assert.IsTrue(pointer.Join(5000));
            CollectionAssert.Contains(h.Device.OnDemandWrites.Select(v => v[2]).ToList(), 0.5, "the slow write never landed (the test shows nothing)");
            AssertZeros(h.Device.OnDemandWrites.Last());
        }

        [TestMethod]
        public void ABankIsRefusedUnlessEveryHashMatches()
        {
            var path = Unpack();
            var bank = ZapitBank.Load(path);
            var conditions = Path.Combine(Path.GetDirectoryName(path), "contract_conditions.yml");
            bank.Verify(conditions, bank.Hashes["scanner_fit"], bank.Hashes["laser_curve"], bank.Hashes["sample"]);

            var other = Path.GetTempFileName();
            File.WriteAllText(other, File.ReadAllText(conditions) + "\n");
            StringAssert.Contains(Assert.ThrowsException<InvalidOperationException>(() => bank.Verify(other, null, null, null)).Message, "conditions hash differs");
            StringAssert.Contains(Assert.ThrowsException<InvalidOperationException>(() => bank.Verify(null, new string('0', 64), null, null)).Message, "scanner_fit hash");
            StringAssert.Contains(Assert.ThrowsException<InvalidOperationException>(() => bank.Verify(null, null, null, "x")).Message, "sample hash");

            var bin = Path.ChangeExtension(path, ".bin");
            var bytes = File.ReadAllBytes(bin);
            bytes[100] ^= 1;
            File.WriteAllBytes(bin, bytes);
            using var h = new Harness();
            StringAssert.Contains(h.Refusal(Load(path)), "Settings_ZapitBank_T.bin does not match the hash in Settings_ZapitBank_T.json");
        }

        // 28 Nov 2026: a bank at 0.15 mW (below the laser curve's threshold on one rig's laserMinMaxControlVolts [-0.04, 5])
        // holds laser samples at -0.04 V; LoadBank stopped the workflow and the person saw only that the waveforms were not
        // loaded. Any bank ZapitDaq will not take is Refused with why, the experiment running on, a good bank loading after it.
        [TestMethod]
        public void ABankZapitDaqWillNotTakeIsRefusedWithWhyAndTheExperimentRunsOn()
        {
            var path = Unpack();
            var index = JObject.Parse(File.ReadAllText(path));
            var cycle = index["conditions"][0]["variants"][0]["laser_cycle"];
            int scanRows = (int)index["scan_rows"], offset = (int)cycle["offset"];
            var bin = Path.ChangeExtension(path, ".bin");
            var raw = File.ReadAllBytes(bin);
            BitConverter.GetBytes(-0.04f).CopyTo(raw, (scanRows * 3 + offset) * 4);
            File.WriteAllBytes(bin, raw);
            using (var sha = System.Security.Cryptography.SHA256.Create())
                index["hashes"]["bin"] = string.Concat(sha.ComputeHash(raw).Select(b => b.ToString("x2")));
            File.WriteAllText(path, index.ToString());

            var empty = Unpack();
            var emptyIndex = JObject.Parse(File.ReadAllText(empty));
            emptyIndex["conditions"] = new JArray();
            File.WriteAllText(empty, emptyIndex.ToString());

            using var h = new Harness();
            // The refusal is a Refused row's detail: its numbers with a point whatever the PC's culture (de-DE wrote -0,0399).
            var culture = Thread.CurrentThread.CurrentCulture;
            Thread.CurrentThread.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("de-DE");
            try { StringAssert.Contains(h.Refusal(Load(path)), "The Zapit bank's samples drive the laser from -0.0399"); }
            finally { Thread.CurrentThread.CurrentCulture = culture; }
            StringAssert.Contains(h.Refusal(Load(empty)), "Settings_ZapitBank_T.json holds no conditions.");
            StringAssert.Contains(h.Refusal(Load(Path.Combine(Path.GetDirectoryName(path), "not-there.json"))), "The Zapit bank does not read: ");
            StringAssert.Contains(h.Refusal(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.LoadBank }), "LoadBank needs the bank's Path.");
            h.Send(Load(Unpack()));
            h.Next(ZapitDaqEventKind.BankLoaded);
            Assert.IsNull(h.Error, h.Error?.Message);
        }

        [TestMethod]
        public void TrialsNeedABankBuiltForTheRigsSampleRate()
        {
            using (var h = new Harness())
                StringAssert.Contains(h.ErrorMessage(Arm(1, 1, true, 2.0, 0.05)), "no Zapit bank is loaded");
            using (var h = new Harness(sampleRate: 50000))
                StringAssert.Contains(h.Refusal(Load(Unpack())), "built for 100000 samples/s; the rig runs 50000");
            using (var h = new Harness())
            {
                h.Send(Load(Unpack()));
                h.Next(ZapitDaqEventKind.BankLoaded);
                StringAssert.Contains(h.ErrorMessage(Arm(1, 1, true, 5.0, 0.05)), "no condition 1 with the laser on at 5 mW");
            }
        }

        [TestMethod]
        public void ATrialNeedsAFiniteLengthWithinTheLongestTrial()
        {
            var bank = ZapitBank.Load(Unpack());
            var variant = bank.Variant(1, true, 2.0);
            Assert.AreEqual(30, bank.Cycles(1, variant, 0.75));   // 30 x 2500 rows, then the ramp tail
            foreach (var seconds in new[] { 0, -1, double.NaN, double.PositiveInfinity })
                StringAssert.Contains(Assert.ThrowsException<InvalidOperationException>(() => bank.Cycles(1, variant, seconds)).Message, "needs a finite length above 0 s");
            // The longest trial is a memory bound: one whose rows pass it (or int) is refused, never wrapped round to a short trial.
            Assert.IsTrue(bank.TrialRows(1, variant, bank.Cycles(1, variant, 59)) <= ZapitBank.LongestTrialSeconds * bank.SampleRate);
            foreach (var seconds in new[] { 60.0, 30000, 42949.6, 1e12 })
                StringAssert.Contains(Assert.ThrowsException<InvalidOperationException>(() => bank.Cycles(1, variant, seconds)).Message, "longer than ZapitBank.LongestTrialSeconds (60 s)");
        }

        [TestMethod]
        public void ATrialWithNoLengthOrPastTheLongestIsRefusedAtArm()
        {
            using var h = new Harness();
            h.Send(Load(Unpack()));
            h.Next(ZapitDaqEventKind.BankLoaded);
            StringAssert.Contains(h.ErrorMessage(Arm(1, 1, true, 2.0, 0)), "needs a finite length above 0 s");
            using var h2 = new Harness();
            h2.Send(Load(Unpack()));
            h2.Next(ZapitDaqEventKind.BankLoaded);
            StringAssert.Contains(h2.ErrorMessage(Arm(1, 1, true, 2.0, 42949.6)), "longer than ZapitBank.LongestTrialSeconds (60 s)");
        }

        [TestMethod]
        public void AZeroCeilingRefusesAnyLaserSampleAboveZeroVolts()
        {
            using var h = new Harness(ceilingMw: 0);
            StringAssert.Contains(h.ErrorMessage(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Point, LaserVolts = 0.3 }), "ceilingMw is 0");
        }

        [TestMethod]
        public void AZeroCeilingRefusesAStaircaseAboveZeroAndAllowsZeros()
        {
            using var h = new Harness(ceilingMw: 0);
            h.Send(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Point, GalvoXVolts = 1, LaserVolts = 0 });
            h.Next(ZapitDaqEventKind.Pointed);
            StringAssert.Contains(h.ErrorMessage(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Staircase, LaserLevelsVolts = new[] { 0.0, 1 }, SamplesPerLevel = 10 }), "ceilingMw is 0");
        }

        [TestMethod]
        public void AZeroCeilingRefusesABankThatDrivesTheLaser()
        {
            using var h = new Harness(ceilingMw: 0);
            var path = Unpack();
            var index = JObject.Parse(File.ReadAllText(path));
            index["ceiling_mw"] = 0.0;   // a bank claiming the disabled ceiling but driving the laser
            File.WriteAllText(path, index.ToString());
            StringAssert.Contains(h.Refusal(Load(path)), "but rig.yml's zapit.ceilingMw is 0 (laser disabled)");
        }

        // rig.yml's ceiling lowered after the bank was built: the bank's powers are not capped at it, so it is refused.
        [TestMethod]
        public void ABankBuiltUnderAHigherCeilingIsRefused()
        {
            using var h = new Harness(ceilingMw: 5);
            StringAssert.Contains(h.Refusal(Load(Unpack())), "rebuild the bank");
            using var zero = new Harness(ceilingMw: 0);
            StringAssert.Contains(zero.Refusal(Load(Unpack())), "rebuild the bank");
            using var same = new Harness(ceilingMw: 1e9);
            same.Send(Load(Unpack()));
            same.Next(ZapitDaqEventKind.BankLoaded);
        }

        // rig.yml's laserMinMaxControlVolts[1] is the hard limit: any laser sample above it or below 0 V is refused.
        [TestMethod]
        public void LaserVoltsOutsideZeroToTheRigsMaximumAreRefused()
        {
            using (var h = new Harness(laserMaxVolts: 1))
                StringAssert.Contains(h.ErrorMessage(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Point, LaserVolts = 1.5 }), "outside 0 to 1 V");
            using (var h = new Harness(laserMaxVolts: 1))
                StringAssert.Contains(h.ErrorMessage(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Point, LaserVolts = -0.04 }), "outside 0 to 1 V");
            using (var h = new Harness(laserMaxVolts: 1))
                StringAssert.Contains(h.ErrorMessage(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Staircase, LaserLevelsVolts = new[] { 0.0, 2 }, SamplesPerLevel = 10 }), "outside 0 to 1 V");
            using (var h = new Harness(laserMaxVolts: 0.01))
                StringAssert.Contains(h.Refusal(Load(Unpack())), "The Zapit bank's samples drive the laser from");
            using (var h = new Harness(laserMaxVolts: 1))
            {
                h.Send(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Point, LaserVolts = 1 });
                h.Next(ZapitDaqEventKind.Pointed);
            }
        }

        // A Point's LedVolts, 0 (the default) to 5 V, is the masking LED line's volts (a meter held on it outside a trial);
        // any other value is refused with nothing written, and Zero puts the LED back at 0 V.
        [TestMethod]
        public void APointHoldsTheMaskingLedAtItsVoltsAndAZeroEndsIt()
        {
            using (var h = new Harness())
            {
                h.Send(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Point, LedVolts = 2.5 });
                h.Next(ZapitDaqEventKind.Pointed);
                CollectionAssert.AreEqual(new[] { 0, 0, 0, 2.5 }, h.Device.OnDemandWrites.Last(), "the LED at the volts asked");
                h.Send(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Point, LedVolts = ZapitDaq.LedMaxVolts });
                h.Next(ZapitDaqEventKind.Pointed);
                Assert.AreEqual(5, h.Device.OnDemandWrites.Last()[3], "a trial's level is allowed");
                h.Send(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Zero });
                h.Next(ZapitDaqEventKind.Zeroed);
                AssertZeros(h.Device.OnDemandWrites.Last());
                h.Send(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Point, LaserVolts = 0 });
                h.Next(ZapitDaqEventKind.Pointed);
                Assert.AreEqual(0, h.Device.OnDemandWrites.Last()[3], "a Point that says nothing of the LED leaves it at 0 V");
            }
            foreach (var bad in new[] { -0.01, 5.01, 12, double.NaN, double.PositiveInfinity, double.NegativeInfinity })
                using (var h = new Harness())
                {
                    StringAssert.Contains(h.ErrorMessage(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Point, LedVolts = bad }), "outside 0 to 5 V", $"LedVolts {bad}");
                    Assert.IsFalse(h.Device.OnDemandWrites.Any(w => w[3] != 0) || h.Device.Outputs[3] != 0, $"LedVolts {bad} wrote nothing on the LED");
                }
        }

        // The contract bank as coen_rigs.zapit builds it on a line whose 0 mW is at offVolts: every laser sample put on the
        // off level (a laser-off sample, at 0 V in the fixture, there), laser_off_volts set, the hash made again.
        static string OffBank(double offVolts)
        {
            var path = Unpack();
            var index = JObject.Parse(File.ReadAllText(path));
            int scanRows = (int)index["scan_rows"], laserRows = (int)index["laser_rows"];
            var bin = Path.ChangeExtension(path, ".bin");
            var raw = File.ReadAllBytes(bin);
            for (int i = 0; i < laserRows; i++)
            {
                var at = (scanRows * 3 + i) * 4;
                BitConverter.GetBytes((float)(BitConverter.ToSingle(raw, at) + offVolts)).CopyTo(raw, at);
            }
            File.WriteAllBytes(bin, raw);
            index["laser_off_volts"] = offVolts;
            using (var sha = System.Security.Cryptography.SHA256.Create())
                index["hashes"]["bin"] = string.Concat(sha.ComputeHash(raw).Select(b => b.ToString("x2")));
            File.WriteAllText(path, index.ToString());
            return path;
        }

        // One rig's line, 0 to 50.1 mW over -0.04 to 5 V: the laser is off at -0.04 V, its 0 mW (0 V is about +0.4 mW on it).
        // Every zero puts it there, from the start, a Point to the off level is taken and one below it refused, and a bank
        // built on that line loads, its laser-off trial holds the laser there throughout and a streamed laser-on trial
        // ends there. A rig whose line starts at 0 V keeps 0 V (LaserOffVolts' default: every other test here).
        [TestMethod]
        public void OnB2sLineEveryZeroPutsTheLaserAtItsZeroMwVolts()
        {
            const double off = -0.04;
            double offInBank = (float)off;
            using (var h = new Harness(laserOffVolts: off))
            {
                CollectionAssert.AreEqual(new[] { 0, 0, off, 0 }, h.Device.OnDemandWrites.Last(), "on subscribe");
                h.Send(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Point, GalvoXVolts = 1, LaserVolts = off });
                h.Next(ZapitDaqEventKind.Pointed);
                h.Send(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Zero });
                h.Next(ZapitDaqEventKind.Zeroed);
                CollectionAssert.AreEqual(new[] { 0, 0, off, 0 }, h.Device.OnDemandWrites.Last(), "Zero");

                h.Send(Load(OffBank(off)));
                var bank = h.Next(ZapitDaqEventKind.BankLoaded).Bank;
                Assert.AreEqual(offInBank, bank.LaserOffVolts);
                h.Send(Arm(1, 2, false, 0, 0.05));
                h.Next(ZapitDaqEventKind.Armed);
                var buffer = h.Device.LastBuffer;
                Assert.IsTrue(Enumerable.Range(0, buffer.GetLength(1)).All(i => buffer[2, i] == offInBank), "a laser-off trial");
                CollectionAssert.AreEqual(new[] { 0, 0, offInBank, 0 }, h.Device.OnDemandWrites.Last(), "at Arm, the bank's off level");
                h.Send(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Zero });
                h.Next(ZapitDaqEventKind.Zeroed);

                h.Send(ArmUntilStopped(2, 1, true, 2.0, 0.1));
                Assert.IsTrue(h.Next(ZapitDaqEventKind.Armed).Streamed);
                h.Device.Trigger();
                h.Now = 0.001;
                h.Next(ZapitDaqEventKind.Started);
                h.Now = 1;
                h.Next(ZapitDaqEventKind.Ended);
                CollectionAssert.AreEqual(new[] { 0, 0, offInBank, 0 }, h.Device.OnDemandWrites.Last(), "after a trial");
                Assert.AreEqual(offInBank, h.Device.Outputs[2], "the lines held");
                Assert.IsNull(h.Error, h.Error?.Message);
            }
            using (var h = new Harness(laserOffVolts: off))
                StringAssert.Contains(h.ErrorMessage(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Point, LaserVolts = -0.05 }), "outside -0.04 to 5 V");
            // A bank whose off level is below this ZapitDaq's (built on another line) is refused.
            using (var h = new Harness())
                StringAssert.Contains(h.Refusal(Load(OffBank(off))), "outside 0 to 5 V");
            using (var h = new Harness(laserOffVolts: -0.02))
                StringAssert.Contains(h.Refusal(Load(OffBank(off))), "outside -0.02 to 5 V");
        }

        // A ZapitDaq whose mappings were lost (the defaults) drives no laser: CeilingMw 0 and LaserMaxVolts 0.
        [TestMethod]
        public void TheDefaultsDisableTheLaser()
        {
            var device = new SimulatedZapitDevice { AutoTrigger = false };
            Exception error = null;
            var commands = new Subject<ZapitDaqCommand>();
            using (new ZapitDaq { SampleRate = 100000, DeviceFactory = () => device }.Process(commands).Subscribe(_ => { }, e => error = e))
                commands.OnNext(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Point, LaserVolts = 0.3 });
            StringAssert.Contains(error?.Message, "ceilingMw is 0");
        }
        // Lab constants, not rig.yml settings (26 Nov 2026): NI's 100 us trigger filter (one rig's PFI0 EMI spikes are about 10 ns; the
        // trigger is a level held about 1 s) and the 0.1 s early-stop lead that a task's TrialRules reads too. The twin
        // has no filter, so only NI's device applies it: this pins the value it applies.
        [TestMethod]
        public void TheTriggerFilterAndEarlyStopLeadAreLabConstants()
        {
            Assert.AreEqual(1e-4, ZapitDaq.TriggerFilterSeconds);
            Assert.AreEqual(0.1, ZapitDaq.EarlyStopLeadSeconds);
        }

        [TestMethod]
        public void CalibrationWritesPointsAndReadsTheStaircaseOnTheAoClock()
        {
            using var h = new Harness();
            h.Send(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Point, GalvoXVolts = 1.5, GalvoYVolts = -2, LaserVolts = 0.3 });
            h.Next(ZapitDaqEventKind.Pointed);
            CollectionAssert.AreEqual(new[] { 1.5, -2, 0.3, 0 }, h.Device.OnDemandWrites.Last());

            h.Send(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Staircase, LaserLevelsVolts = new[] { 0.0, 1, 2 }, SamplesPerLevel = 10 });
            var read = h.Next(ZapitDaqEventKind.StaircaseRead);
            Assert.AreEqual(31, read.AnalogIn.Length);
            Assert.AreEqual(0.5, read.AnalogIn[10]);
            Assert.AreEqual(1.0, read.AnalogIn[29]);
            Assert.AreEqual(0.0, read.AnalogIn[30]);   // the staircase ends with the laser at 0 V
            AssertZeros(h.Device.OnDemandWrites.Last());

            h.Send(Load(Unpack()));
            h.Next(ZapitDaqEventKind.BankLoaded);
            h.Send(Arm(1, 1, true, 2.0, 0.05));
            h.Next(ZapitDaqEventKind.Armed);
            h.Send(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Point, LaserVolts = 0.3 });
            StringAssert.Contains(h.Next(ZapitDaqEventKind.Refused).Detail, "no Point once trials are armed");
            h.Send(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Zero });
            h.Next(ZapitDaqEventKind.Zeroed);
            // Between trials: the staircase is held only to LaserMaxVolts, not the ceiling's volts, so it is refused after Go.
            h.Send(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Staircase, LaserLevelsVolts = new[] { 0.0, 1 }, SamplesPerLevel = 10 });
            StringAssert.Contains(h.Next(ZapitDaqEventKind.Refused).Detail, "no Staircase once trials are armed");
            Assert.IsNull(h.Error);
        }

        // Audit 24 Nov 2026 L1: rig.yml's ceilingMw as volts (LaserCeilingVolts) is the DAQ's limit, below laserMaxVolts.
        [TestMethod]
        public void LaserVoltsAboveTheCeilingsVoltsAreRefused()
        {
            using (var h = new Harness(ceilingMw: 1, laserCeilingVolts: 0.5))
                StringAssert.Contains(h.ErrorMessage(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Point, GalvoXVolts = 1, LaserVolts = 5 }), "above the ceiling's 0.5 V");
            using (var h = new Harness(laserCeilingVolts: 0.5))
                StringAssert.Contains(h.Refusal(Load(Unpack())), "above the ceiling's 0.5 V");
            using (var h = new Harness(laserCeilingVolts: 0.5))
            {
                h.Send(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Point, LaserVolts = 0.5 });
                h.Next(ZapitDaqEventKind.Pointed);
            }
        }

        // Audit 24 Nov 2026 L1: a bank's ceiling_mw is its own claim; a json edited to claim a lower one (the bin untouched)
        // still drives its peaks, which the rig's ceiling refuses as volts (ceilingMw through the laser curve).
        [TestMethod]
        public void ABankClaimingALowerCeilingThanItDeliversIsRefused()
        {
            var path = Unpack();
            var index = JObject.Parse(File.ReadAllText(path));
            index["ceiling_mw"] = 0.5;
            File.WriteAllText(path, index.ToString());
            using var h = new Harness(ceilingMw: 0.5, laserCeilingVolts: 0.01);
            StringAssert.Contains(h.Refusal(Load(path)), "above the ceiling's 0.01 V");
        }

        // Audit F F2: ceilingMw is a peak power and a variant's powers are time-averaged per point, so the old check of the
        // capped average against the ceiling never fired. LoadBank compares like with like: the bank's ceiling with the rig's
        // (peak), and each variant's delivered average with its asked average.
        [TestMethod]
        public void LoadBankComparesPeakWithPeakAndAverageWithAverage()
        {
            using (var h = new Harness(ceilingMw: 2.0))   // the fixture's 27 mW average under a 1e9 mW peak ceiling
                StringAssert.Contains(h.Refusal(Load(Unpack())), "built under a 1000000000 mW ceiling, above rig.yml's zapit.ceilingMw (2 mW)");
            var path = Unpack();
            var index = JObject.Parse(File.ReadAllText(path));
            index["conditions"][0]["variants"][0]["capped_power_mw"] = 3.0;   // asked 2 mW
            File.WriteAllText(path, index.ToString());
            using (var h = new Harness())
                StringAssert.Contains(h.Refusal(Load(path)), "delivers 3 mW on average where 2 mW was asked");
        }

        // Audit C R1: the staircase measures the laser curve LaserCeilingVolts comes from, so LaserCeilingVolts (even its
        // default 0, as the laser-curve calibration workflow's node has) does not hold it; ceilingMw 0 and LaserMaxVolts still do.
        [TestMethod]
        public void TheStaircaseCoversTheLaserRangeAboveTheCeilingsVolts()
        {
            var full = new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Staircase, LaserLevelsVolts = new[] { 0.0, 1, 2.5, 5 }, SamplesPerLevel = 10 };
            foreach (var ceiling in new[] { Harness.DefaultCeiling, 0.0, 2.0 })
                using (var h = new Harness(laserCeilingVolts: ceiling))
                {
                    h.Send(full);
                    Assert.AreEqual(41, h.Next(ZapitDaqEventKind.StaircaseRead).AnalogIn.Length);
                    Assert.IsNull(h.Error, $"LaserCeilingVolts {ceiling}: {h.Error?.Message}");
                }
            using (var h = new Harness(ceilingMw: 0, laserCeilingVolts: Harness.DefaultCeiling))
                StringAssert.Contains(h.ErrorMessage(full), "ceilingMw is 0");
            using (var h = new Harness(laserMaxVolts: 4, laserCeilingVolts: Harness.DefaultCeiling))
                StringAssert.Contains(h.ErrorMessage(full), "outside 0 to 4 V");
        }

        // Audit C R1: at the default LaserCeilingVolts (0, a launch without it) an aim and a trial's bank stay refused.
        [TestMethod]
        public void TheDefaultCeilingVoltsRefuseAimsAndBanks()
        {
            using (var h = new Harness(laserCeilingVolts: Harness.DefaultCeiling))
                StringAssert.Contains(h.ErrorMessage(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Point, LaserVolts = 0.3 }), "above the ceiling's 0 V");
            using (var h = new Harness(laserCeilingVolts: Harness.DefaultCeiling))
            {
                h.Send(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Point, GalvoXVolts = 1, LaserVolts = 0 });
                h.Next(ZapitDaqEventKind.Pointed);
                // Audit C R6: the bank is Refused (an event), the experiment runs on, and a trial then has no bank.
                StringAssert.Contains(h.Refusal(Load(Unpack())), "above the ceiling's 0 V");
                StringAssert.Contains(h.ErrorMessage(Arm(1, 1, true, 2.0, 0.05)), "no Zapit bank is loaded");
            }
        }

        // Audit 24 Nov 2026 L3: a subscriber that disposes the node inside an event (Take(1) on BankLoaded) must not
        // deadlock against the monitor thread, and the lines are zeroed.
        [TestMethod]
        public void DisposingInsideAnEventNeitherHangsNorLeavesTheLinesOn()
        {
            var path = Unpack();
            for (int i = 0; i < 5; i++)
            {
                var device = new SimulatedZapitDevice();
                var commands = new Subject<ZapitDaqCommand>();
                var node = new ZapitDaq { SampleRate = 100000, CeilingMw = 1e9, LaserMaxVolts = 5, LaserCeilingVolts = 5, DeviceFactory = () => device };
                System.Reactive.Linq.Observable.Take(node.Process(commands), 1).Subscribe(_ => { }, _ => { });
                var send = System.Threading.Tasks.Task.Run(() => commands.OnNext(Load(path)));
                Assert.IsTrue(send.Wait(3000), $"Run {i}: LoadBank never returned.");
                AssertZeros(device.OnDemandWrites.Last());
            }
        }

        // Audit C R2, 26 Nov 2026, and streaming: a streamed trial keeps the lead (the constant ZapitDaq.EarlyStopLeadSeconds,
        // 10000 samples at 100 kS/s) less its longest write (1247 samples, to a laser sample at 0 V: contract condition 3) and
        // the bank's longest scan cycle (2500) written ahead, 6253,
        // which must cover the onboard FIFO plus a 20 ms (2000-sample) margin. A DAQ whose FIFO is too big (an X-series card's
        // 8191 samples, or 7500, or 5001, one over) is refused at the bank's first streamed trial, until-outcome or until
        // stopped, before its task starts, the lines zeroed; the message names the FIFO, the cycle and the constant, not rig.yml.
        [DataTestMethod]
        [DataRow(8191L, false, "plus a 2000-sample margin (10191 samples)", "at least 0.13938 s")]
        [DataRow(7500L, true, "plus a 2000-sample margin (9500 samples)", "at least 0.13247 s")]
        [DataRow(4254L, false, "plus a 2000-sample margin (6254 samples)", "at least 0.10001 s")]
        public void AnOnboardBufferTooBigForTheLeadIsRefusedAtTheFirstStreamedArm(long onboard, bool untilStopped, string minimum, string raise)
        {
            using (var h = new Harness(onboardSamples: onboard))
            {
                h.Send(Load(Unpack()));
                h.Next(ZapitDaqEventKind.BankLoaded);
                var message = h.ErrorMessage(untilStopped ? ArmUntilStopped(1, 1, true, 8.0, 2.0) : ArmUntilStopped(1, 1, true, 8.0, 0.75));
                StringAssert.Contains(message, "A streamed Zapit trial keeps 6253 samples written ahead of the DAQ: the early-stop lead (10000 samples, lib-coen-rigs' ZapitDaq.EarlyStopLeadSeconds, 0.1 s at 100000 samples/s)");
                StringAssert.Contains(message, "less its longest write (1247 samples, to a laser sample at 0 V) and the bank's longest scan cycle (2500 samples)");
                StringAssert.Contains(message, $"under the DAQ's onboard buffer ({onboard} samples per channel) {minimum}");
                StringAssert.Contains(message, $"ZapitDaq.EarlyStopLeadSeconds must be raised to {raise}");
                Assert.IsFalse(message.Contains("rig.yml"), message);
                Assert.IsFalse(h.Device.HasClockedTask);
                Assert.AreEqual(0, h.Device.SamplesGenerated);
                AssertZeros(h.Device.OnDemandWrites.Last());
                AssertZeros(h.Device.Outputs);
            }
        }

        // A trial written whole never streams, so it needs no lead: 8191 on board arms it.
        [TestMethod]
        public void ATimedTrialNeedsNoLead()
        {
            using var h = new Harness(onboardSamples: 8191);
            h.Send(Load(Unpack()));
            h.Next(ZapitDaqEventKind.BankLoaded);
            h.Send(Arm(1, 1, true, 8.0, 0.05));
            Assert.IsFalse(h.Next(ZapitDaqEventKind.Armed).Streamed);
            Assert.IsNull(h.Error, h.Error?.Message);
        }

        // Rig, 25 Nov 2026: the lab's USB-6453 holds 4095 samples per channel on board; with 40 Hz banks (2500-sample cycles at
        // 100 kS/s) a streamed trial keeps 6253 ahead, over 4095 + 2000 (and 4253 on board just passes); timed trials arm
        // whole, and the check runs at the bank's first streamed trial.
        [DataTestMethod]
        [DataRow(4095L)]
        [DataRow(4253L)]
        public void TheLabsUsb6453PassesTheLead(long onboard)
        {
            using (var h = new Harness(onboardSamples: onboard))
            {
                h.Send(Load(Unpack()));
                h.Next(ZapitDaqEventKind.BankLoaded);
                h.Send(Arm(1, 1, true, 8.0, 0.05));
                Assert.IsFalse(h.Next(ZapitDaqEventKind.Armed).Streamed);
                h.Send(ArmUntilStopped(2, 1, true, 8.0, 0.75));
                h.Next(ZapitDaqEventKind.Stopped);
                Assert.IsTrue(h.Next(ZapitDaqEventKind.Armed).Streamed);
                h.Send(ArmUntilStopped(3, 2, false, 0, 1.0));
                h.Next(ZapitDaqEventKind.Stopped);
                Assert.IsTrue(h.Next(ZapitDaqEventKind.Armed).Streamed);
                Assert.IsNull(h.Error, h.Error?.Message);
            }
        }

        // A streamed trial not yet triggered holds its first window only; the trigger then streams it in 500-sample writes.
        [TestMethod]
        public void AStreamedTrialWaitsOnItsTriggerWithItsFirstWindowWritten()
        {
            using var h = new Harness(onboardSamples: 4095);
            h.Send(Load(Unpack()));
            h.Next(ZapitDaqEventKind.BankLoaded);
            h.Send(ArmUntilStopped(1, 3, false, 0, 0.75));
            h.Next(ZapitDaqEventKind.Armed);
            Thread.Sleep(50);
            Assert.AreEqual(6253, h.Device.SamplesWritten, "laser off: every sample at 0 V");
            h.Now = 0.3;
            Assert.AreEqual(6253, h.Device.SamplesWritten, "laser off: every sample at 0 V");
            h.NothingNext();
            h.Device.Trigger();
            h.Now = 0.31;
            h.Next(ZapitDaqEventKind.Started);
            h.Now = 1.4;
            var ended = h.Next(ZapitDaqEventKind.Ended);
            Assert.AreEqual(ended.Samples, ended.SamplesGenerated);
            Assert.IsTrue(h.Device.LargestStartedWrite <= 1247);
            Assert.IsNull(h.Error, h.Error?.Message);
        }

        [TestMethod]
        public void TheTwinStreamsAsNiDoes()
        {
            double now = 0;
            var device = new SimulatedZapitDevice { AutoTrigger = false, Clock = () => now, WriteAheadLimitSamples = 300 };
            device.CreateFinite(1000, 1000, Trigger);
            StringAssert.Contains(Assert.ThrowsException<InvalidOperationException>(() => device.StartClocked()).Message, "no samples written");
            var ones = new double[4, 400];
            for (int i = 0; i < 400; i++) ones[2, i] = 1;
            device.Write(ones);   // before the start: no limit
            device.StartClocked();
            Assert.AreEqual(0, device.SamplesGenerated);
            device.Trigger();
            now = 0.2;
            Assert.AreEqual(200, device.SamplesGenerated);
            StringAssert.Contains(Assert.ThrowsException<InvalidOperationException>(() => device.Write(new double[4, 101])).Message, "NI's write would block");
            device.Write(new double[4, 100]);
            CollectionAssert.AreEqual(new double[] { 0, 0, 1, 0 }, device.Outputs);
            now = 0.6;   // generation passes the 500 written: it stops there, holding the last sample
            Assert.AreEqual(500, device.SamplesGenerated);
            Assert.AreEqual(1, device.Underflows);
            StringAssert.Contains(Assert.ThrowsException<InvalidOperationException>(() => device.IsDone).Message, "prevent the regeneration of old samples");
            Assert.ThrowsException<InvalidOperationException>(() => device.Write(new double[4, 10]));
            device.StopClocked();   // reported already
            CollectionAssert.AreEqual(new double[4], device.Outputs, "the last sample written was 0 V");

            device.CreateFinite(10, 1000, Trigger);
            device.Write(new double[4, 5]);
            device.StartClocked();
            device.Trigger();
            now = 0.65;   // runs out unseen: NI's Stop reports it, and an on-demand write zeroes the lines all the same
            Assert.ThrowsException<InvalidOperationException>(() => device.WriteOnDemand(new double[4]));
            Assert.IsFalse(device.HasClockedTask);
            AssertZeros(device.OnDemandWrites.Last());
            StringAssert.Contains(Assert.ThrowsException<InvalidOperationException>(() => device.Write(new double[4, 1])).Message, "No streamed Zapit task");
        }

        [TestMethod]
        public void TheTwinRefusesWhatNiRefuses()
        {
            var device = new SimulatedZapitDevice { AutoTrigger = false };
            var samples = new double[4, 10];
            device.ArmFinite(samples, 1000, Trigger);
            StringAssert.Contains(Assert.ThrowsException<InvalidOperationException>(() => device.ArmFinite(samples, 1000, Trigger)).Message, "reserved by a clocked task");
            StringAssert.Contains(Assert.ThrowsException<InvalidOperationException>(() => device.CreateFinite(10, 1000, Trigger)).Message, "reserved by a clocked task");
            Assert.ThrowsException<InvalidOperationException>(() => device.Staircase(samples, 1000));
            Assert.ThrowsException<InvalidOperationException>(() => device.Write(samples));   // not a streamed task
            device.WriteOnDemand(new double[4]);   // the on-demand task takes the lines: the clocked task is deleted
            Assert.AreEqual(1, device.ClockedTasksDeleted);
            Assert.IsFalse(device.HasClockedTask);

            double now = 0;
            device.Clock = () => now;
            device.ArmFinite(samples, 1000, Trigger);
            device.Trigger();
            now = 0.005;
            Assert.AreEqual(5, device.SamplesGenerated);
            Assert.ThrowsException<InvalidOperationException>(() => device.WriteOnDemand(new[] { 0, 0, 10.5, 0 }));
            now = 1;
            Assert.IsTrue(device.IsDone);
            device.StopClocked();
            device.CreateFinite(10, 1000, Trigger);
            Assert.ThrowsException<InvalidOperationException>(() => device.Write(new[,] { { 0.0 }, { 0 }, { 10.5 }, { 0 } }));
            Assert.ThrowsException<InvalidOperationException>(() => device.Write(new double[4, 11]));   // past the task's end
        }

        // Play Condition (ZapitPlay, before Go): trial 0 plays as a task's trial, leaves Point open after it, and a Point,
        // Staircase or LoadBank while it is armed is Refused, never an error.
        [TestMethod]
        public void PlayConditionsTrialLeavesAimingOpenAndRefusesSetupCommandsWhileArmed()
        {
            using var h = new Harness();
            var path = Unpack();
            h.Send(Load(path));
            h.Next(ZapitDaqEventKind.BankLoaded);
            h.Send(Arm(ZapitPlay.SetupTrial, 2, true, 2.0, 0.05));
            h.Next(ZapitDaqEventKind.Armed);
            StringAssert.Contains(h.Refusal(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Point, LaserVolts = 0.3 }), "cannot Point while Play Condition is armed");
            StringAssert.Contains(h.Refusal(Load(path)), "cannot LoadBank while Play Condition is armed");
            StringAssert.Contains(h.Refusal(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Staircase, LaserLevelsVolts = new[] { 0.0, 1 }, SamplesPerLevel = 10 }), "cannot Staircase while Play Condition is armed");
            Assert.IsTrue(h.Device.HasClockedTask);   // the armed trial untouched
            h.Device.Trigger();
            h.Now = 0.001;
            Assert.AreEqual(0, h.Next(ZapitDaqEventKind.Started).Trial);
            h.Now = 1;
            h.Next(ZapitDaqEventKind.Ended);
            AssertZeros(h.Device.OnDemandWrites.Last());
            h.Send(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Point, GalvoXVolts = 1, LaserVolts = 0.3 });
            h.Next(ZapitDaqEventKind.Pointed);   // aiming stays open after a play
            h.Send(Arm(1, 1, true, 2.0, 0.05));
            h.Next(ZapitDaqEventKind.Armed);
            h.Send(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Zero });
            h.Next(ZapitDaqEventKind.Zeroed);
            StringAssert.Contains(h.Refusal(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Point, LaserVolts = 0.3 }), "no Point once trials are armed");
            Assert.IsNull(h.Error);
        }

        // ZapitPlay's steps for requests and ZapitDaq's events, the node driven by hand.
        sealed class PlayHarness : IDisposable
        {
            public readonly Subject<string> Requests = new Subject<string>();
            public readonly Subject<ZapitDaqEvent> Events = new Subject<ZapitDaqEvent>();
            public readonly System.Collections.Generic.List<ZapitSetupStep> Steps = new System.Collections.Generic.List<ZapitSetupStep>();
            public Exception Error;
            readonly IDisposable subscription;

            public PlayHarness(double ceilingMw = 30)
            {
                subscription = new ZapitPlay { CeilingMw = ceilingMw }.Process(Requests, Events).Subscribe(Steps.Add, e => Error = e);
            }

            public ZapitSetupStep Ask(string request)
            {
                Requests.OnNext(request);
                return Steps.Last();
            }

            public void Loaded() => Events.OnNext(new ZapitDaqEvent { Kind = ZapitDaqEventKind.BankLoaded, Bank = ZapitBank.Load(Unpack()) });

            public void Dispose() => subscription.Dispose();
        }

        [TestMethod]
        public void PlayArmsTheConditionAsATrialAndReportsItsStages()
        {
            using var p = new PlayHarness();
            StringAssert.Contains(p.Ask("1,2,0.05").Detail, "no Zapit waveforms are loaded");
            p.Loaded();
            var arming = p.Ask("2,2.0,0.05");
            Assert.AreEqual("Arming", arming.Stage);
            var arm = arming.Command;
            Assert.AreEqual(ZapitDaqCommandKind.Arm, arm.Kind);
            Assert.AreEqual(ZapitPlay.SetupTrial, arm.Trial);
            Assert.AreEqual(2, arm.Condition);
            Assert.IsTrue(arm.LaserOn);
            Assert.AreEqual(2.0, arm.PowerMw);
            Assert.AreEqual(0.05, arm.DurationSeconds);
            Assert.IsFalse(arm.UntilStopped);   // written whole: its end is fixed at Arm
            StringAssert.Contains(p.Ask("1,2,0.05").Detail, "condition 2 is still armed or playing");
            p.Events.OnNext(new ZapitDaqEvent { Kind = ZapitDaqEventKind.Armed, Trial = 0 });
            Assert.AreEqual("Armed 2", p.Steps.Last().ToString());
            p.Events.OnNext(new ZapitDaqEvent { Kind = ZapitDaqEventKind.Started, Trial = 0 });
            Assert.AreEqual("Playing 2", p.Steps.Last().ToString());
            p.Events.OnNext(new ZapitDaqEvent { Kind = ZapitDaqEventKind.Started, Trial = 3 });   // not the play's
            Assert.AreEqual("Playing 2", p.Steps.Last().ToString());
            p.Events.OnNext(new ZapitDaqEvent { Kind = ZapitDaqEventKind.Ended, Trial = 0 });
            Assert.AreEqual("Ended 2 Ended", p.Steps.Last().ToString());
            Assert.AreEqual("Arming", p.Ask("1,8,0.05").Stage);
            p.Events.OnNext(new ZapitDaqEvent { Kind = ZapitDaqEventKind.Zeroed });   // LaserOff ends it
            Assert.AreEqual("Ended 1 Zeroed", p.Steps.Last().ToString());
            Assert.IsNull(p.Error);
        }

        [TestMethod]
        public void PlayRefusesWhatTheBankOrTheRigCannotPlayAsAStep()
        {
            using var p = new PlayHarness(ceilingMw: 5);
            p.Loaded();
            StringAssert.Contains(p.Ask("1,2").Detail, "a play is condition,powerMw,seconds");
            StringAssert.Contains(p.Ask("1.5,2,0.05").Detail, "a play is condition,powerMw,seconds");
            var missing = Assert.ThrowsException<ZapitMissingCondition>(() => ZapitBank.Load(Unpack()).Variant(4, true, 2.0));
            Assert.AreEqual(4, missing.Condition);
            Assert.AreEqual(3, missing.Count);
            Assert.IsNull(missing.Laser);
            var noCondition = p.Ask("4,2,0.05").Detail;
            foreach (var part in new[] { "waveforms", "no condition 4", "have 3" }) StringAssert.Contains(noCondition, part);
            StringAssert.Contains(p.Ask("1,3,0.05").Detail, "waveforms have no condition 1 with the laser on at 3 mW");
            StringAssert.Contains(p.Ask("1,8,0.05").Detail, "a play's power must be above 0 mW and at most ceilingMw (5 mW), not 8 mW");
            StringAssert.Contains(p.Ask("1,2,0").Detail, "more than 0 s");
            StringAssert.Contains(p.Ask("1,2,61").Detail, "longer than ZapitBank.LongestTrialSeconds (60 s)");
            StringAssert.StartsWith(p.Ask("1,2,61").Detail, "a Zapit trial of 61 s");
            Assert.IsTrue(p.Steps.All(s => s.Stage == "Refused" && s.Command == null));
            Assert.IsNull(p.Error);
            using var off = new PlayHarness(ceilingMw: 0);
            off.Loaded();
            StringAssert.Contains(off.Ask("1,2,0.05").Detail, "laser disabled");
        }

        [TestMethod]
        public void GoWithAPlayArmedZeroesTheLines()
        {
            using var p = new PlayHarness();
            p.Loaded();
            p.Requests.OnCompleted();   // Go with nothing armed: nothing
            Assert.AreEqual(0, p.Steps.Count);
            using var q = new PlayHarness();
            q.Loaded();
            q.Ask("1,2,0.05");
            q.Requests.OnCompleted();
            Assert.AreEqual("Off Go", q.Steps.Last().ToString());
            Assert.AreEqual(ZapitDaqCommandKind.Zero, q.Steps.Last().Command.Kind);
        }

        // rig.yml's laser off level is 0 V or below, down to the DAQ's -10 V: anything else stops ZapitDaq at subscribe.
        [TestMethod]
        public void AnOffLevelAboveZeroOrBelowTheRangeStopsZapitDaq()
        {
            foreach (var off in new[] { 0.5, -10.5 })
            {
                Exception error = null;
                var device = new SimulatedZapitDevice();
                using (new ZapitDaq { SampleRate = 100000, LaserOffVolts = off, DeviceFactory = () => device }.Process(new Subject<ZapitDaqCommand>()).Subscribe(_ => { }, e => error = e)) { }
                StringAssert.Contains(error?.Message, "ZapitDaq's LaserOffVolts is ", $"{off} V");
                Assert.AreEqual(0, device.OnDemandWrites.Count, $"{off} V: a line was written");
            }
        }

        // LoadBank checks the hashes the experiment names (the conditions file, scanner fit, laser curve and samples).
        [TestMethod]
        public void LoadBankRefusesABankWhoseHashesAreNotTheOnesNamed()
        {
            var path = Unpack();
            var bank = ZapitBank.Load(path);
            var conditions = Path.Combine(Path.GetDirectoryName(path), "contract_conditions.yml");
            var other = Path.GetTempFileName();
            File.WriteAllText(other, File.ReadAllText(conditions) + "\n");
            using var h = new Harness();
            var load = Load(path);
            load.ConditionsPath = other;
            StringAssert.Contains(h.Refusal(load), "conditions hash differs");
            load = Load(path);
            load.ScannerFitHash = new string('0', 64);
            StringAssert.Contains(h.Refusal(load), "scanner_fit hash");
            load = Load(path);
            load.ConditionsPath = conditions;
            load.ScannerFitHash = bank.Hashes["scanner_fit"];
            load.LaserCurveHash = bank.Hashes["laser_curve"];
            load.SampleHash = bank.Hashes["sample"];
            h.Send(load);
            h.Next(ZapitDaqEventKind.BankLoaded);
        }

        // A bank built under a ceiling any higher than rig.yml's, by half a milliwatt, is refused.
        [TestMethod]
        public void ABankBuiltUnderACeilingJustAboveTheRigsIsRefused()
        {
            Assert.AreEqual(1e9, ZapitBank.Load(Unpack()).CeilingMw);
            using var h = new Harness(ceilingMw: 1e9 - 0.5);
            StringAssert.Contains(h.Refusal(Load(Unpack())), "rebuild the bank");
        }

        // A bank whose laser rests above 0 V (built for another line) is refused, though its samples are within the DAQ's limits.
        [TestMethod]
        public void ABankWhoseOffLevelIsAboveZeroIsRefused()
        {
            using var h = new Harness();
            StringAssert.Contains(h.Refusal(Load(OffBank(0.25))), "The Zapit bank's laser off level is 0.25 V, above 0 V");
        }

        // An EarlyStop for another trial (a late one, its own trial over) leaves the trial armed now to run on.
        [TestMethod]
        public void AnEarlyStopForAnotherTrialLeavesTheTrialRunning()
        {
            using var h = new Harness(onboardSamples: 4095);
            h.Send(Load(Unpack()));
            h.Next(ZapitDaqEventKind.BankLoaded);
            h.Send(ArmUntilStopped(2, 1, true, 8.0, 2.0));
            Assert.IsTrue(h.Next(ZapitDaqEventKind.Armed).Streamed);
            h.Device.Trigger();
            h.Now = 0.1;
            h.Next(ZapitDaqEventKind.Started);
            h.Send(EarlyStop(1));
            h.Now = 0.5;
            h.NothingNext();
            h.Send(EarlyStop(2));
            h.Now = 1;
            var stopped = h.Next(ZapitDaqEventKind.Stopped);
            Assert.AreEqual(50000, stopped.EarlyStopAt, "the stop is trial 2's own, not trial 1's at 0.1 s");
            Assert.IsNull(h.Error);
        }

        // A streamed trial whose last cycle is written (its tail not yet) when its EarlyStop comes plays whole: its own ramp
        // ends it, and no early stop is logged.
        [TestMethod]
        public void AnEarlyStopAfterTheLastCycleIsWrittenLogsNoRamp()
        {
            using var h = new Harness();
            h.Send(Load(Unpack()));
            h.Next(ZapitDaqEventKind.BankLoaded);
            h.Send(ArmUntilStopped(1, 1, true, 8.0, 0.2));
            var armed = h.Next(ZapitDaqEventKind.Armed);
            Assert.IsTrue(armed.Streamed);
            Assert.AreEqual(8 * 2500 + 25000, armed.Samples);
            h.Device.Trigger();
            var now = 0.001;
            h.Now = now;
            h.Next(ZapitDaqEventKind.Started);
            while (h.Device.SamplesWritten <= 7 * 2500) h.Now = now += 0.001;
            Assert.IsTrue(h.Device.SamplesWritten <= 8 * 2500, $"{h.Device.SamplesWritten} written: into the tail");
            h.Send(EarlyStop(1));
            h.Now = 0.5;
            var stopped = h.Next(ZapitDaqEventKind.Stopped);
            Assert.AreEqual(-1, stopped.RampFrom);
            Assert.AreEqual(-1, stopped.EarlyStopAt);
            Assert.AreEqual(armed.Samples, stopped.SamplesGenerated);
            Assert.IsNull(h.Error);
        }

        // The twin with a fault set: its Stop reports a generation error once a task has run, or it never reports a task done.
        sealed class Faulty : IZapitDevice
        {
            public readonly SimulatedZapitDevice Twin;
            public bool StopThrows, NeverDone;
            public Faulty(SimulatedZapitDevice twin) => Twin = twin;
            public void WriteOnDemand(double[] volts) => Twin.WriteOnDemand(volts);
            public void ArmFinite(double[,] samples, double sampleRate, string triggerTerminal) => Twin.ArmFinite(samples, sampleRate, triggerTerminal);
            public void CreateFinite(long samples, double sampleRate, string triggerTerminal) => Twin.CreateFinite(samples, sampleRate, triggerTerminal);
            public void Write(double[,] samples) => Twin.Write(samples);
            public void StartClocked() => Twin.StartClocked();
            public double LaserEnableAboveVolts { get => Twin.LaserEnableAboveVolts; set => Twin.LaserEnableAboveVolts = value; }
            public long SamplesGenerated => Twin.SamplesGenerated;
            public long OnboardSamples => Twin.OnboardSamples;
            public bool HasClockedTask => Twin.HasClockedTask;
            public bool IsDone => !NeverDone && Twin.IsDone;
            public void StopClocked()
            {
                var had = Twin.HasClockedTask;
                Twin.StopClocked();
                if (had && StopThrows) throw new InvalidOperationException("DAQmx: the generation failed.");
            }
            public double[] Staircase(double[,] samples, double sampleRate) => Twin.Staircase(samples, sampleRate);
            public void Dispose() => Twin.Dispose();
        }

        // NI reports a generation error at Stop, after a trial written whole has played: the error stops the workflow.
        [TestMethod]
        public void AStopErrorAfterATrialWrittenWholeStopsTheWorkflow()
        {
            using var h = new Harness(onboardSamples: 4095, wrap: twin => new Faulty(twin) { StopThrows = true });
            h.Send(Load(Unpack()));
            h.Next(ZapitDaqEventKind.BankLoaded);
            h.Send(Arm(1, 1, true, 8.0, 0.5));
            Assert.IsFalse(h.Next(ZapitDaqEventKind.Armed).Streamed);
            h.Device.Trigger();
            h.Now = 0.1;
            h.Next(ZapitDaqEventKind.Started);
            h.Now = 0.8;
            for (int i = 0; i < 500 && h.Error == null; i++) Thread.Sleep(10);
            StringAssert.Contains(h.Error?.Message, "DAQmx: the generation failed.");
            AssertZeros(h.Device.OnDemandWrites.Last());
        }

        // A trial written whole ends once its samples are generated, though the DAQ has yet to say its task is done.
        [TestMethod]
        public void ATrialWrittenWholeEndsOnItsCountBeforeTheDaqSaysDone()
        {
            using var h = new Harness(wrap: twin => new Faulty(twin) { NeverDone = true });
            h.Send(Load(Unpack()));
            h.Next(ZapitDaqEventKind.BankLoaded);
            h.Send(Arm(1, 1, true, 8.0, 0.5));
            var armed = h.Next(ZapitDaqEventKind.Armed);
            h.Device.Trigger();
            h.Now = 0.1;
            h.Next(ZapitDaqEventKind.Started);
            h.Now = 0.8;
            Assert.AreEqual(armed.Samples, h.Next(ZapitDaqEventKind.Ended).SamplesGenerated);
            Assert.IsNull(h.Error);
        }

        // A trial's events log the bank's powers: a laser-off trial 0 mW whatever its Arm said, and a power above what the
        // laser delivers at a point capped there and said so (the contract bank's 40 mW: 27.474 mW).
        [TestMethod]
        public void ATrialsEventsLogTheBanksPowers()
        {
            using var h = new Harness();
            h.Send(Load(Unpack()));
            h.Next(ZapitDaqEventKind.BankLoaded);
            h.Send(Arm(1, 1, false, 8.0, 0.05));
            var off = h.Next(ZapitDaqEventKind.Armed);
            Assert.AreEqual(0, off.PowerMw);
            Assert.AreEqual(0, off.CappedPowerMw);
            h.Send(new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Zero });
            h.Next(ZapitDaqEventKind.Zeroed);
            h.Send(Arm(2, 1, true, 40.0, 0.05));
            var capped = h.Next(ZapitDaqEventKind.Armed);
            Assert.AreEqual(40.0, capped.PowerMw);
            Assert.AreEqual(27.474, capped.CappedPowerMw, 1e-9);
            Assert.IsTrue(capped.PowerCapped);
        }

        // A trial has started once the DAQ has generated its first sample.
        [TestMethod]
        public void ATrialStartsOnItsFirstSample()
        {
            using var h = new Harness();
            h.Send(Load(Unpack()));
            h.Next(ZapitDaqEventKind.BankLoaded);
            h.Send(Arm(1, 1, true, 8.0, 0.5));
            h.Next(ZapitDaqEventKind.Armed);
            h.Device.Trigger();
            h.Now = 0.00001;
            Assert.AreEqual(1, h.Device.SamplesGenerated);
            Assert.AreEqual(1, h.Next(ZapitDaqEventKind.Started).SamplesGenerated);
        }

        // The contract bank with its index and samples (scan section, then laser section, as floats) changed as given, the
        // bin's hash made again.
        static string Edited(Action<JObject> index, Action<int, List<float>> samples = null)
        {
            var path = Unpack();
            var json = JObject.Parse(File.ReadAllText(path));
            index?.Invoke(json);
            if (samples != null)
            {
                var bin = Path.ChangeExtension(path, ".bin");
                var raw = File.ReadAllBytes(bin);
                var values = new float[raw.Length / sizeof(float)];
                Buffer.BlockCopy(raw, 0, values, 0, raw.Length);
                var list = values.ToList();
                samples((int)json["scan_rows"] * 3, list);
                raw = new byte[list.Count * sizeof(float)];
                Buffer.BlockCopy(list.ToArray(), 0, raw, 0, raw.Length);
                File.WriteAllBytes(bin, raw);
                using var sha = System.Security.Cryptography.SHA256.Create();
                json["hashes"]["bin"] = string.Concat(sha.ComputeHash(raw).Select(b => b.ToString("x2")));
            }
            File.WriteAllText(path, json.ToString());
            return path;
        }

        static string Refused(Action<JObject> index, Action<int, List<float>> samples = null) =>
            Assert.ThrowsException<InvalidOperationException>(() => ZapitBank.Load(Edited(index, samples))).Message;

        // The bank is checked whole: its version, its samples' range and count, each condition's number and scan end, and
        // each variant's blocks, tail and off level. Condition 1's first variant: laser cycle at 0 (2500 rows), tail at 2500
        // (25000 rows, 10 cycles); its scan end is scan row 2500.
        [TestMethod]
        public void ABankOutOfShapeIsRefusedNamingWhat()
        {
            JToken First(JObject i) => i["conditions"][0]["variants"][0];
            StringAssert.Contains(Refused(i => i["version"] = 1), "is a version 1 Zapit bank");
            StringAssert.Contains(Refused(null, (laser, s) => s[laser + 10] = -10.5f), "holds a value outside +/-10 V");
            StringAssert.Contains(Refused(null, (laser, s) => s.Add(0)), "does not match Settings_ZapitBank_T.json's scan_rows and laser_rows");
            StringAssert.Contains(Refused(i => i["conditions"][1]["condition"] = 5), "condition 2 is numbered 5");
            StringAssert.Contains(Refused(null, (laser, s) => s[2500 * 3 + 2] = 1), "condition 1 does not end with the LED at 0 V");
            StringAssert.Contains(Refused(i => First(i)["tail_replaces"] = 1), "condition 1 has tail_cycles 10 with tail_replaces 1");
            StringAssert.Contains(Refused(i => First(i)["laser_tail"]["offset"] = (int)i["laser_rows"] - 100), "condition 1 has a block outside its section");
            StringAssert.Contains(Refused(i => First(i)["laser_cycle"]["length"] = 2499), "condition 1 has a laser cycle unlike its scan cycle in length");
            StringAssert.Contains(Refused(i => First(i)["tail_cycles"] = 11), "condition 1 has a laser tail unlike its tail_cycles in length");
            StringAssert.Contains(Refused(null, (laser, s) => s[laser + 27499] = 0.5f), "condition 1 at 2 mW does not end with the laser at its off level (0 V)");
        }

        // A trial's body is its laser cycles, then its tail from the tail's first row.
        [TestMethod]
        public void TheTailStartsOnTheRowAfterTheBody()
        {
            var bank = ZapitBank.Load(Edited(null, (laser, s) => s[laser + 2500] = 0.125f));
            var variant = bank.Variant(1, true, 2.0);
            var samples = bank.Assemble(1, variant, 3);
            Assert.AreEqual(7500, bank.BodyRows(1, variant, 3));
            Assert.AreEqual(0.125, samples[2, 7500]);
            Assert.AreNotEqual(0.125, samples[2, 0]);
        }

        // A variant with no tail cycles ends on one row at the off level, which replaces the body's last row.
        [TestMethod]
        public void ATailOfNoCyclesReplacesTheBodysLastRow()
        {
            var bank = ZapitBank.Load(Edited(i =>
            {
                var v = i["conditions"][0]["variants"][0];
                v["tail_cycles"] = 0;
                v["tail_replaces"] = 1;
                v["laser_tail"] = new JObject { ["offset"] = 27499, ["length"] = 1 };
            }));
            var variant = bank.Variant(1, true, 2.0);
            Assert.AreEqual(7499, bank.BodyRows(1, variant, 3));
            Assert.AreEqual(7500, bank.TrialRows(1, variant, 3));
            Assert.AreEqual(7500, bank.Assemble(1, variant, 3).GetLength(1));
        }
    }
}
