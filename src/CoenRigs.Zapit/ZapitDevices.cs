using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using NationalInstruments.DAQmx;
using NiTask = NationalInstruments.DAQmx.Task;

namespace CoenRigs.Zapit
{
    /// <summary>The AO lines (galvo X, galvo Y, laser), photodiode AI line and optional laser-enable DO line of a Zapit DAQ, as NI physical channels.</summary>
    public sealed class ZapitWiring
    {
        /// <summary>The three AO channels in sample-row order: galvo X, galvo Y, laser.</summary>
        public string[] AnalogOutputs { get; set; } = new string[3];

        /// <summary>A fourth AO channel, open in every task and always written 0 V. The card shares its output buffer among
        /// the channels in use: a USB-6453's 16383 samples are 4095 each with four and 5461 with three, more than a streamed
        /// trial's lead (<see cref="ZapitDaq.EarlyStopLeadSeconds"/>) covers.</summary>
        public string HeldOutput { get; set; } = "";

        /// <summary>The photodiode's AI channel.</summary>
        public string Photodiode { get; set; } = "";

        /// <summary>How the photodiode is wired.</summary>
        public ZapitInputTerminal PhotodiodeTerminalConfiguration { get; set; }

        /// <summary>The laser's digital enable DO line, such as Dev1/port0/line0, or empty for none: the line is then never touched.</summary>
        public string LaserEnable { get; set; } = "";

        /// <summary>The device's AO sample clock terminal, which the photodiode AI follows.</summary>
        public string AnalogOutputClock => "/" + AnalogOutputs[0].Split('/')[0] + "/ao/SampleClock";
    }

    /// <summary>The photodiode's AI terminal configuration.</summary>
    public enum ZapitInputTerminal
    {
        /// <summary>Referenced single-ended.</summary>
        Rse,
        /// <summary>Non-referenced single-ended.</summary>
        Nrse,
        /// <summary>Differential.</summary>
        Differential,
    }

    /// <summary>The DAQ under <see cref="ZapitDaq"/>: NI's or the simulated twin, with the same refusals. With a laser-enable
    /// line wired, every write (on-demand, clocked or streamed) sets it with the AO lines from their laser row: high on exactly
    /// the samples whose laser volts are above <see cref="LaserEnableAboveVolts"/>, on the AO sample clock, in the same writes.</summary>
    public interface IZapitDevice : IDisposable
    {
        /// <summary>The laser volts the laser-enable line is high above (ZapitDaq's off level and its float slack); at or
        /// below it the line is low. Unused with no line wired.</summary>
        double LaserEnableAboveVolts { get; set; }

        /// <summary>Writes one value per AO line on a short-lived on-demand task. As on NI, where the on-demand task
        /// takes the AO lines, any clocked task is stopped and deleted first.</summary>
        void WriteOnDemand(double[] volts);

        /// <summary>Writes <paramref name="samples"/> (one row per AO line) to a new finite clocked task and starts it,
        /// generating on the first rising edge of <paramref name="triggerTerminal"/> (at once when empty): a trial whose end
        /// is fixed at Arm, written whole, regeneration allowed. Refused while a clocked task exists. NI's puts its digital
        /// filter of minimum pulse width <see cref="ZapitDaq.TriggerFilterSeconds"/> on the start trigger, so a glitch shorter
        /// than it does not start the task; the filter delays the recognised edge by about that width.</summary>
        void ArmFinite(double[,] samples, double sampleRate, string triggerTerminal);

        /// <summary>Creates, not starts, a finite clocked task of <paramref name="samples"/> per channel that does not
        /// regenerate: its samples are streamed with <see cref="Write"/>, the first before <see cref="StartClocked"/>. A
        /// generation that catches up with the samples written stops with an error (NI: "to prevent the regeneration of old
        /// samples"), the lines holding the last sample generated. The trigger and its filter as <see cref="ArmFinite"/>'s.
        /// Refused while a clocked task exists.</summary>
        void CreateFinite(long samples, double sampleRate, string triggerTerminal);

        /// <summary>Appends <paramref name="samples"/> to the streamed task's samples. Once started, a write returns only when
        /// its last sample is within about the onboard FIFO and the USB transfers in flight of the generation (about 8000
        /// samples on a USB-6453; a 27000-sample write blocked about 240 ms), so ZapitDaq writes small chunks.</summary>
        void Write(double[,] samples);

        /// <summary>Starts the streamed task: it generates from its trigger, or at once with none.</summary>
        void StartClocked();

        /// <summary>The clocked task's samples per channel generated so far (0 before its trigger).</summary>
        long SamplesGenerated { get; }

        /// <summary>The clocked task's onboard FIFO, in samples per channel (0 with no task): a streamed trial keeps more
        /// than it written ahead of the generation.</summary>
        long OnboardSamples { get; }

        /// <summary>Whether a clocked task exists.</summary>
        bool HasClockedTask { get; }

        /// <summary>Whether the clocked task has generated all its samples.</summary>
        bool IsDone { get; }

        /// <summary>Stops and deletes the clocked task, if any.</summary>
        void StopClocked();

        /// <summary>Plays <paramref name="samples"/> as finite AO and reads the photodiode on the AO sample clock, one value
        /// per sample. Refused while a clocked task exists.</summary>
        double[] Staircase(double[,] samples, double sampleRate);
    }

    static class ZapitDeviceChecks
    {
        public static void Range(double[] volts)
        {
            if (volts.Length != 3) throw new InvalidOperationException("A Zapit on-demand write needs 3 values: galvo X, galvo Y, laser.");
            if (volts.Any(v => !(Math.Abs(v) <= ZapitBank.RangeVolts))) throw new InvalidOperationException($"A Zapit write exceeds +/-{ZapitBank.RangeVolts} V.");
        }

        public static void Range(double[,] samples)
        {
            if (samples.GetLength(0) != 3 || samples.GetLength(1) < 1) throw new InvalidOperationException("Zapit clocked samples need 3 rows (galvo X, galvo Y, laser) and at least one column.");
            foreach (var v in samples) if (!(Math.Abs(v) <= ZapitBank.RangeVolts)) throw new InvalidOperationException($"Zapit clocked samples exceed +/-{ZapitBank.RangeVolts} V.");
        }

        /// <summary>The values as the four AO channels take them: <see cref="ZapitWiring.HeldOutput"/> last, at 0 V.</summary>
        public static double[] WithHeld(double[] volts) => new[] { volts[0], volts[1], volts[2], 0 };

        /// <summary>The samples as the four AO channels take them: <see cref="ZapitWiring.HeldOutput"/>'s row last, at 0 V.</summary>
        public static double[,] WithHeld(double[,] samples)
        {
            var all = new double[4, samples.GetLength(1)];
            Array.Copy(samples, all, samples.Length);   // row by row, so the last row stays 0
            return all;
        }

        /// <summary>The laser-enable line for each column of <paramref name="samples"/>: high where its laser volts are above <paramref name="aboveVolts"/>.</summary>
        public static bool[] LaserEnabled(double[,] samples, double aboveVolts) =>
            Enumerable.Range(0, samples.GetLength(1)).Select(i => samples[2, i] > aboveVolts).ToArray();

        /// <summary>The laser-enable line's samples in NI's port format: every bit set where it is high, so the one line the
        /// channel holds is set whichever bit NI maps it to.</summary>
        public static uint[] LaserEnablePort(double[,] samples, double aboveVolts) =>
            LaserEnabled(samples, aboveVolts).Select(high => high ? uint.MaxValue : 0u).ToArray();

        public static InvalidOperationException Reserved() =>
            new InvalidOperationException("The Zapit AO lines are reserved by a clocked task; it must be stopped and deleted first.");
    }

    /// <summary>The NI DAQ, through NationalInstruments.DAQmx.</summary>
    sealed class NiZapitDevice : IZapitDevice
    {
        readonly ZapitWiring wiring;
        NiTask? clocked;
        AnalogMultiChannelWriter? writer;   // the streamed task's
        // The laser-enable line's clocked task beside the AO's: on the AO sample clock, started before it, written with it.
        NiTask? enableClocked;
        DigitalSingleChannelWriter? enableWriter;   // the streamed task's

        public NiZapitDevice(ZapitWiring wiring) => this.wiring = wiring;

        public double LaserEnableAboveVolts { get; set; }

        bool HasEnable => !string.IsNullOrEmpty(wiring.LaserEnable);

        NiTask EnableTask(string name)
        {
            var task = new NiTask(name);
            try { task.DOChannels.CreateChannel(wiring.LaserEnable, "", ChannelLineGrouping.OneChannelForEachLine); }
            catch
            {
                task.Dispose();
                throw;
            }
            return task;
        }

        // The enable line's finite task on the AO sample clock: it generates sample for sample with the AO task, from the
        // AO's trigger, so it is started first. Null with no line wired.
        NiTask? EnableClockedTask(string name, long samples, double sampleRate, WriteRegenerationMode regeneration)
        {
            if (!HasEnable) return null;
            var task = EnableTask(name);
            try
            {
                task.Timing.ConfigureSampleClock(wiring.AnalogOutputClock, sampleRate, SampleClockActiveEdge.Rising, SampleQuantityMode.FiniteSamples, checked((int)samples));
                task.Stream.WriteRegenerationMode = regeneration;
                return task;
            }
            catch
            {
                task.Dispose();
                throw;
            }
        }

        NiTask AnalogOutputTask(string name)
        {
            var task = new NiTask(name);
            foreach (var channel in wiring.AnalogOutputs.Append(wiring.HeldOutput))
                task.AOChannels.CreateVoltageChannel(channel, "", -ZapitBank.RangeVolts, ZapitBank.RangeVolts, AOVoltageUnits.Volts);
            return task;
        }

        // The enable line goes low before the AO lines are written and high after, so it is never high on a laser level it is low for.
        public void WriteOnDemand(double[] volts)
        {
            ZapitDeviceChecks.Range(volts);
            var enable = volts[2] > LaserEnableAboveVolts;
            try { StopClocked(); }   // a failed generation is reported here: the lines are written all the same
            finally
            {
                try
                {
                    if (!enable) WriteEnable(false);
                }
                finally
                {
                    using var task = AnalogOutputTask("ZapitOnDemand");
                    new AnalogMultiChannelWriter(task.Stream).WriteSingleSample(true, ZapitDeviceChecks.WithHeld(volts));
                }
                if (enable) WriteEnable(true);
            }
        }

        void WriteEnable(bool enable)
        {
            if (!HasEnable) return;
            using var task = EnableTask("ZapitLaserEnableOnDemand");
            new DigitalSingleChannelWriter(task.Stream).WriteSingleSampleSingleLine(true, enable);
        }

        public void ArmFinite(double[,] samples, double sampleRate, string triggerTerminal)
        {
            ZapitDeviceChecks.Range(samples);
            if (clocked != null) throw ZapitDeviceChecks.Reserved();
            var task = TrialTask(samples.GetLength(1), sampleRate, triggerTerminal);
            NiTask? enable = null;
            try
            {
                task.Stream.WriteRegenerationMode = WriteRegenerationMode.AllowRegeneration;
                enable = EnableClockedTask("ZapitLaserEnableTrial", samples.GetLength(1), sampleRate, WriteRegenerationMode.AllowRegeneration);
                if (enable != null)
                {
                    new DigitalSingleChannelWriter(enable.Stream).WriteMultiSamplePort(false, ZapitDeviceChecks.LaserEnablePort(samples, LaserEnableAboveVolts));
                    enable.Start();
                }
                new AnalogMultiChannelWriter(task.Stream).WriteMultiSample(false, ZapitDeviceChecks.WithHeld(samples));
                task.Start();
                clocked = task;
                enableClocked = enable;
            }
            catch
            {
                enable?.Dispose();
                task.Dispose();
                throw;
            }
        }

        public void CreateFinite(long samples, double sampleRate, string triggerTerminal)
        {
            if (clocked != null) throw ZapitDeviceChecks.Reserved();
            var task = TrialTask(samples, sampleRate, triggerTerminal);
            NiTask? enable = null;
            try
            {
                task.Stream.WriteRegenerationMode = WriteRegenerationMode.DoNotAllowRegeneration;
                task.Stream.Timeout = 2000;   // a write never waits on a streamed trial: one that does is an error, not a hang
                task.Control(TaskAction.Verify);
                enable = EnableClockedTask("ZapitLaserEnableTrial", samples, sampleRate, WriteRegenerationMode.DoNotAllowRegeneration);
                if (enable != null)
                {
                    enable.Stream.Timeout = 2000;
                    enable.Control(TaskAction.Verify);
                    enableWriter = new DigitalSingleChannelWriter(enable.Stream);
                }
                writer = new AnalogMultiChannelWriter(task.Stream);
                clocked = task;
                enableClocked = enable;
            }
            catch
            {
                enableWriter = null;
                enable?.Dispose();
                task.Dispose();
                throw;
            }
        }

        public void Write(double[,] samples)
        {
            ZapitDeviceChecks.Range(samples);
            if (clocked == null || writer == null) throw new InvalidOperationException("No streamed Zapit task to write to.");
            // The enable line's samples first: it generates only on the AO's clock, so it never runs out before the AO's.
            enableWriter?.WriteMultiSamplePort(false, ZapitDeviceChecks.LaserEnablePort(samples, LaserEnableAboveVolts));
            writer.WriteMultiSample(false, ZapitDeviceChecks.WithHeld(samples));
        }

        public void StartClocked()
        {
            if (clocked == null) throw new InvalidOperationException("No Zapit clocked task to start.");
            enableClocked?.Start();
            clocked.Start();
        }

        NiTask TrialTask(long samples, double sampleRate, string triggerTerminal)
        {
            var task = AnalogOutputTask("ZapitTrial");
            try
            {
                task.Timing.ConfigureSampleClock("", sampleRate, SampleClockActiveEdge.Rising, SampleQuantityMode.FiniteSamples, checked((int)samples));
                if (!string.IsNullOrEmpty(triggerTerminal))
                {
                    task.Triggers.StartTrigger.ConfigureDigitalEdgeTrigger(triggerTerminal, DigitalEdgeStartTriggerEdge.Rising);
                    // The trigger is a level held about 1 s (DO3 high for the trial), so a 100 us filter rejects EMI spikes
                    // (about 10 ns on one rig's PFI0) without missing a trigger. It delays the recognised edge by about its width.
                    // The minimum pulse width must be set before the filter is enabled, or DAQmx refuses the enable.
                    try
                    {
                        task.Triggers.StartTrigger.DigitalEdge.DigitalFilterMinimumPulseWidth = ZapitDaq.TriggerFilterSeconds;
                        task.Triggers.StartTrigger.DigitalEdge.DigitalFilterEnable = true;
                    }
                    catch (DaqException e)
                    {
                        throw new InvalidOperationException($"The NI device refused the digital filter on the Zapit trigger {triggerTerminal} " +
                            $"(lib-coen-rigs' fixed ZapitDaq.TriggerFilterSeconds, {ZapitDaq.TriggerFilterSeconds} s): this card or line cannot filter its start trigger. {e.Message}", e);
                    }
                }
                return task;
            }
            catch
            {
                task.Dispose();
                throw;
            }
        }

        public long SamplesGenerated => clocked?.Stream.TotalSamplesGeneratedPerChannel ?? 0;

        public long OnboardSamples => clocked?.Stream.Buffer.OutputOnBoardBufferSize ?? 0;

        public bool HasClockedTask => clocked != null;

        public bool IsDone => clocked?.IsDone ?? true;

        // The enable task stops with the AO's clock, holding its last sample, which every write ends low on; the zero after
        // a stop writes it low again.
        public void StopClocked()
        {
            if (clocked == null) return;
            try { clocked.Stop(); }
            finally
            {
                clocked.Dispose();
                clocked = null;
                writer = null;
                var enable = enableClocked;
                enableClocked = null;
                enableWriter = null;
                if (enable != null)
                {
                    try { enable.Stop(); }
                    catch (DaqException) { }   // a failed generation is the AO's, reported by its Stop above
                    finally { enable.Dispose(); }
                }
            }
        }

        public double[] Staircase(double[,] samples, double sampleRate)
        {
            ZapitDeviceChecks.Range(samples);
            if (clocked != null) throw ZapitDeviceChecks.Reserved();
            int count = samples.GetLength(1);
            using var input = new NiTask("ZapitPhotodiode");
            using var output = AnalogOutputTask("ZapitStaircase");
            using var enable = EnableClockedTask("ZapitLaserEnableStaircase", count, sampleRate, WriteRegenerationMode.AllowRegeneration);
            var terminal = wiring.PhotodiodeTerminalConfiguration switch
            {
                ZapitInputTerminal.Nrse => AITerminalConfiguration.Nrse,
                ZapitInputTerminal.Differential => AITerminalConfiguration.Differential,
                _ => AITerminalConfiguration.Rse,
            };
            input.AIChannels.CreateVoltageChannel(wiring.Photodiode, "", terminal, -ZapitBank.RangeVolts, ZapitBank.RangeVolts, AIVoltageUnits.Volts);
            input.Timing.ConfigureSampleClock(wiring.AnalogOutputClock, sampleRate, SampleClockActiveEdge.Rising, SampleQuantityMode.FiniteSamples, count);
            output.Timing.ConfigureSampleClock("", sampleRate, SampleClockActiveEdge.Rising, SampleQuantityMode.FiniteSamples, count);
            new AnalogMultiChannelWriter(output.Stream).WriteMultiSample(false, ZapitDeviceChecks.WithHeld(samples));
            input.Stream.Timeout = (int)(count / sampleRate * 1000) + 10000;
            if (enable != null)
            {
                new DigitalSingleChannelWriter(enable.Stream).WriteMultiSamplePort(false, ZapitDeviceChecks.LaserEnablePort(samples, LaserEnableAboveVolts));
                enable.Start();
            }
            input.Start();
            output.Start();
            var read = new AnalogSingleChannelReader(input.Stream).ReadMultiSample(count);
            output.WaitUntilDone(10000);
            return read;
        }

        public void Dispose() => StopClocked();
    }


    /// <summary>
    /// The simulated twin of the NI DAQ: keeps state only, with NI's refusals. A finite task generates at its rate on
    /// <see cref="Clock"/> from its trigger, which comes at its start when <see cref="AutoTrigger"/> is set and otherwise
    /// from <see cref="Trigger"/>. A streamed task (<see cref="CreateFinite"/>) does not regenerate, as NI's: a generation
    /// that catches up with the samples written stops there with an error (reported by <see cref="IsDone"/>, a write, or
    /// <see cref="StopClocked"/>), the lines holding the last sample generated (<see cref="Outputs"/>); a write after the
    /// start ending more than <see cref="WriteAheadLimitSamples"/> past the generation is refused, where NI's would block.
    /// </summary>
    public sealed class SimulatedZapitDevice : IZapitDevice
    {
        readonly object sync = new object();   // ZapitDaq calls from its threads, a test triggers and waits from its own
        readonly Stopwatch stopwatch = Stopwatch.StartNew();
        double rate;
        double? triggeredAt;
        bool started, streamed, underflowReported;
        long total, written;
        double lastWrite;   // host ms
        const double QuietMs = 30;
        long? underflowAt;
        double[] held = new double[3];   // the lines when no clocked task generates
        bool heldEnable;   // the laser-enable line when no clocked task generates

        /// <summary>The simulated time, in seconds; the host's stopwatch unless a test sets it.</summary>
        public Func<double> Clock { get; set; }

        /// <summary>Whether a started task triggers at once (a desk run with no Harp line); tests clear it and call <see cref="Trigger"/>.</summary>
        public bool AutoTrigger { get; set; } = true;

        /// <summary>The photodiode volts for a laser control volts.</summary>
        public Func<double, double> Photodiode { get; set; } = volts => 0.5 * volts;

        /// <summary>Every on-demand write, oldest first.</summary>
        public List<double[]> OnDemandWrites { get; } = new List<double[]>();

        /// <summary>Whether a laser-enable line is wired, as NI's <see cref="ZapitWiring.LaserEnable"/>: without one the twin
        /// keeps no enable state (<see cref="LaserEnable"/> and <see cref="LastEnableBuffer"/> null).</summary>
        public bool LaserEnableWired { get; set; }

        /// <inheritdoc/>
        public double LaserEnableAboveVolts { get; set; }

        /// <summary>The laser-enable line at each on-demand write, oldest first (none with no line wired).</summary>
        public List<bool> OnDemandEnables { get; } = new List<bool>();

        /// <summary>The last clocked task's laser-enable samples, one per AO sample of <see cref="LastBuffer"/> (null with no line wired).</summary>
        public bool[]? LastEnableBuffer { get; private set; }

        /// <summary>What the laser-enable line holds now, as <see cref="Outputs"/> (null with no line wired).</summary>
        public bool? LaserEnable
        {
            get
            {
                lock (sync)
                {
                    if (!LaserEnableWired) return null;
                    var generated = Generated();
                    return HasClockedTask && generated > 0 ? LastEnableBuffer![generated - 1] : heldEnable;
                }
            }
        }

        /// <summary>How many clocked tasks an on-demand write deleted.</summary>
        public int ClockedTasksDeleted { get; private set; }

        /// <summary>The last clocked task's samples: all of an armed one, a streamed one's as written (unwritten ones 0).</summary>
        public double[,]? LastBuffer { get; private set; }

        /// <summary>The samples the last clocked task had generated when it was stopped.</summary>
        public long LastSamplesGenerated { get; private set; }

        /// <summary>The samples per channel the clocked task holds (written, for a streamed one).</summary>
        public long SamplesWritten { get { lock (sync) return HasClockedTask ? written : 0; } }

        /// <summary>The onboard FIFO's samples per channel, as NI's: 0 with no clocked task (whatever is set); 0 by default.</summary>
        public long OnboardSamples
        {
            get { return HasClockedTask ? onboardSamples : 0; }
            set { onboardSamples = value; }
        }

        long onboardSamples;

        /// <summary>The most samples a write after the start may end past the generation (0, the default: no limit); NI's
        /// write blocks beyond about the onboard FIFO and the USB transfers in flight (about 8000 on a USB-6453).</summary>
        public long WriteAheadLimitSamples { get; set; }

        /// <summary>The most samples one write held once its streamed task had started.</summary>
        public int LargestStartedWrite { get; private set; }

        /// <summary>The highest laser volts any streamed write ended on: the sample a DAQ that ran out of samples there would hold.</summary>
        public double MaxLaserAtWriteEnd { get; private set; }

        /// <summary>The sample the lines held when a streamed task last ran out of samples (null before any did).</summary>
        public double[]? HeldAtUnderflow { get; private set; }

        /// <summary>How many streamed tasks ran out of samples.</summary>
        public int Underflows { get; private set; }

        /// <summary>How far short of the samples written <see cref="SamplesGenerated"/> stays once a streamed task has run out
        /// of samples (0 by default): on a USB-6453 NI's count once stayed short of a cut trial's end (26 Nov 2026; forced
        /// underflows read about 52 past the samples written), so only <see cref="IsDone"/>, a write
        /// or the stop reported the end.</summary>
        public long UnderflowCountShortSamples { get; set; }

        /// <summary>What the three lines hold now: the clocked task's last sample generated, held once it stops, or the last on-demand write.</summary>
        public double[] Outputs
        {
            get
            {
                lock (sync)
                {
                    var generated = Generated();
                    return HasClockedTask && generated > 0 ? Column(generated - 1) : (double[])held.Clone();
                }
            }
        }

        /// <summary>The last clocked task's trigger terminal.</summary>
        public string? LastTriggerTerminal { get; private set; }

        /// <summary>A new twin on the host's stopwatch.</summary>
        public SimulatedZapitDevice() => Clock = () => stopwatch.Elapsed.TotalSeconds;

        /// <summary>The trigger's rising edge.</summary>
        public void Trigger()
        {
            lock (sync)
                if (HasClockedTask && started && triggeredAt == null) triggeredAt = Clock();
        }

        /// <summary>Waits until a streamed task holds <paramref name="aheadSamples"/> past its generation (or all its samples),
        /// or is not generating, or its writer has written nothing for 30 ms with samples still to generate (its stream ends
        /// there): a test moving <see cref="Clock"/> by steps lets ZapitDaq's feeder keep up, as the host's clock does. False
        /// when <paramref name="timeoutMs"/> passes first.</summary>
        public bool AwaitWritesAhead(long aheadSamples, int timeoutMs = 5000)
        {
            var watch = Stopwatch.StartNew();
            while (true)
            {
                lock (sync)
                {
                    if (!HasClockedTask || !streamed || triggeredAt == null) return true;
                    var generated = Generated();
                    if (underflowAt != null || written >= Math.Min(total, generated + aheadSamples)) return true;
                    // The writer stopped short of that with samples still to generate: its stream ends there (an early stop).
                    if (written > generated && watch.ElapsedMilliseconds > QuietMs && stopwatch.Elapsed.TotalMilliseconds - lastWrite > QuietMs) return true;
                }
                if (watch.ElapsedMilliseconds > timeoutMs) return false;
                Thread.Sleep(0);
            }
        }

        /// <inheritdoc/>
        public void WriteOnDemand(double[] volts)
        {
            ZapitDeviceChecks.Range(volts);
            lock (sync)
            {
                try
                {
                    if (HasClockedTask)
                    {
                        ClockedTasksDeleted++;
                        StopClocked();
                    }
                }
                finally
                {
                    held = (double[])volts.Clone();
                    OnDemandWrites.Add((double[])volts.Clone());
                    if (LaserEnableWired)
                    {
                        heldEnable = volts[2] > LaserEnableAboveVolts;
                        OnDemandEnables.Add(heldEnable);
                    }
                }
            }
        }

        /// <inheritdoc/>
        public void ArmFinite(double[,] samples, double sampleRate, string triggerTerminal)
        {
            ZapitDeviceChecks.Range(samples);
            lock (sync)
            {
                Create(samples.GetLength(1), sampleRate, triggerTerminal);
                LastBuffer = (double[,])samples.Clone();
                LastEnableBuffer = LaserEnableWired ? ZapitDeviceChecks.LaserEnabled(samples, LaserEnableAboveVolts) : null;
                written = total;
                StartClocked();
            }
        }

        /// <inheritdoc/>
        public void CreateFinite(long samples, double sampleRate, string triggerTerminal)
        {
            lock (sync)
            {
                if (samples < 1) throw new InvalidOperationException("A Zapit clocked task needs at least one sample.");
                Create(samples, sampleRate, triggerTerminal);
                LastBuffer = new double[3, samples];
                LastEnableBuffer = LaserEnableWired ? new bool[samples] : null;
                streamed = true;
            }
        }

        void Create(long samples, double sampleRate, string triggerTerminal)
        {
            if (HasClockedTask) throw ZapitDeviceChecks.Reserved();
            if (!(sampleRate > 0)) throw new InvalidOperationException("A Zapit clocked task needs a sample rate above 0.");
            rate = sampleRate;
            total = samples;
            written = 0;
            streamed = started = underflowReported = false;
            underflowAt = null;
            triggeredAt = null;
            LastTriggerTerminal = triggerTerminal;
            HasClockedTask = true;
        }

        /// <inheritdoc/>
        public void Write(double[,] samples)
        {
            ZapitDeviceChecks.Range(samples);
            lock (sync)
            {
                if (!HasClockedTask || !streamed) throw new InvalidOperationException("No streamed Zapit task to write to.");
                int count = samples.GetLength(1);
                if (triggeredAt != null)
                {
                    var generated = Generated();
                    if (underflowAt != null) throw ReportUnderflow();
                    if (WriteAheadLimitSamples > 0 && written + count - generated > WriteAheadLimitSamples)
                        throw new InvalidOperationException($"A Zapit write of {count} samples would end {written + count - generated} samples past the generation, beyond the twin's WriteAheadLimitSamples ({WriteAheadLimitSamples}): NI's write would block.");
                }
                if (written + count > total) throw new InvalidOperationException("A Zapit write runs past the end of the task's samples.");
                if (started) LargestStartedWrite = Math.Max(LargestStartedWrite, count);
                MaxLaserAtWriteEnd = Math.Max(MaxLaserAtWriteEnd, samples[2, count - 1]);
                var buffer = LastBuffer!;
                for (int channel = 0; channel < 3; channel++)
                    for (int i = 0; i < count; i++) buffer[channel, written + i] = samples[channel, i];
                if (LastEnableBuffer != null) ZapitDeviceChecks.LaserEnabled(samples, LaserEnableAboveVolts).CopyTo(LastEnableBuffer, written);
                written += count;
                lastWrite = stopwatch.Elapsed.TotalMilliseconds;
            }
        }

        /// <inheritdoc/>
        public void StartClocked()
        {
            lock (sync)
            {
                if (!HasClockedTask) throw new InvalidOperationException("No Zapit clocked task to start.");
                if (written == 0) throw new InvalidOperationException("A streamed Zapit task cannot start with no samples written.");
                started = true;
                triggeredAt = AutoTrigger ? Clock() : (double?)null;
            }
        }

        // The samples generated, noting an underflow: a streamed task stops where its samples run out.
        long Generated()
        {
            if (!HasClockedTask || triggeredAt == null) return 0;
            if (underflowAt != null) return Math.Max(0, underflowAt.Value - UnderflowCountShortSamples);
            var generated = Math.Min(total, (long)Math.Floor((Clock() - triggeredAt.Value) * rate + 1e-9));
            if (generated <= written) return generated;
            underflowAt = written;
            HeldAtUnderflow = written > 0 ? Column(written - 1) : new double[3];
            Underflows++;
            return written;
        }

        InvalidOperationException ReportUnderflow()
        {
            underflowReported = true;
            return new InvalidOperationException($"The twin's generation caught up with the {underflowAt} samples written of {total} and stopped, the lines holding the last sample (NI: the generation has stopped to prevent the regeneration of old samples).");
        }

        double[] Column(long i) => Enumerable.Range(0, 3).Select(c => LastBuffer![c, i]).ToArray();

        /// <inheritdoc/>
        public long SamplesGenerated { get { lock (sync) return Generated(); } }

        /// <inheritdoc/>
        public bool HasClockedTask { get; private set; }

        /// <inheritdoc/>
        public bool IsDone
        {
            get
            {
                lock (sync)
                {
                    if (!HasClockedTask) return true;
                    var generated = Generated();
                    if (underflowAt != null) throw ReportUnderflow();
                    return generated >= total;
                }
            }
        }

        /// <inheritdoc/>
        public void StopClocked()
        {
            lock (sync)
            {
                if (!HasClockedTask) return;
                var generated = Generated();
                LastSamplesGenerated = generated;
                if (generated > 0)   // NI's lines hold the last sample
                {
                    held = Column(generated - 1);
                    if (LastEnableBuffer != null) heldEnable = LastEnableBuffer[generated - 1];
                }
                HasClockedTask = false;
                triggeredAt = null;
                if (underflowAt != null && !underflowReported) throw ReportUnderflow();   // NI's Stop reports the error
            }
        }

        /// <inheritdoc/>
        public double[] Staircase(double[,] samples, double sampleRate)
        {
            ZapitDeviceChecks.Range(samples);
            if (HasClockedTask) throw ZapitDeviceChecks.Reserved();
            return Enumerable.Range(0, samples.GetLength(1)).Select(i => Photodiode(samples[2, i])).ToArray();
        }

        /// <inheritdoc/>
        public void Dispose() => StopClocked();
    }
}
