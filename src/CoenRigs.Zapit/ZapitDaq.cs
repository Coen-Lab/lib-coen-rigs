using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Reactive;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Xml.Serialization;
using Bonsai;

namespace CoenRigs.Zapit
{
    /// <summary>
    /// Runs Zapit on the rig's NI DAQ (or its simulated twin). Trials: a loaded bank's cycles and ramp tail concatenated
    /// into one finite AO task, armed on the trigger line, at most <see cref="ZapitBank.LongestTrialSeconds"/> long and ending with laser
    /// and LED at 0 V. A trial whose end is fixed at Arm (a duration, not UntilStopped) is written whole before its trigger.
    /// A trial an EarlyStop may end (an Arm with UntilStopped) is streamed: its task does not regenerate,
    /// the first samples are written before the start and a feeder thread (priority Highest, the Windows timer at 1 ms, the
    /// only thread that calls the DAQ while the trial streams) keeps the lead less its longest write and the bank's longest
    /// scan cycle written ahead (6292 samples for one rig's bank). Every write ends on a laser sample at 0 V (the galvos'
    /// blanking), so a DAQ that runs out of samples holds the laser off; a bank with a laser cycle without one cannot stream.
    /// An EarlyStop writes nothing: the feeder streams the ramp from the first scan-cycle boundary at or after the samples
    /// written, so it starts within <see cref="EarlyStopLeadSeconds"/> of the EarlyStop, in phase with the scan, and writes
    /// nothing after the ramp's last sample (laser and LED at 0 V), where the DAQ runs out and stops itself (about 10 ms; NI's
    /// Stop of a running task takes about 110 ms on a USB-6453). A streamed trial whose DAQ runs out of samples (or fails)
    /// before its ramp's end has every line zeroed at once and is logged as Underflowed. An underflow leaves the experiment
    /// running, up to the <see cref="UnderflowLimit"/>th, which is an error; any other DAQ failure is an error at once. An
    /// EarlyStop to a trial written whole changes nothing once it has started (its own ramp ends it). Between trials the clocked task is stopped
    /// and deleted and every line zeroed on a short-lived on-demand task.
    /// Here a laser "at 0 V" is at its off level: <see cref="LaserOffVolts"/> (0 mW on rig.yml's linear line, never above
    /// 0 V; one rig's -0.04 V), or a loaded bank's own (its laser curve's 0 mW volts), and "zeroed" puts the laser there.
    /// Calibration: on-demand points, and a laser staircase read back through the photodiode on the AO clock. Every line is
    /// zeroed on subscribe and on unsubscribe, however the workflow stops, and at Bonsai's exit if a teardown held up never
    /// reached it. A Point once trials are armed, and any bank ZapitDaq will not take (one that does not read or match its
    /// hashes, built for another sample rate, over the ceiling, or with laser volts outside <see cref="LaserOffVolts"/> to <see cref="LaserMaxVolts"/>),
    /// are Refused (an event; the experiment runs on), as are a Point, Staircase or LoadBank while a trial is armed; any other
    /// refusal or DAQ error is an error. Play Condition's trial (<see cref="ZapitPlay.SetupTrial"/>, trial 0, armed
    /// only before Go) is a trial like any other but leaves Point and Staircase open after it. No laser sample above
    /// <see cref="LaserCeilingVolts"/> is written except by the staircase (the calibration that measures the laser curve the
    /// ceiling comes from), and a bank holding one, built under a ceiling above <see cref="CeilingMw"/> (peak), or delivering
    /// more average power than it asked (average), is refused at LoadBank. The simulated twin starts a trial on a Trigger
    /// command, as the NI DAQ on its line. A trial that has played is noticed at the next Arm as well as by polling. A bank's
    /// first streamed trial is refused, the lines zeroed, before its task starts, unless the samples it keeps written ahead
    /// cover the device's onboard buffer and 20 ms more (one rig: 6292 over 4095 + 2000), so a lead too short fails at once, not
    /// at a random underflow. With <see cref="LaserEnableChannel"/> set, the laser's digital enable line follows the laser
    /// line sample for sample, in the same writes on the AO sample clock: high exactly while the laser is above its off level
    /// (and the float slack), so low on a laser-off trial, at every zero and whenever the laser is at its off level.
    /// </summary>
    [Description("Runs Zapit trials and calibration steps on the rig's NI DAQ, or its simulated twin.")]
    public class ZapitDaq : Combinator<ZapitDaqCommand, ZapitDaqEvent>
    {
        /// <summary>Whether to run the simulated twin instead of the NI DAQ.</summary>
        [Description("Whether to run the simulated twin instead of the NI DAQ.")]
        public bool Simulated { get; set; }

        /// <summary>Galvo X's AO channel, such as Dev1/ao0.</summary>
        [Description("Galvo X's AO channel, such as Dev1/ao0.")]
        public string GalvoXChannel { get; set; } = "";

        /// <summary>Galvo Y's AO channel.</summary>
        [Description("Galvo Y's AO channel.")]
        public string GalvoYChannel { get; set; } = "";

        /// <summary>The laser's AO channel.</summary>
        [Description("The laser's AO channel.")]
        public string LaserChannel { get; set; } = "";

        /// <summary>The laser's digital enable DO line, such as Dev1/port0/line0 (rig.yml's zapit.laserEnableChannel), on a
        /// port the card clocks; empty, the default, for none. Set, it is high on exactly the samples whose laser volts are
        /// above the off level, on the AO sample clock, and low at every zero: for a laser whose analog input alone leaks light
        /// at its off level (an Obis in mixed digital and analog modulation).</summary>
        [Description("The laser's digital enable DO line, such as Dev1/port0/line0 (rig.yml's zapit.laserEnableChannel); empty for none. High exactly while the laser is above its off level, on the AO sample clock; low at every zero.")]
        public string LaserEnableChannel { get; set; } = "";

        /// <summary>The masking LED's AO channel.</summary>
        [Description("The masking LED's AO channel.")]
        public string LedChannel { get; set; } = "";

        /// <summary>The photodiode's AI channel, read by the laser staircase.</summary>
        [Description("The photodiode's AI channel, read by the laser staircase.")]
        public string PhotodiodeChannel { get; set; } = "";

        /// <summary>How the photodiode is wired.</summary>
        [Description("How the photodiode is wired.")]
        public ZapitInputTerminal PhotodiodeTerminalConfiguration { get; set; }

        /// <summary>The trigger line trials start on, such as /Dev1/PFI0.</summary>
        [Description("The trigger line trials start on, such as /Dev1/PFI0.")]
        public string TriggerTerminal { get; set; } = "";

        /// <summary>The AO sample rate, in samples per second; a bank built for another is refused.</summary>
        [Description("The AO sample rate, in samples per second; a bank built for another is refused.")]
        public double SampleRate { get; set; }

        /// <summary>The rig's laser ceiling, a peak power in mW (rig.yml's zapit.ceilingMw); a bank built under a higher one is refused. At 0, the default, the laser is disabled and ZapitDaq refuses any laser sample above 0 V, so a lost mapping fails safe.</summary>
        [Description("The rig's laser ceiling, a peak power in mW; a bank built under a higher one is refused. At 0 (the default) the laser is disabled and ZapitDaq refuses any laser sample above 0 V.")]
        public double CeilingMw { get; set; }

        /// <summary>The highest laser control volts (rig.yml's zapit.laserMinMaxControlVolts[1]). ZapitDaq refuses any laser sample above it or below <see cref="LaserOffVolts"/>. The default, 0, refuses any laser sample above 0 V.</summary>
        [Description("The highest laser control volts (rig.yml's laserMinMaxControlVolts[1]). Any laser sample above it or below LaserOffVolts is refused.")]
        public double LaserMaxVolts { get; set; }

        /// <summary>The laser's off level (Rigs.ZapitRig's LaserOffControlVolts: 0 mW on rig.yml's linear line, within
        /// laserMinMaxControlVolts and never above 0 V; one rig's -0.04 V), 0 V or below. Every line is zeroed with the laser at
        /// the off level: this, or once a bank is loaded the bank's own (<see cref="ZapitBank.LaserOffVolts"/>, the laser
        /// curve's 0 mW volts), which may not be below this. ZapitDaq refuses any laser sample below it. The default, 0,
        /// keeps the laser at 0 V.</summary>
        [Description("The laser's off level: 0 mW on rig.yml's linear line (0 V or below; one rig's -0.04 V). Every zero writes it on the laser line (a loaded bank's own once loaded); any laser sample below it is refused.")]
        public double LaserOffVolts { get; set; }

        /// <summary>The laser ceiling as control volts: rig.yml's zapit.ceilingMw through the rig's laser curve (coen_rigs.zapit's
        /// max_control_volts, passed at launch). ZapitDaq refuses any laser sample above it, and any bank holding one. The
        /// default, 0, refuses any laser sample above 0 V, so a lost mapping fails safe.</summary>
        [Description("The laser ceiling as control volts (ceilingMw through the laser curve, from the launch). Any laser sample above it is refused; 0, the default, refuses any above 0 V.")]
        public double LaserCeilingVolts { get; set; }

        /// <summary>The most an early stop's ramp starts after the EarlyStop, in seconds (one rig: 63 to 90 ms measured). A streamed
        /// trial keeps this less its longest write (to a laser sample at 0 V: 1208 samples in one rig's bank) and the bank's longest
        /// scan cycle written ahead of the generation, which must cover the device's onboard buffer and 20 ms more: at 100000
        /// samples/s with 2500-sample cycles, 6292 samples ahead of a USB-6453's 4095 (one rig's), checked at a bank's first
        /// streamed trial. A lab constant, not a rig.yml setting; TrialRules' hold and laser-cap limits read it too.</summary>
        public const double EarlyStopLeadSeconds = 0.1;

        /// <summary>The minimum pulse width of the NI digital filter on the trigger line, in seconds, always applied: an EMI
        /// spike (about 10 ns on one rig's PFI0) does not start a trial. The trigger is a level held about 1 s; the filter delays the
        /// recognised edge by about its width. A lab constant, not a rig.yml setting.</summary>
        public const double TriggerFilterSeconds = 1e-4;

        /// <summary>The underflows that stop an experiment: a streamed trial whose DAQ runs out of samples before its ramp's end
        /// has every line zeroed (the laser ending without its ramp, from a laser sample at 0 V) and is logged as Underflowed,
        /// and the experiment runs on, until the experiment's underflows reach this, which is an error. A lab constant, not a
        /// rig.yml setting.</summary>
        public const int UnderflowLimit = 3;

        /// <summary>Tests replace the device; null takes <see cref="Simulated"/>.</summary>
        [XmlIgnore, Browsable(false)]
        internal Func<IZapitDevice>? DeviceFactory { get; set; }

        // The experiments not yet disposed, and whether ZeroUndisposed is hooked to the process's exit, under Live.
        static readonly HashSet<Experiment> Live = new HashSet<Experiment>();
        static bool exitHooked;

        /// <summary>Zeroes the lines of every experiment not disposed, as Bonsai exits: a teardown held up, which ControlServer's
        /// watchdog or EndAfterStop ends with Environment.Exit, never reached it, and NI's AO lines hold their last value after
        /// the process, so the galvos and the laser would stay where the last Point (a grid run's) or trial put them. Run by
        /// those watchdogs before Environment.Exit (<see cref="CoenRigs.Control.TeardownWatchdog.BeforeExit"/>), where no time limit applies, and again
        /// at the process's exit, where .NET Framework gives every handler 2 s together: so the device gates are waited on
        /// 1 s in all, not per experiment. An experiment zeroed without its gate (a device call held it past the wait) is zeroed
        /// again under the gate, waited on <see cref="ExitRegateWait"/> more in all, once per exit: the call inside it may
        /// still land its volts after the first zeros, and the process may end before that call's own thread zeroes them
        /// again. After a watchdog's BeforeExit pass, the process-exit pass waits on no gate again.</summary>
        internal static void ZeroUndisposed()
        {
            Experiment[] experiments;
            lock (Live) experiments = Live.ToArray();
            var waited = Stopwatch.StartNew();
            foreach (var experiment in experiments) experiment.ZeroAtExit(ExitGateWait - waited.Elapsed);
            waited.Restart();
            foreach (var experiment in experiments) experiment.ZeroAgainUnderGate(ExitRegateWait - waited.Elapsed);
        }

        static readonly TimeSpan ExitGateWait = TimeSpan.FromSeconds(1);

        // The second wait, for the gate of an experiment zeroed without it, made once per exit: with ExitGateWait, 1.7 s of
        // waiting in all. At the process's exit alone that is under the 2 s .NET Framework gives its handlers together. On
        // the watchdog's End path the BeforeExit pass makes both waits and the process-exit pass after it waits on none
        // (ZeroAtExit skips an experiment already zeroed; ZeroAgainUnderGate only tries a gate still held, without waiting), so
        // the worst case is End's 0.5 s for its stderr line + 1.0 s + 0.7 s = 2.2 s before Environment.Exit, and about
        // nothing after it, under its 3 s kill. A gate never let go (an NI call that never returns) costs this and no
        // more: the exit goes on.
        static readonly TimeSpan ExitRegateWait = TimeSpan.FromSeconds(0.7);


        // The bank stores float32 volts from coen_rigs.zapit's float maths: some rows come out a few microvolts below 0 (-2e-6 V
        // in the contract bank), and a maximum such as 4.9 V reads back 1e-7 V above it. The laser limits allow that rounding and no more.
        internal const double FloatSlackVolts = 1e-4;   // ZapitSetupCapture's too

        /// <summary>The most a Point may put on the masking LED line: 5 V, the level a trial's waveforms hold it at while the masking light is on (coen_rigs' <c>zapit/waveforms.py</c> <c>LED_VOLTS</c>).</summary>
        public const double LedMaxVolts = 5.0;
        const double FloatSlackMw = 1e-3;   // the bank's powers come from the same float maths

        /// <summary>Runs each command in order and reports what the DAQ did.</summary>
        public override IObservable<ZapitDaqEvent> Process(IObservable<ZapitDaqCommand> source) => Observable.Create<ZapitDaqEvent>(observer =>
        {
            if (!(SampleRate > 0))
                throw new InvalidOperationException("ZapitDaq needs SampleRate above 0 (rig.yml's zapit block).");
            if (!(LaserOffVolts <= 0) || !(LaserOffVolts >= -ZapitBank.RangeVolts))
                throw new InvalidOperationException($"ZapitDaq's LaserOffVolts is {LaserOffVolts} V: the laser's off level is 0 V or below (rig.yml's zapit laserMinMaxMw and laserMinMaxControlVolts).");
            var wiring = new ZapitWiring
            {
                AnalogOutputs = new[] { GalvoXChannel, GalvoYChannel, LaserChannel, LedChannel },
                Photodiode = PhotodiodeChannel,
                PhotodiodeTerminalConfiguration = PhotodiodeTerminalConfiguration,
                LaserEnable = LaserEnableChannel ?? "",
            };
            if (DeviceFactory == null && !Simulated && (wiring.AnalogOutputs.Any(string.IsNullOrEmpty) || string.IsNullOrEmpty(PhotodiodeChannel)))
                throw new InvalidOperationException("ZapitDaq needs its four AO channels and the photodiode channel (rig.yml's zapit block).");
            // The twin starts on the Trigger command the workflow sends with the line, so a desk run triggers as late as a rig.
            var device = DeviceFactory?.Invoke() ?? (Simulated ? new SimulatedZapitDevice { AutoTrigger = false, LaserEnableWired = wiring.LaserEnable.Length > 0 } : CreateNi(wiring));
            Experiment experiment;
            try { experiment = new Experiment(this, device, observer); }
            catch
            {
                device.Dispose();
                throw;
            }
            var commands = source.Subscribe(experiment.Handle, experiment.Fail, experiment.Complete);
            return new CompositeDisposable(commands, experiment);
        });

        [MethodImpl(MethodImplOptions.NoInlining)]
        static IZapitDevice CreateNi(ZapitWiring wiring) => new NiZapitDevice(wiring);

        /// <summary>The shortest write of a streamed trial, in seconds of samples: NI's writes are slow calls (up to 11 ms on
        /// a USB-6453). Internal and settable only so a hardware check can stream a laser-off bank in a real bank's writes.</summary>
        internal static double StreamMinWriteSeconds = 0.005;

        /// <summary>How far past the onboard FIFO a streamed trial must keep written ahead, in seconds: the feeder's slack.</summary>
        internal const double StreamMarginSeconds = 0.02;

        static long SamplesIn(double seconds, double sampleRate) => (long)Math.Floor(seconds * sampleRate + 1e-6);

        /// <summary>How a bank's trials stream. Every write ends on a laser sample at 0 V (at most <see cref="FloatSlackVolts"/>,
        /// the galvos' blanking), so a DAQ that runs out of samples holds the laser off: the longest write is the longest
        /// stretch of any trial to such a sample (cycles, a cycle joining the ramp tail, at least
        /// <see cref="StreamMinWriteSeconds"/>). A streamed trial keeps the lead less the longest write and the longest scan
        /// cycle written ahead, so an early stop's ramp, which starts on the first cycle boundary at or after the samples
        /// written, starts within the lead. Problem says why the bank's trials cannot stream.</summary>
        internal sealed class StreamPlan
        {
            public long Lead, MaxWrite, LongestCycle, Target;
            public string? Problem;
        }

        internal static StreamPlan PlanStream(ZapitBank bank)
        {
            var plan = new StreamPlan
            {
                Lead = SamplesIn(EarlyStopLeadSeconds, bank.SampleRate),
                MaxWrite = Math.Max(1, SamplesIn(StreamMinWriteSeconds, bank.SampleRate)),
                LongestCycle = bank.Conditions.Max(c => c.ScanCycle.Length),
            };
            foreach (var c in bank.Conditions)
                foreach (var v in c.Variants)
                {
                    var s = bank.Assemble(c.Condition, v, 2);   // two cycles then the ramp tail: every join a trial, cut short or not, makes
                    bool dark = false;
                    long last = -1;   // a write starts after a laser sample at the off level
                    for (int i = 0; i < s.GetLength(1); i++)
                    {
                        if (!Dark(s[2, i], bank)) continue;
                        dark |= i < c.ScanCycle.Length;
                        plan.MaxWrite = Math.Max(plan.MaxWrite, i - last);
                        last = i;
                    }
                    if (!dark && plan.Problem == null)
                        plan.Problem = $"The Zapit bank's condition {c.Condition} {(v.LaserOn ? $"at {v.PowerMw} mW" : "with the laser off")} has no laser sample at 0 V in its scan cycle";
                }
            plan.Target = plan.Lead - plan.MaxWrite - plan.LongestCycle;
            return plan;
        }

        /// <summary>Whether a laser sample is the bank's off level (at most <see cref="FloatSlackVolts"/> above it): the
        /// samples a streamed trial's writes end on.</summary>
        static bool Dark(double laserVolts, ZapitBank bank) => laserVolts <= bank.LaserOffVolts + FloatSlackVolts;

        [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint milliseconds);
        [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint milliseconds);

        sealed class Trial
        {
            public ZapitDaqCommand Command = null!;
            public ZapitBankVariant Variant = null!;
            public int Cycles;
            public long Samples;
            public long StopAt;
            public double Seconds;
            public bool Started;
            public bool Stopping;
            public Feed? Feed;   // a streamed trial's; null for one written whole
        }

        // A streamed trial's samples, under the device gate: the trial as armed (its cycles, then its ramp tail), or, cut by
        // an early stop at RampFrom, its cycles to there and the same ramp tail, which ends with laser and LED at 0 V. The
        // feeder writes nothing past End: a trial cut short runs out of samples there and its DAQ stops itself, holding that
        // last sample, in about 10 ms; NI's Stop of a task still running takes about 110 ms on a USB-6453. Every write
        // ends on a laser sample at 0 V, which a DAQ that runs out of samples holds.
        sealed class Feed
        {
            public ZapitBank Bank = null!;
            public double[,] Samples = null!;
            public long Body;   // the armed trial's first ramp-tail row
            public int TailRows;
            public long Target;
            public long MaxWrite;
            public long Written;
            public long Generated;   // the last count read
            public long ReadAt = Stopwatch.GetTimestamp();   // when, as Stopwatch ticks
            public long MinAhead = long.MaxValue;
            public long RampFrom = -1;
            public long EarlyStopAt = -1;
            public Exception? Failure;

            public long Total => Samples.GetLength(1);

            /// <summary>The samples to write: the task's, or an early stop's ramp end.</summary>
            public long End => RampFrom < 0 ? Total : RampFrom + TailRows;

            long Row(long sample) => RampFrom < 0 || sample < RampFrom ? sample : Body + sample - RampFrom;

            /// <summary>The next write: from the samples written to the last laser sample at 0 V before <paramref name="limit"/>
            /// (exclusive), or nothing when no such sample is there.</summary>
            public double[,]? Next(long limit)
            {
                limit = Math.Min(limit, End);
                long last = limit - 1;
                while (last >= Written && !Dark(Samples[2, Row(last)], Bank)) last--;
                if (last < Written) return null;
                var next = new double[4, last - Written + 1];
                for (int i = 0; i < next.GetLength(1); i++)
                {
                    var row = Row(Written + i);
                    for (int channel = 0; channel < 4; channel++) next[channel, i] = Samples[channel, row];
                }
                return next;
            }
        }

        sealed class Experiment : IDisposable
        {
            readonly ZapitDaq node;
            readonly IZapitDevice device;
            readonly IObserver<ZapitDaqEvent> observer;   // called only from Deliver, one thread at a time, with no gate held
            readonly object gate = new object();
            // Every device call is made under the device gate, taken after the gate and never before it: the feeder takes only
            // the device gate, so a slow subscriber never starves it.
            readonly object deviceGate = new object();
            // The events, posted under the gate and delivered once it is let go (Deliver), in order, by one thread at a time, so
            // a subscriber's lock is never waited on with the gate held. A setup node holding its own lock sends ZapitDaq a
            // command while ZapitDaq's event waits for that lock on another thread (LaserOff during a grid run as a frame
            // sends the next point): with events sent under the gate, the two threads waited on each other for ever.
            readonly Queue<Notification<ZapitDaqEvent>> outbox = new Queue<Notification<ZapitDaqEvent>>();
            bool delivering;   // under the outbox: a thread is delivering, and delivers what others post meanwhile
            readonly Thread monitor;
            readonly Thread feeder;
            readonly ManualResetEventSlim feeding = new ManualResetEventSlim(false);
            volatile bool disposed;
            volatile bool zeroedUngated;   // ZeroAtExit's wait for the device gate ran out: it zeroed without it
            bool zeroedAgain;   // under the device gate: ZeroAgainUnderGate zeroed the lines after that
            volatile bool regateWaited;   // ZeroAgainUnderGate has waited for the device gate once: it waits no more
            ZapitBank? bank;
            Trial? trial;
            Feed? feed;   // under the device gate: the streamed trial the feeder tops up
            bool trialsArmed;   // a task's trial was armed (not Play Condition's): Point is refused for the rest of the experiment
            ZapitBank? planned;   // the bank plan is for
            StreamPlan? plan;
            bool leadChecked;   // plan passed CheckLead on this DAQ
            bool fineTimer;   // timeBeginPeriod(1) held while a streamed trial is armed
            int underflows;   // the experiment's so far: UnderflowLimit stops it

            // The lines zeroed: galvos and LED at 0 V and the laser at its off level, the loaded bank's (its laser curve's
            // 0 mW volts) or, before one, LaserOffVolts (rig.yml's linear line). Every zero writes it, the exit's and the
            // dispose's too; only the agent's zero after Bonsai has exited writes 0 V.
            double[] Zeros => new[] { 0, 0, bank?.LaserOffVolts ?? node.LaserOffVolts, 0 };

            // The laser-enable line is high above the off level the zeros write, as Dark has it: set before the first write
            // and again as a bank (with its own off level) is loaded.
            void SetLaserEnableLevel() => device.LaserEnableAboveVolts = Zeros[2] + FloatSlackVolts;

            public Experiment(ZapitDaq node, IZapitDevice device, IObserver<ZapitDaqEvent> observer)
            {
                this.node = node;
                this.device = device;
                this.observer = observer;
                SetLaserEnableLevel();
                device.WriteOnDemand(Zeros);
                lock (Live)
                {
                    if (!exitHooked)
                    {
                        AppDomain.CurrentDomain.ProcessExit += (sender, e) => ZeroUndisposed();
                        CoenRigs.Control.TeardownWatchdog.AddBeforeExit(ZeroUndisposed);
                    }
                    exitHooked = true;
                    Live.Add(this);
                }
                monitor = new Thread(Monitor) { IsBackground = true, Name = "ZapitDaq" };
                feeder = new Thread(Feeder) { IsBackground = true, Name = "ZapitDaq feeder", Priority = ThreadPriority.Highest };
                monitor.Start();
                feeder.Start();
            }

            // The device gate is waited on for what is left of the exit's wait at most, as a thread held up holding it would
            // hold the exit up too; the lines are zeroed either way. The monitor and the feeder stop at disposed, and a command
            // already past Handle's check looks again under the device gate (Open), so nothing is written after the zeros. A
            // device call already inside the gate when the wait ran out zeroes the lines again as it leaves (ZeroIfExiting),
            // and the exit zeroes them again under the gate once it is let go (ZeroAgainUnderGate).
            public void ZeroAtExit(TimeSpan wait)
            {
                if (disposed) return;
                disposed = true;
                var entered = System.Threading.Monitor.TryEnter(deviceGate, wait > TimeSpan.Zero ? wait : TimeSpan.Zero);
                if (!entered) zeroedUngated = true;
                try
                {
                    try { device.StopClocked(); } catch (Exception) { }   // at exit each step is tried: a failed stop must not keep the zeros from being written
                    try { device.WriteOnDemand(Zeros); } catch (Exception) { }   // at exit nothing is left to tell: the lines are zeroed by every pass that can
                    try { device.Dispose(); } catch (Exception) { }   // at exit, after the zeros: a failed close changes nothing on the lines
                }
                finally
                {
                    if (entered) System.Threading.Monitor.Exit(deviceGate);
                }
            }

            // After ZeroAtExit zeroed without the device gate: waits for it again, for the wait given at most, and zeroes the
            // lines under it, so the device call that held it (its write landing after the first zeros) has ended before the
            // process does. Once done it is not done again. The wait is made once per exit: after a watchdog's BeforeExit pass
            // whose wait ran out, the process-exit pass only tries the gate, without waiting, and zeroes under it if the call
            // has ended meanwhile, so End's worst case stays 2.2 s, not 2.9 s, against its 3 s kill (ExitRegateWait).
            public void ZeroAgainUnderGate(TimeSpan wait)
            {
                if (!zeroedUngated || zeroedAgain) return;
                if (regateWaited) wait = TimeSpan.Zero;
                regateWaited = true;
                if (!System.Threading.Monitor.TryEnter(deviceGate, wait > TimeSpan.Zero ? wait : TimeSpan.Zero)) return;
                try
                {
                    if (zeroedAgain) return;
                    try { device.StopClocked(); } catch (Exception) { }   // at exit each step is tried: a failed stop must not keep the zeros from being written
                    try { device.WriteOnDemand(Zeros); } catch (Exception) { }   // at exit nothing is left to tell: the lines are zeroed by every pass that can
                    zeroedAgain = true;
                }
                finally { System.Threading.Monitor.Exit(deviceGate); }
            }

            public void Handle(ZapitDaqCommand command)
            {
                lock (gate)
                {
                    if (disposed) return;
                    try
                    {
                        switch (command.Kind)
                        {
                            case ZapitDaqCommandKind.LoadBank: LoadBank(command); break;
                            case ZapitDaqCommandKind.Arm: Arm(command); break;
                            case ZapitDaqCommandKind.EarlyStop: EarlyStop(command); break;
                            case ZapitDaqCommandKind.Zero: Finish(ZapitDaqEventKind.Zeroed); break;
                            case ZapitDaqCommandKind.Point: Point(command); break;
                            case ZapitDaqCommandKind.Staircase: Staircase(command); break;
                            case ZapitDaqCommandKind.Trigger: (device as SimulatedZapitDevice)?.Trigger(); break;
                            default: throw new InvalidOperationException($"ZapitDaq has no command {command.Kind}.");
                        }
                    }
                    catch (Exception error)
                    {
                        if (!disposed) Post(Notification.CreateOnError<ZapitDaqEvent>(error));
                    }
                }
                Deliver();
            }

            // Under the device gate, before a command's device calls: ZeroAtExit (Bonsai exiting) sets disposed without the
            // gate a command holds, then zeroes the lines under the device gate, so a command already past Handle's check
            // (waiting for the device gate as the zeros were written) would put its volts back on the lines. Thrown, it ends
            // the command; Handle drops it, as the experiment is disposed.
            void Open()
            {
                if (disposed) throw new ObjectDisposedException(nameof(ZapitDaq), "Bonsai is exiting and the lines were zeroed.");
            }

            // Under the device gate, as a command's or the feeder's device calls end (finally): ZeroAtExit waits for the device
            // gate only so long (ExitGateWait, shared by every experiment), then zeroes without it, so a device call already
            // inside the gate then (a cold DAQmx task's creation, a Point's write on a slow USB card) could put its volts back
            // on the lines after the zeros. Its thread zeroes them again here as it leaves, and the exit, waiting for the
            // gate again (ZeroAgainUnderGate), zeroes them once more before the process ends. Only if the call outlasts that
            // wait too, or NI never returns, can its volts outlive the exit: then nothing can be written.
            void ZeroIfExiting()
            {
                if (!zeroedUngated) return;
                try { device.StopClocked(); } catch (Exception) { }   // at exit each step is tried: a failed stop must not keep the zeros from being written
                try { device.WriteOnDemand(Zeros); } catch (Exception) { }   // at exit nothing is left to tell: the lines are zeroed by every pass that can
            }

            public void Fail(Exception error)
            {
                Post(Notification.CreateOnError<ZapitDaqEvent>(error));
                Deliver();
            }

            public void Complete()
            {
                Post(Notification.CreateOnCompleted<ZapitDaqEvent>());
                Deliver();
            }

            void LoadBank(ZapitDaqCommand command)
            {
                if (RefusedWhileArmed(command)) return;
                // Any bank ZapitDaq will not take (one that does not read or match its hashes, built for another sample rate,
                // over the ceiling, or with laser volts outside LaserOffVolts to LaserMaxVolts, as a power below the laser curve's
                // threshold gives): Refused, never an error, so the setup experiment runs on and shows why, and any bank loaded
                // before stays. LoadBank touches no device. (28 Nov 2026: a bank at 0.15 mW, its laser at -0.04 V, stopped
                // the workflow, and the person saw only that the waveforms were not loaded.)
                ZapitBank loaded;
                try
                {
                    loaded = ZapitBank.Load(command.Path ?? throw new InvalidOperationException("LoadBank needs the bank's Path."));
                    if (loaded.SampleRate != node.SampleRate)
                        throw new InvalidOperationException(FormattableString.Invariant($"The Zapit bank was built for {loaded.SampleRate} samples/s; the rig runs {node.SampleRate}."));
                    loaded.Verify(command.ConditionsPath, command.ScannerFitHash, command.LaserCurveHash, command.SampleHash);
                    if (!(loaded.CeilingMw <= node.CeilingMw))
                        throw new InvalidOperationException(FormattableString.Invariant($"The Zapit bank was built under a {loaded.CeilingMw} mW ceiling, above rig.yml's zapit.ceilingMw ({node.CeilingMw} mW): rebuild the bank."));
                    // Like with like: ceiling_mw and ceilingMw are peak powers (above); a variant's powers are time-averaged per
                    // point, so its delivered average is held to its asked average. The bank's ceiling_mw is its own claim: its
                    // samples' peak is held to the rig's ceiling as volts (LaserCeilingVolts, ceilingMw through the laser curve).
                    var raised = loaded.Conditions.SelectMany(c => c.Variants).FirstOrDefault(v => v.LaserOn && !(v.CappedPowerMw <= v.PowerMw + FloatSlackMw));
                    if (raised != null)
                        throw new InvalidOperationException(FormattableString.Invariant($"The Zapit bank delivers {raised.CappedPowerMw} mW on average where {raised.PowerMw} mW was asked: rebuild the bank."));
                    if (!(loaded.LaserOffVolts <= FloatSlackVolts))
                        throw new InvalidOperationException(FormattableString.Invariant($"The Zapit bank's laser off level is {loaded.LaserOffVolts} V, above 0 V: rebuild the bank."));
                    RefuseLaser(new[] { loaded.MinLaserVolts, loaded.MaxLaserVolts }, "The Zapit bank's samples");
                }
                catch (Exception refusal)
                {
                    var why = refusal is InvalidOperationException ? refusal.Message : "The Zapit bank does not read: " + refusal.Message;
                    Emit(new ZapitDaqEvent { Kind = ZapitDaqEventKind.Refused, Detail = why + " " + command.Path });
                    return;
                }
                lock (deviceGate)
                {
                    bank = loaded;
                    SetLaserEnableLevel();
                }
                Emit(new ZapitDaqEvent { Kind = ZapitDaqEventKind.BankLoaded, Bank = loaded, Detail = command.Path });
            }

            // A streamed trial keeps the plan's target written ahead (the lead less the longest write and the longest scan cycle,
            // so an early stop's ramp starts within the lead). It must cover the onboard FIFO, which NI fills from it, with
            // StreamMarginSeconds to spare, or the generation would catch up with the feeder; and every write must be able to
            // end on a laser sample at 0 V. Fixed per DAQ and bank, so checked at a bank's first streamed trial, the task
            // created (NI knows its onboard buffer only then), before its start.
            void CheckLead(ZapitBank loaded, StreamPlan plan)
            {
                if (plan.Problem != null)
                    throw new InvalidOperationException(plan.Problem + ", so a streamed trial's DAQ could hold the laser on should it run out of samples: ZapitDaq writes a streamed trial " +
                        "(one an early stop may end) only in pieces ending on a laser sample at 0 V, the galvos' blanking. Trials with a fixed duration still run; rebuild the bank with blanking in every laser cycle to stream.");
                var rate = loaded.SampleRate;
                long onboard = device.OnboardSamples, margin = SamplesIn(StreamMarginSeconds, rate), minimum = onboard + margin;
                if (plan.Target >= minimum) return;
                var c = System.Globalization.CultureInfo.InvariantCulture;
                throw new InvalidOperationException(string.Format(c,
                    "A streamed Zapit trial keeps {0} samples written ahead of the DAQ: the early-stop lead ({1} samples, lib-coen-rigs' ZapitDaq.EarlyStopLeadSeconds, {2} s at {3} samples/s) " +
                    "less its longest write ({4} samples, to a laser sample at 0 V) and the bank's longest scan cycle ({5} samples). That is under the DAQ's onboard buffer ({6} samples per channel) plus a {7}-sample margin ({8} samples), " +
                    "so the DAQ could run out of samples mid-trial: ZapitDaq.EarlyStopLeadSeconds must be raised to at least {9} s before trials run on this DAQ.",
                    plan.Target, plan.Lead, EarlyStopLeadSeconds, rate, plan.MaxWrite, plan.LongestCycle, onboard, margin, minimum, (minimum + plan.MaxWrite + plan.LongestCycle) / rate));
            }

            void Arm(ZapitDaqCommand command)
            {
                var loaded = bank ?? throw new InvalidOperationException($"Trial {command.Trial} cannot arm: no Zapit bank is loaded.");
                if (trial != null) Poll(trial);   // it may have started or ended since the monitor's last look
                if (disposed) return;
                if (trial != null && trial.Started)
                    throw new InvalidOperationException($"Trial {command.Trial} cannot arm while trial {trial.Command.Trial} still plays.");
                if (trial != null) Finish(ZapitDaqEventKind.Stopped);   // armed but never triggered
                if (disposed) return;   // a subscriber disposed the node inside that event: the lines are zeroed
                if (command.Trial != ZapitPlay.SetupTrial) trialsArmed = true;   // Play Condition's, before Go, leaves aiming open
                var watch = Stopwatch.StartNew();
                var variant = loaded.Variant(command.Condition, command.LaserOn, command.PowerMw);
                var cycles = loaded.Cycles(command.Condition, variant, command.DurationSeconds);
                var samples = loaded.Assemble(command.Condition, variant, cycles);
                RefuseLaser(Laser(samples), $"Trial {command.Trial}'s bank samples");   // every sample written, streamed or not, comes from these
                // A trial an EarlyStop may end (until stopped) is streamed; one whose end is fixed at Arm is
                // written whole, regeneration allowed, as it ran on a rig.
                Feed? streamed = null;
                if (command.UntilStopped)
                {
                    if (planned != loaded)
                    {
                        plan = PlanStream(loaded);
                        planned = loaded;
                        leadChecked = false;
                    }
                    if (plan!.Problem != null) CheckLead(loaded, plan);   // refused before any task exists
                    streamed = new Feed { Bank = loaded, Samples = samples, Body = loaded.BodyRows(command.Condition, variant, cycles), TailRows = variant.TailRows, Target = plan.Target, MaxWrite = plan.MaxWrite };
                }
                lock (deviceGate)
                {
                    try
                    {
                        Open();
                        device.WriteOnDemand(Zeros);
                        if (streamed == null) device.ArmFinite(samples, loaded.SampleRate, node.TriggerTerminal);
                        else
                        {
                            try
                            {
                                device.CreateFinite(samples.GetLength(1), loaded.SampleRate, node.TriggerTerminal);
                                // The first window before the start, where a write never waits; the feeder writes the rest.
                                var first = streamed.Next(streamed.Target) ?? throw new InvalidOperationException($"Trial {command.Trial} has no laser sample at 0 V in its first {streamed.Target} samples to end its first write on.");
                                device.Write(first);
                                streamed.Written = first.GetLength(1);
                                if (!leadChecked) CheckLead(loaded, plan!);
                                leadChecked = true;
                                Open();   // Bonsai began to exit during the task's creation: not started
                                device.StartClocked();
                            }
                            catch
                            {
                                device.WriteOnDemand(Zeros);   // deletes the task: the lines at 0 V
                                throw;
                            }
                            feed = streamed;
                        }
                    }
                    finally { ZeroIfExiting(); }
                }
                if (streamed != null)
                {
                    FineTimer(true);
                    feeding.Set();
                }
                trial = new Trial { Command = command, Variant = variant, Cycles = cycles, Samples = samples.GetLength(1), StopAt = samples.GetLength(1), Seconds = samples.GetLength(1) / loaded.SampleRate, Feed = streamed };
                Emit(TrialEvent(ZapitDaqEventKind.Armed, 0, watch.Elapsed.TotalSeconds));
            }

            // A streamed trial's early stop writes nothing: the feeder streams its ramp from the first scan-cycle boundary at
            // or after the samples written (so the laser stays in phase with the scan), less than the lead past the samples
            // generated. A trial written whole is not changed: its own ramp ends it where it was armed to (NI's write into a
            // running buffer waits until those samples are generated, too late, holding the gate).
            void EarlyStop(ZapitDaqCommand command)
            {
                if (trial == null || trial.Command.Trial != command.Trial || trial.Stopping) return;   // already over
                Poll(trial);   // started (so it ramps) or ended since the monitor's last look
                if (disposed || trial == null) return;
                if (!trial.Started)
                {
                    Finish(ZapitDaqEventKind.Stopped);
                    return;
                }
                var f = trial.Feed;
                if (f == null) return;
                var loaded = bank!;
                var condition = trial.Command.Condition;
                int cycleRows = loaded.Conditions[condition - 1].ScanCycle.Length;
                lock (deviceGate)
                {
                    Open();
                    if (f.Failure != null) return;   // the next poll reports it
                    f.EarlyStopAt = f.Generated;   // read by the Poll above
                    trial.Stopping = true;
                    // The ramp starts on a cycle boundary, so the laser stays in phase with the scan: the trial cut to fewer cycles.
                    var cycles = (int)((f.Written + trial.Variant.TailReplaces + cycleRows - 1) / cycleRows);
                    if (cycles >= trial.Cycles) return;   // its own ramp comes first
                    f.RampFrom = loaded.BodyRows(condition, trial.Variant, cycles);
                    trial.StopAt = f.RampFrom + trial.Variant.TailRows;
                }
            }

            void Point(ZapitDaqCommand command)
            {
                if (trialsArmed)
                {
                    Emit(new ZapitDaqEvent { Kind = ZapitDaqEventKind.Refused, Detail = "ZapitDaq takes no Point once trials are armed (after Go)" });
                    return;
                }
                if (RefusedWhileArmed(command)) return;
                RefuseLaser(new[] { command.LaserVolts }, "The aiming point");
                if (!(command.LedVolts >= 0 && command.LedVolts <= LedMaxVolts))
                    throw new InvalidOperationException(FormattableString.Invariant($"The aiming point drives the masking LED to {command.LedVolts} V, outside 0 to {LedMaxVolts} V (a trial's level)."));
                lock (deviceGate)
                {
                    try
                    {
                        Open();
                        device.WriteOnDemand(new[] { command.GalvoXVolts, command.GalvoYVolts, command.LaserVolts, command.LedVolts });
                    }
                    finally { ZeroIfExiting(); }
                }
                Emit(new ZapitDaqEvent { Kind = ZapitDaqEventKind.Pointed });
            }

            void Staircase(ZapitDaqCommand command)
            {
                // Between trials too: the staircase is not held to the ceiling's volts (below), so it is calibration only.
                if (trialsArmed)
                {
                    Emit(new ZapitDaqEvent { Kind = ZapitDaqEventKind.Refused, Detail = "ZapitDaq takes no Staircase once trials are armed (after Go)" });
                    return;
                }
                if (RefusedWhileArmed(command)) return;
                var levels = command.LaserLevelsVolts;
                if (levels == null || levels.Length == 0 || command.SamplesPerLevel < 1)
                    throw new InvalidOperationException("A Zapit staircase needs laser levels and at least one sample per level.");
                // The staircase measures the laser curve LaserCeilingVolts comes from, so it covers the laser's range: every
                // other limit holds (ceilingMw 0 disables it, and 0 to LaserMaxVolts).
                RefuseLaser(levels, "The staircase", ceilingVolts: false);
                var samples = new double[4, levels.Length * command.SamplesPerLevel + 1];   // the last sample: laser off
                for (int i = 0; i < samples.GetLength(1); i++)
                {
                    samples[0, i] = command.GalvoXVolts;
                    samples[1, i] = command.GalvoYVolts;
                    samples[2, i] = i < samples.GetLength(1) - 1 ? levels[i / command.SamplesPerLevel] : Zeros[2];
                }
                double[] read;
                lock (deviceGate)
                {
                    try
                    {
                        Open();
                        device.WriteOnDemand(Zeros);
                        read = device.Staircase(samples, node.SampleRate);
                        device.WriteOnDemand(Zeros);
                    }
                    finally { ZeroIfExiting(); }
                }
                Emit(new ZapitDaqEvent { Kind = ZapitDaqEventKind.StaircaseRead, Samples = samples.GetLength(1), AnalogIn = read });
            }

            void RefuseLaser(double[] volts, string what, bool ceilingVolts = true)
            {
                double max = volts.Max(), min = volts.Min();
                if (node.CeilingMw <= 0 && max > 0)
                    throw new InvalidOperationException(FormattableString.Invariant($"{what} drive the laser to {max} V, but rig.yml's zapit.ceilingMw is 0 (laser disabled)."));
                if (!(max <= node.LaserMaxVolts + FloatSlackVolts) || !(min >= node.LaserOffVolts - FloatSlackVolts))
                    throw new InvalidOperationException(FormattableString.Invariant($"{what} drive the laser from {min} to {max} V, outside {node.LaserOffVolts} to {node.LaserMaxVolts} V (the laser's off level, 0 mW on rig.yml's zapit laserMinMaxMw and laserMinMaxControlVolts, to laserMinMaxControlVolts[1])."));
                if (ceilingVolts && !(max <= node.LaserCeilingVolts + FloatSlackVolts))
                    throw new InvalidOperationException(FormattableString.Invariant($"{what} drive the laser to {max} V, above the ceiling's {node.LaserCeilingVolts} V (LaserCeilingVolts: rig.yml's zapit.ceilingMw through the laser curve)."));
            }

            static double[] Laser(double[,] samples) => Enumerable.Range(0, samples.GetLength(1)).Select(i => samples[2, i]).ToArray();

            // A Point, Staircase or LoadBank while a trial is armed (Play Condition's, before Go) is Refused, an event: the
            // experiment runs on, the trial untouched.
            bool RefusedWhileArmed(ZapitDaqCommand command)
            {
                if (trial != null) Poll(trial);   // it may have ended since the monitor's last look
                if (disposed || trial == null) return disposed;
                Emit(new ZapitDaqEvent { Kind = ZapitDaqEventKind.Refused, Detail = $"ZapitDaq cannot {command.Kind} while " + (trial.Command.Trial == ZapitPlay.SetupTrial ? "Play Condition" : $"trial {trial.Command.Trial}") + " is armed" });
                return true;
            }

            // Stops and deletes any clocked task and zeroes every line, the zero written even when the stop reports an error;
            // the trial is over. Returns the samples generated (a failed stream's last count) and the stop's error, if any.
            long Stop(out Exception? stopError)
            {
                long generated = 0;
                stopError = null;
                var f = trial?.Feed;
                lock (deviceGate)
                {
                    feed = null;
                    feeding.Reset();
                    if (f != null)
                    {
                        generated = f.Generated;
                        if (f.Failure == null)
                        {
                            try { generated = Math.Max(generated, device.SamplesGenerated); }
                            catch (Exception) { }   // a stream run out of samples: its count stands, and the stop reports the error
                        }
                    }
                    else
                    {
                        try { generated = device.SamplesGenerated; }
                        catch (Exception error) { stopError = error; }
                    }
                    try { device.StopClocked(); }
                    catch (Exception error) { stopError ??= error; }
                    finally { device.WriteOnDemand(Zeros); }
                }
                trial = null;
                FineTimer(false);
                return generated;
            }

            void Finish(ZapitDaqEventKind kind)
            {
                var ended = trial;
                var generated = Stop(out var stopError);
                // A streamed trial past its ramp's end is over whatever the DAQ reports (one cut short has run out of samples
                // there, as meant): it held its last sample, laser and LED at 0 V.
                if (stopError != null && !(ended?.Feed != null && generated >= ended.StopAt)) throw stopError;
                Emit(ended == null ? new ZapitDaqEvent { Kind = kind } : TrialEvent(ended, kind, generated, 0));
            }

            ZapitDaqEvent TrialEvent(ZapitDaqEventKind kind, long generated, double armSeconds) => TrialEvent(trial!, kind, generated, armSeconds);

            static ZapitDaqEvent TrialEvent(Trial t, ZapitDaqEventKind kind, long generated, double armSeconds) => new ZapitDaqEvent
            {
                Kind = kind,
                Trial = t.Command.Trial,
                Condition = t.Command.Condition,
                LaserOn = t.Command.LaserOn,
                PowerMw = t.Variant.PowerMw,
                CappedPowerMw = t.Variant.CappedPowerMw,
                PowerCapped = t.Variant.PowerCapped,
                Samples = t.Samples,
                TrialSeconds = t.Seconds,
                SamplesGenerated = generated,
                ArmSeconds = armSeconds,
                Streamed = t.Feed != null,
                MinSamplesAhead = t.Feed == null || t.Feed.MinAhead == long.MaxValue ? -1 : t.Feed.MinAhead,
                EarlyStopAt = t.Feed?.RampFrom >= 0 ? t.Feed.EarlyStopAt : -1,
                RampFrom = t.Feed?.RampFrom ?? -1,
            };

            void Emit(ZapitDaqEvent e)
            {
                e.Time = DateTimeOffset.Now;
                e.Underflows = underflows;
                Post(Notification.CreateOnNext(e));
            }

            void Post(Notification<ZapitDaqEvent> notification)
            {
                lock (outbox) outbox.Enqueue(notification);
            }

            // With no gate held: sends the events posted so far, unless another thread is sending them, which then sends these
            // too, so no caller waits on a subscriber another thread holds. A call with nothing to send claims nothing, so a
            // command's events usually come inside its call: the monitor, polling every 1 ms, may deliver them itself, so a
            // caller waits for them.
            void Deliver()
            {
                lock (outbox)
                {
                    if (delivering || outbox.Count == 0) return;
                    delivering = true;
                }
                while (true)
                {
                    Notification<ZapitDaqEvent> next;
                    lock (outbox)
                    {
                        if (outbox.Count == 0 || disposed)
                        {
                            outbox.Clear();
                            delivering = false;
                            return;
                        }
                        next = outbox.Dequeue();
                    }
                    try { next.Accept(observer); }
                    catch (Exception error)
                    {
                        lock (outbox) delivering = false;
                        if (next.Kind != NotificationKind.OnNext) Rethrow(error, next.Kind);
                        else
                        {
                            try { observer.OnError(error); }   // a subscriber's error, as when events were sent inside the command
                            catch (Exception terminal) { Rethrow(terminal, NotificationKind.OnError); }
                        }
                        return;
                    }
                }
            }

            // A subscriber's throw from OnError or OnCompleted goes back to the caller; on the monitor's thread, which has
            // no caller to take it and where it would end the process, it is written to the log instead.
            void Rethrow(Exception error, NotificationKind kind)
            {
                if (Thread.CurrentThread != monitor) ExceptionDispatchInfo.Capture(error).Throw();
                Console.Error.WriteLine($"ZapitDaq: a subscriber threw from {kind} on the monitor thread: {error}");
            }

            // fresh: read the DAQ's count of a streamed trial (Arm, EarlyStop) rather than the feeder's last; the monitor takes the
            // feeder's, so the feeder is not kept waiting on the DAQ's slow calls (IsDone up to 16 ms, the count up to 4 ms on
            // a USB-6453). A streamed trial is over once its samples to write are all generated.
            void Poll(Trial current, bool fresh = true)
            {
                long generated;
                bool done;
                var f = current.Feed;
                lock (deviceGate)
                {
                    if (f == null)
                    {
                        generated = device.SamplesGenerated;
                        done = device.IsDone;
                    }
                    else
                    {
                        // The feeder reads the count every loop: one older than 10 ms means it is held up, and the monitor reads it.
                        if ((fresh || Stopwatch.GetTimestamp() - f.ReadAt > Stopwatch.Frequency / 100) && f.Failure == null && feed == f)
                        {
                            try
                            {
                                var count = device.SamplesGenerated;
                                f.ReadAt = Stopwatch.GetTimestamp();
                                f.Generated = Math.Max(f.Generated, count);
                                // Once they run out NI's count reads on past the samples written (about 52 more on a USB-6453), the read not failing.
                                if (f.Written < f.End && count >= f.Written)
                                    throw new InvalidOperationException($"The DAQ had generated {count} of the {f.Written} samples written: it ran out of samples (NI's -200290, the generation stopped to prevent the regeneration of old samples).");
                            }
                            catch (Exception error) { StreamFailed(f, error); }
                        }
                        generated = f.Generated;
                        done = f.Failure != null || generated >= f.End;
                    }
                }
                if (!current.Started && generated > 0)
                {
                    current.Started = true;
                    Emit(TrialEvent(ZapitDaqEventKind.Started, generated, 0));
                    if (disposed) return;
                }
                if (trial != current) return;
                if (f?.Failure != null && generated < current.StopAt)
                {
                    Stop(out _);   // zeroed already, by StreamFailed
                    // Run out of samples: the experiment runs on, up to UnderflowLimit. Any other failure (a write or read that
                    // failed, or lines that could not be zeroed) stops it at once.
                    var underflow = Underflow(f.Failure);
                    if (underflow) underflows++;
                    var stops = !underflow || underflows >= UnderflowLimit;
                    var c = System.Globalization.CultureInfo.InvariantCulture;
                    var message = string.Format(c,
                        "ZapitDaq's trial {0} failed at sample {1} of the {2} before its ramp's end (samples written: {3}, the last with the laser at 0 V), so every line was zeroed at once, the laser ending without its ramp, ",
                        current.Command.Trial, generated, current.StopAt, f.Written) +
                        (!underflow ? "and the workflow stopped: "
                        : stops ? string.Format(c, "and the workflow stopped at the experiment's underflow {0} (ZapitDaq.UnderflowLimit): ", underflows)
                        : string.Format(c, "and the experiment runs on (underflow {0} of the {1} that stop it): ", underflows, UnderflowLimit)) + f.Failure.Message;
                    var underflowed = TrialEvent(current, ZapitDaqEventKind.Underflowed, generated, 0);
                    underflowed.Detail = message;
                    Emit(underflowed);   // the trial's own event, logged before any error stops the workflow
                    if (stops) throw new InvalidOperationException(message, f.Failure);
                    return;
                }
                if (done || generated >= current.StopAt)
                    Finish(current.Stopping ? ZapitDaqEventKind.Stopped : ZapitDaqEventKind.Ended);
            }

            // Under the device gate: a streamed trial's DAQ ran out of samples (NI: "to prevent the regeneration of old
            // samples"), or a write or read failed. The card holds its last sample, the laser maybe on: zero every line at once,
            // here, not at the monitor's next look; the monitor then reports it (Poll).
            // NI's -200290 ("the generation has stopped to prevent the regeneration of old samples"), and the twin's.
            static bool Underflow(Exception error) => error.Message.IndexOf("regeneration of old samples", StringComparison.OrdinalIgnoreCase) >= 0;

            void StreamFailed(Feed f, Exception error)
            {
                f.Failure = error;
                feeding.Reset();
                try { f.Generated = Math.Max(f.Generated, device.SamplesGenerated); }
                catch (Exception) { }   // the last count read stands
                // Run out of samples: the generation stopped at the samples written, so with all of them written (a trial cut
                // short, at its ramp's end) the trial played to its end.
                if (Underflow(error)) f.Generated = Math.Max(f.Generated, f.Written);
                if (f.Written < f.End && f.Generated >= f.Written) f.MinAhead = 0;   // ran dry before its end
                try { device.StopClocked(); }
                catch (Exception) { }   // NI reports the failed generation here too
                finally
                {
                    try { device.WriteOnDemand(Zeros); }
                    catch (Exception zero) { f.Failure = new AggregateException("ZapitDaq could not zero the lines after a failed trial.", error, zero); }
                }
            }

            // Tops up the streamed trial to its target written ahead, in writes of a chunk, so none waits on NI and the device
            // gate is never held long. With all its samples written there is nothing to write, so the feeder asks NI whether
            // the task is done (a slow call): at its end it is, and a trial cut short has run out of samples there, which NI
            // reports as an error, not always with its count of samples generated reaching the samples written (26 Nov 2026).
            void TopUp(Feed f)
            {
                if (f.Written >= f.End)
                {
                    if (device.IsDone) f.Generated = Math.Max(f.Generated, f.End);   // throws once run out of samples: StreamFailed
                    else f.Generated = Math.Max(f.Generated, device.SamplesGenerated);
                    f.ReadAt = Stopwatch.GetTimestamp();
                    return;
                }
                var generated = device.SamplesGenerated;
                f.ReadAt = Stopwatch.GetTimestamp();
                f.Generated = Math.Max(f.Generated, generated);
                if (generated > 0 && f.Written < f.End) f.MinAhead = Math.Min(f.MinAhead, f.Written - generated);
                while (f.Written < f.End && f.Written - generated < f.Target)
                {
                    var next = f.Next(f.Written + f.MaxWrite) ?? throw new InvalidOperationException($"ZapitDaq found no laser sample at 0 V within {f.MaxWrite} samples of sample {f.Written} to end a write on.");
                    device.Write(next);
                    f.Written += next.GetLength(1);
                }
            }

            void Feeder()
            {
                while (!disposed)
                {
                    bool active = false;
                    lock (deviceGate)
                    {
                        var f = feed;
                        if (!disposed && f != null && f.Failure == null)
                        {
                            active = true;
                            try { TopUp(f); }
                            catch (Exception error) { StreamFailed(f, error); }
                            finally { ZeroIfExiting(); }
                        }
                    }
                    if (active) Thread.Sleep(1);
                    else feeding.Wait(100);
                }
            }

            // Thread.Sleep(1) sleeps a whole 15.6 ms timer tick unless the timer runs at 1 ms: held while a streamed trial is armed.
            void FineTimer(bool on)
            {
                if (on == fineTimer) return;
                fineTimer = on;
                try
                {
                    if (on) timeBeginPeriod(1);
                    else timeEndPeriod(1);
                }
                catch (Exception) { }   // no winmm (not Windows): the feeder's sleeps are coarser
            }

            void Monitor()
            {
                while (!disposed)
                {
                    try
                    {
                        lock (gate)
                        {
                            if (!disposed && trial != null) Poll(trial, fresh: false);
                        }
                    }
                    catch (Exception error)
                    {
                        lock (gate)
                        {
                            if (!disposed) Post(Notification.CreateOnError<ZapitDaqEvent>(error));
                        }
                        Deliver();
                        return;
                    }
                    Deliver();
                    Thread.Sleep(1);
                }
            }

            // Zeroes first, under the gate: the monitor and the feeder touch the device only under the device gate and stop
            // once they see disposed, and no event is sent after it. A dispose from inside an event the monitor sends (on its
            // own thread) or with the gate held never joins the monitor; the feeder never takes the gate. The monitor is
            // waited on for 1 s at most: it may be sending an event to a subscriber that waits on a lock this caller holds,
            // and it touches the device only under the gate after checking disposed, so the lines stay at 0 V either way.
            public void Dispose()
            {
                lock (Live) Live.Remove(this);
                lock (gate)
                {
                    if (disposed) return;
                    disposed = true;
                    try
                    {
                        lock (deviceGate)
                        {
                            feed = null;
                            try { device.StopClocked(); }   // NI reports a failed generation here: the lines are zeroed all the same
                            finally
                            {
                                try { device.WriteOnDemand(Zeros); }
                                finally { device.Dispose(); }
                            }
                        }
                    }
                    finally
                    {
                        FineTimer(false);
                        feeding.Set();
                    }
                }
                if (Thread.CurrentThread != feeder) feeder.Join();
                if (Thread.CurrentThread != monitor && !System.Threading.Monitor.IsEntered(gate)) monitor.Join(TimeSpan.FromSeconds(1));
            }
        }
    }
}
