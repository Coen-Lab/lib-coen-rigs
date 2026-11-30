using OpenRigs.Devices;
using OpenRigs.Devices.Rigs;
using OpenRigs.Devices.Zapit;
using OpenRigs.Opto.ZapitBonsai;
using OpenRigs.Opto.ZapitMatlab;
using OpenRigs.Trials;
using OpenRigs.Zapit;
using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenRigs.Opto
{
    /// <summary>What an opto system's laser leaves after its end, from its bank or conditions file: the longest scan cycle
    /// (Zapit-Bonsai's whole cycles; 0 for MATLAB Zapit) and the longest ramp-down. open_rigs.rigs.opto BankTiming is the same.</summary>
    public sealed class BankTiming
    {
        /// <summary>A timing of <paramref name="scanCycleSeconds"/> and <paramref name="rampDownSeconds"/>, each finite and 0 or more.</summary>
        public BankTiming(double scanCycleSeconds, double rampDownSeconds)
        {
            if (!(scanCycleSeconds >= 0) || double.IsInfinity(scanCycleSeconds) || !(rampDownSeconds >= 0) || double.IsInfinity(rampDownSeconds))
            {
                throw new ArgumentException(string.Format("BankTiming: a scan cycle of {0} s and a ramp-down of {1} s; each must be a finite number from 0.", scanCycleSeconds, rampDownSeconds));
            }
            ScanCycleSeconds = scanCycleSeconds;
            RampDownSeconds = rampDownSeconds;
        }

        /// <summary>Gets the longest scan cycle, in seconds.</summary>
        public double ScanCycleSeconds { get; private set; }

        /// <summary>Gets the longest ramp-down, in seconds.</summary>
        public double RampDownSeconds { get; private set; }

        /// <summary>A Zapit-Bonsai bank's: its longest scan cycle and ZapitBank.LongestRampSeconds (ZapitDaqTrial.FreeAfterLaserSeconds less its margin).</summary>
        public static BankTiming Of(ZapitBank bank)
        {
            if (bank == null) throw new ArgumentNullException("bank");
            double cycle = 0;
            foreach (var condition in bank.Conditions) cycle = Math.Max(cycle, condition.ScanCycle.Length / bank.SampleRate);
            return new BankTiming(cycle, bank.LongestRampSeconds);
        }

        /// <summary>A MATLAB Zapit conditions file's: no scan cycle, its MaxRampDownSeconds.</summary>
        public static BankTiming Of(ZapitConditionsFile file)
        {
            if (file == null) throw new ArgumentNullException("file");
            return new BankTiming(0, file.MaxRampDownSeconds);
        }
    }

    /// <summary>The laser limit at Go (OptoExperiment.Limit; open_rigs.rigs.opto laser_limit, the same rule).</summary>
    public sealed class LaserLimit
    {
        internal LaserLimit(double laserSeconds, double limitSeconds, bool ok, string problem)
        {
            LaserSeconds = laserSeconds;
            LimitSeconds = limitSeconds;
            Ok = ok;
            Problem = problem ?? "";
        }

        /// <summary>Gets the longest laser from the trigger over the weighted combinations, in seconds (Outcome: the derived cap).</summary>
        public double LaserSeconds { get; private set; }

        /// <summary>Gets the most any laser may run across the weighted combinations, in seconds.</summary>
        public double LimitSeconds { get; private set; }

        /// <summary>Gets whether every laser fits.</summary>
        public bool Ok { get; private set; }

        /// <summary>Gets why not, or "".</summary>
        public string Problem { get; private set; }
    }

    /// <summary>
    /// A conditioned task's optogenetics for one experiment, checked at Go: the device the task file chose against the rig and
    /// what opened at launch, the lead, the laser's end, its limits against the device's arm time and what it leaves after a
    /// laser (one rule for every device, open_rigs.rigs.opto the same), the trigger line's hold against the rig's pulse width,
    /// the laser timing the trial loop runs, and each trial's draw of a condition.
    /// </summary>
    public sealed class OptoExperiment
    {
        /// <summary>The outcome cap past the longest trigger to response window's close, in seconds (open_rigs.rigs.opto LASER_CAP_MARGIN_SECONDS).</summary>
        public const double LaserCapMarginSeconds = 0.25;

        /// <summary>The lead's step, in seconds: laserToStimulusSeconds is whole steps (LEAD_STEP_SECONDS).</summary>
        public const double LeadStepSeconds = 0.05;

        /// <summary>The furthest the trigger may come before stimulus onset, in seconds (MAX_LEAD_SECONDS).</summary>
        public const double MaxLeadSeconds = 0.2;

        /// <summary>The furthest after stimulus onset the trigger may come without a response window, in seconds (UNLIMITED_WINDOW_TRIGGER_AFTER_SECONDS).</summary>
        public const double UnlimitedWindowTriggerAfterSeconds = 2.0;

        /// <summary>How much longer than the task's longest trial and its ramp-down the ZapitTrigger line's pulse width is, in seconds (TRIGGER_PULSE_MARGIN_SECONDS).</summary>
        public const double TriggerPulseMarginSeconds = 1.0;

        /// <summary>The refusal of Zapit-Bonsai on a rig whose rig.yml has no Zapit-Bonsai fields.</summary>
        public const string NoNativeZapit = "optogenetics.device is zapitBonsai, but this rig's rig.yml has no Zapit-Bonsai fields (zapit.device, its lines and the rest), so the workflow has no ZapitDaq: choose zapitMatlab, or fill in rig.yml's zapit block";

        /// <summary>The refusal of Zapit-Bonsai when the task file at launch chose another device, so ZapitDaq stayed closed.</summary>
        public const string ZapitDaqClosedAtLaunch = "optogenetics.device is zapitBonsai, but it was not zapitBonsai in the task file when the workflow was launched, so ZapitDaq, the Zapit camera and the setup phase stayed closed: launch again with zapitBonsai";

        /// <summary>The refusal of Zapit-MATLAB when the task file at launch chose Zapit-Bonsai, so ZapitDaq holds the NI card and camera.</summary>
        public const string ZapitDaqOpenForMatlab = "optogenetics.device is zapitMatlab, but it was zapitBonsai in the task file when the workflow was launched, so the workflow opened ZapitDaq, which holds the NI card and the camera MATLAB Zapit needs: launch again with zapitMatlab, or choose zapitBonsai";

        readonly ZapitBank bank;
        readonly ZapitConditionsFile conditionsFile;

        OptoExperiment(OptoDevice device, IList<string> problems, LaserTiming laser, BankTiming timing, double laserCapSeconds, int triggerPulseWidthMs, ZapitBank bank, ZapitConditionsFile conditionsFile)
        {
            Device = device;
            TriggerPulseWidthMs = triggerPulseWidthMs;
            Problems = problems;
            Laser = laser;
            Timing = timing;
            LaserCapSeconds = laserCapSeconds;
            Warning = "";
            this.bank = bank;
            this.conditionsFile = conditionsFile;
        }

        /// <summary>Gets every problem, each named by its condition; empty when the experiment can run.</summary>
        public IList<string> Problems { get; private set; }

        /// <summary>Gets what Go lets through but the person should know, or "".</summary>
        public string Warning { get; private set; }

        /// <summary>Gets whether the experiment has a device.</summary>
        public bool On { get { return Device != OptoDevice.None; } }

        /// <summary>Gets the experiment's device.</summary>
        public OptoDevice Device { get; private set; }

        /// <summary>Gets the laser timing the loop runs; null with no device or with problems.</summary>
        public LaserTiming Laser { get; private set; }

        /// <summary>Gets the device's bank timing; null with no device, or when the bank or conditions file could not be had.</summary>
        public BankTiming Timing { get; private set; }

        /// <summary>Gets the laser's cap from the trigger, in seconds: Outcome's derived cap, StimulusOff's longest laserDurationSeconds; infinity under Duration or with no device.
        /// Under StimulusOff each trial's own laserDurationSeconds caps it when shorter (LaserTiming.CapOf), which is the cap Limit holds
        /// each combination to: so a StimulusOff task's trials must be IOptoDurationTrial, as a Duration task's must.</summary>
        public double LaserCapSeconds { get; private set; }

        /// <summary>Gets the ZapitTrigger line's pulse width the workflow writes at Go, in ms (OptoTrials' ZapitTriggerPulseWidth): the
        /// task's longest trial (<see cref="TrialBufferSeconds"/>) and the ramp-down the line is held past the laser, at most ZapitBank.LongestTrialSeconds, plus TriggerPulseMarginSeconds,
        /// rounded up, so the board ends the line if the workflow dies; for every device, since each raises the line at its trigger
        /// (MATLAB Zapit without hardware triggering too, for its masking light); 0 with no device, which never raises it, or with problems.</summary>
        public int TriggerPulseWidthMs { get; private set; }

        /// <summary>
        /// The experiment of <paramref name="task"/> (the task file's own values) and its built <paramref name="conditions"/> (every
        /// combination; the weighted ones give the across-combination rules) on <paramref name="rig"/>, with the Zapit bank loaded
        /// at Go (<paramref name="bank"/>, null for none), whether ZapitDaq opened at launch, and MATLAB Zapit's conditions file read by
        /// <paramref name="readConditions"/> (null: ZapitConditions.Check). The trigger line's pulse width is derived
        /// (<see cref="TriggerPulseWidthMs"/>), never rig.yml's. Never throws for a task's problem: see Problems.
        /// </summary>
        public static OptoExperiment Create<TTask>(TTask task, IList<BuiltTrialCondition<TTask>> conditions, LabRig rig, ZapitBank bank,
            bool zapitDaqOpen, Func<string, ZapitConditionsFile> readConditions) where TTask : IOptoTask
        {
            if (task == null) throw new ArgumentNullException("task");
            if (conditions == null) throw new ArgumentNullException("conditions");
            var opto = task.Optogenetics;
            if (opto == null) throw new ArgumentException("The task has no optogenetics block.", "task");
            var device = opto.Device;
            var problems = new List<string>();
            var all = Combinations(conditions, false);
            var weighted = Combinations(conditions, true);
            foreach (var c in all) LeadProblems(problems, c.Item1, c.Item2.Optogenetics.LaserToStimulusSeconds, c.Item2, device);
            if (device == OptoDevice.None) return new OptoExperiment(device, Distinct(problems), null, null, double.PositiveInfinity, 0, null, null);

            var zapit = rig == null ? null : rig.Zapit;
            var hardwareTriggered = device == OptoDevice.ZapitBonsai || (zapit != null && zapit.HardwareTriggered);
            if (device == OptoDevice.ZapitBonsai && !zapitDaqOpen) problems.Add(zapit == null || zapit.Device == null ? NoNativeZapit : ZapitDaqClosedAtLaunch);
            if (device == OptoDevice.ZapitMatlab && zapitDaqOpen) problems.Add(ZapitDaqOpenForMatlab);
            if (!(opto.LaserPowerMw > 0)) problems.Add("optogenetics.laserPowerMw must be a power in mW above 0 with a device");
            if (string.IsNullOrWhiteSpace(opto.ZapitConditionsPath)) problems.Add("optogenetics.zapitConditionsPath must name the Zapit conditions file with a device");
            var end = opto.LaserEnd;
            foreach (var c in all) EndProblems(problems, c.Item1, c.Item2, end);
            var cap = end == LaserEndMode.Outcome ? OutcomeCapSeconds(weighted.Select(c => c.Item2)) : null;

            BankTiming timing = null;
            ZapitConditionsFile file = null;
            var pulseWidthMs = 0;
            if (device == OptoDevice.ZapitBonsai)
            {
                if (bank == null) problems.Add("optogenetics.device is zapitBonsai, but no Zapit bank was loaded before Go: run Zapit's setup (scanner, sample, bank), or choose another device");
                else timing = BankTiming.Of(bank);
            }
            else if (!string.IsNullOrWhiteSpace(opto.ZapitConditionsPath))
            {
                try
                {
                    file = readConditions != null ? readConditions(opto.ZapitConditionsPath) : ZapitConditions.Check(opto.ZapitConditionsPath);
                    timing = BankTiming.Of(file);
                }
                catch (Exception e)
                {
                    problems.Add(e.Message.TrimEnd('.'));
                }
            }
            if (timing != null)
            {
                var armLead = ArmLeadSeconds(device);
                foreach (var c in all)
                {
                    var p = c.Item2;
                    var holdMax = p.ItiMinSeconds - p.Optogenetics.LaserToStimulusSeconds - armLead;
                    if (timing.RampDownSeconds > holdMax + 1e-9)
                    {
                        problems.Add(c.Item1 + string.Format("the Zapit ramp-down ({0} s) must be at most {1} s (itiMinSeconds - laserToStimulusSeconds - the {2} s arm lead): the trigger line is held that long past the laser's end and the next trial is armed once it falls",
                            timing.RampDownSeconds, holdMax, armLead));
                    }
                }
                var limit = Limit(conditions, device, end, timing);
                if (!limit.Ok) problems.Add(limit.Problem);
                var longest = LongestLaserSeconds(weighted.Select(c => c.Item2), end);
                if (hardwareTriggered && longest + timing.RampDownSeconds > ZapitBank.LongestTrialSeconds + 1e-9)
                {
                    problems.Add(string.Format("the laser ({0} s) with its {1} s ramp-down is longer than ZapitBank.LongestTrialSeconds ({2} s), the longest Zapit trial", longest, timing.RampDownSeconds, ZapitBank.LongestTrialSeconds));
                }
                // Every device raises the line at each trigger (MATLAB Zapit without hardware triggering too, its masking light), so
                // every device writes the width.
                pulseWidthMs = PulseWidthMs(TrialBufferSeconds(weighted.Select(c => c.Item2), device, timing) + timing.RampDownSeconds);
                if (pulseWidthMs > OpenRigs.Devices.PulseLines.MaxPulseWidthMs)
                {
                    problems.Add(string.Format("the ZapitTrigger line's pulse width, the task's longest trial and its {0} s ramp-down plus {1} s, is {2} ms, more than the {3} ms a Behavior board's pulse can be",
                        timing.RampDownSeconds, TriggerPulseMarginSeconds, pulseWidthMs, OpenRigs.Devices.PulseLines.MaxPulseWidthMs));
                }
            }

            var laserCap = end == LaserEndMode.Outcome ? (cap ?? double.PositiveInfinity)
                : end == LaserEndMode.StimulusOff ? LongestLaserSeconds(weighted.Select(c => c.Item2), end) : double.PositiveInfinity;
            LaserTiming laser = null;
            problems = Distinct(problems);
            if (problems.Count == 0)
            {
                if (device == OptoDevice.ZapitBonsai)
                {
                    var hold = ZapitBonsaiOptoSystem.BusyAfterEndSeconds(bank, true);
                    laser = end == LaserEndMode.Duration ? LaserTiming.ForDuration(bank.LongestRampSeconds)
                        : end == LaserEndMode.StimulusOff ? LaserTiming.UntilStimulusOff(hold, laserCap) : LaserTiming.UntilOutcome(hold, laserCap);
                }
                else
                {
                    var ramp = file.MaxRampDownSeconds;
                    laser = end == LaserEndMode.Duration ? LaserTiming.ForDuration(hardwareTriggered, ramp)
                        : end == LaserEndMode.StimulusOff ? LaserTiming.UntilStimulusOff(hardwareTriggered, ramp, laserCap) : LaserTiming.UntilOutcome(hardwareTriggered, ramp, laserCap);
                }
            }
            return new OptoExperiment(device, problems, laser, timing, laserCap, problems.Count == 0 ? pulseWidthMs : 0, bank, file);
        }

        /// <summary>The task's longest trial from its trigger, in seconds (open_rigs.rigs.opto zapit_trial_seconds, the same rule): the
        /// shortest lead plus trial end, plus the shortest interval less the lead, over these combinations, less the ramp-down and the
        /// device's arm lead; 0 when none is left, and at most ZapitBank.LongestTrialSeconds, the longest Zapit trial.</summary>
        public static double TrialBufferSeconds(IEnumerable<IOptoTask> combinations, OptoDevice device, BankTiming timing)
        {
            var list = combinations.ToList();
            if (list.Count == 0) return 0;
            var gap = list.Min(t => t.Optogenetics.LaserToStimulusSeconds + TrialEndSeconds(t)) + list.Min(t => t.ItiMinSeconds - t.Optogenetics.LaserToStimulusSeconds);
            return Math.Min(Math.Max(gap - timing.RampDownSeconds - ArmLeadSeconds(device), 0), ZapitBank.LongestTrialSeconds);
        }

        /// <summary>The ZapitTrigger pulse width for the longest the line is held, in ms: <paramref name="trialBufferSeconds"/> (Create
        /// passes TrialBufferSeconds plus the ramp-down the line is held past the laser, so a longer ramp-down never shortens it), at
        /// most ZapitBank.LongestTrialSeconds, plus TriggerPulseMarginSeconds, rounded up (open_rigs.rigs.opto trigger_pulse_width_ms).</summary>
        public static int PulseWidthMs(double trialBufferSeconds)
        {
            return (int)Math.Ceiling((Math.Min(trialBufferSeconds, ZapitBank.LongestTrialSeconds) + TriggerPulseMarginSeconds) * 1000 - 1e-6);
        }

        /// <summary>
        /// One trial's draw by the device: a condition of the bank (Zapit-Bonsai, ZapitDaqTrial.Draw) or the conditions file
        /// (Zapit-MATLAB, ZapitTrial.Draw), its points, the laser on with laserOnProbability once trialsBeforeLaser trials are
        /// past, and the power (0 when off), from <paramref name="optogenetics"/>, the trial's combination's block. With no device:
        /// condition 0, no points, the laser off at 0 mW, and the random stream untouched.
        /// </summary>
        public void Draw(Random random, int trialNumber, IOptogenetics optogenetics, out int laserCondition, out string laserPointsMm, out bool laserOn, out double laserPowerMw)
        {
            if (Device == OptoDevice.None)
            {
                laserCondition = 0;
                laserPointsMm = "";
                laserOn = false;
                laserPowerMw = 0;
                return;
            }
            if (Problems.Count > 0) throw new InvalidOperationException("The experiment's optogenetics cannot be drawn from: " + string.Join("; ", Problems) + ".");
            var power = optogenetics.LaserPowerMw.HasValue ? optogenetics.LaserPowerMw.Value : 0;
            if (Device == OptoDevice.ZapitBonsai)
            {
                ZapitDaqTrial.Draw(random, trialNumber, bank, optogenetics.TrialsBeforeLaser, optogenetics.LaserOnProbability, power, out laserCondition, out laserPointsMm, out laserOn, out laserPowerMw);
            }
            else
            {
                ZapitTrial.Draw(random, trialNumber, conditionsFile, optogenetics.TrialsBeforeLaser, optogenetics.LaserOnProbability, power, out laserCondition, out laserPointsMm, out laserOn, out laserPowerMw);
            }
        }

        /// <summary>
        /// The laser limit, one rule for every device (open_rigs.rigs.opto laser_limit): each combination's laser (its
        /// laserDurationSeconds; under Outcome the derived cap) within its own trial end plus itiMinSeconds less the device's
        /// overhead (<see cref="OverheadSeconds"/>), and the longest weighted one within the shortest lead plus trial end plus the
        /// shortest interval less the lead, over the weighted combinations, less that overhead (LimitSeconds, whichever rule refuses).
        /// </summary>
        public static LaserLimit Limit<TTask>(IList<BuiltTrialCondition<TTask>> conditions, OptoDevice device, LaserEndMode end, BankTiming timing) where TTask : IOptoTask
        {
            if (device == OptoDevice.None) return new LaserLimit(0, double.PositiveInfinity, true, "");
            var all = Combinations(conditions, false);
            var weighted = Combinations(conditions, true).Select(c => c.Item2).ToList();
            if (weighted.Count == 0) return new LaserLimit(0, double.PositiveInfinity, true, "");
            double? cap = end == LaserEndMode.Outcome ? OutcomeCapSeconds(weighted) : null;
            if (end == LaserEndMode.Outcome && cap == null)
            {
                return new LaserLimit(double.NaN, double.NaN, false, "optogenetics.laserEnd outcome needs trialStructure.responseWindowSeconds in every combination: the laser's cap is derived from it");
            }
            var overhead = OverheadSeconds(device, end, timing);
            Func<IOptoTask, double> laserOf = t => cap.HasValue ? cap.Value : (t.Optogenetics.LaserDurationSeconds ?? 0);
            var words = OverheadWords(device, end, timing);
            var across = weighted.Min(t => t.Optogenetics.LaserToStimulusSeconds + TrialEndSeconds(t)) + weighted.Min(t => t.ItiMinSeconds - t.Optogenetics.LaserToStimulusSeconds) - overhead;
            var longest = weighted.Max(laserOf);
            foreach (var c in all)
            {
                var own = TrialEndSeconds(c.Item2) + c.Item2.ItiMinSeconds - overhead;
                var seconds = laserOf(c.Item2);
                if (seconds > own + 1e-9)
                {
                    return new LaserLimit(longest, across, false, c.Item1 + string.Format("{0} ({1} s) must be at most {2} s (stimulusToResponseWindowSeconds + responseWindowSeconds + itiMinSeconds - {3}), so {4} can be armed for the next trial in time",
                        LaserName(end), seconds, own, words, Who(device)));
                }
            }
            if (longest > across + 1e-9)
            {
                return new LaserLimit(longest, across, false, string.Format("{0} ({1} s) must be at most {2} s across the combinations: the shortest lead plus stimulus to trial end, plus the shortest interval less the lead, less {3}",
                    LaserName(end), longest, across, words));
            }
            return new LaserLimit(longest, across, true, "");
        }

        /// <summary>What a device needs after a laser's end before the next trigger, in seconds (OptoLimits.OverheadSeconds;
        /// open_rigs.rigs.opto overhead_seconds): Zapit-Bonsai a scan cycle, the ramp-down, ZapitDaqTrial.FreeMarginSeconds, with
        /// an early stop (StimulusOff, Outcome) ZapitDaq.EarlyStopLeadSeconds, and ZapitDaqTrial.ArmSeconds; Zapit-MATLAB the
        /// ramp-down, ZapitTrial.ReplyMarginSeconds and with an early stop ZapitMatlabOptoSystem.StopReplyMarginSeconds; none 0.</summary>
        public static double OverheadSeconds(OptoDevice device, LaserEndMode end, BankTiming timing)
        {
            var early = end != LaserEndMode.Duration;
            switch (device)
            {
                case OptoDevice.ZapitBonsai:
                    return ZapitBonsaiOptoSystem.Limits(timing.ScanCycleSeconds + timing.RampDownSeconds + ZapitDaqTrial.FreeMarginSeconds + (early ? OpenRigs.Zapit.ZapitDaq.EarlyStopLeadSeconds : 0)).OverheadSeconds;
                case OptoDevice.ZapitMatlab:
                    return ZapitMatlabOptoSystem.Limits(timing.RampDownSeconds + (early ? ZapitMatlabOptoSystem.StopReplyMarginSeconds : 0)).OverheadSeconds;
                default:
                    return 0;
            }
        }

        /// <summary>The longest laser of these combinations from the trigger, in seconds: under Outcome the derived cap (0 with no window), else the longest laserDurationSeconds.</summary>
        public static double LongestLaserSeconds(IEnumerable<IOptoTask> combinations, LaserEndMode end)
        {
            var list = combinations.ToList();
            if (list.Count == 0) return 0;
            if (end == LaserEndMode.Outcome) return OutcomeCapSeconds(list) ?? 0;
            return list.Max(t => t.Optogenetics.LaserDurationSeconds ?? 0);
        }

        /// <summary>The outcome cap from the trigger, in seconds: the longest stimulusToResponseWindowSeconds + responseWindowSeconds +
        /// laserToStimulusSeconds of these combinations plus LaserCapMarginSeconds; null when one has no response window (open_rigs.rigs.opto outcome_cap_seconds).</summary>
        public static double? OutcomeCapSeconds(IEnumerable<IOptoTask> combinations)
        {
            double? cap = null;
            foreach (var t in combinations)
            {
                if (!t.ResponseWindowSeconds.HasValue) return null;
                var seconds = t.StimulusToResponseWindowSeconds + t.ResponseWindowSeconds.Value + t.Optogenetics.LaserToStimulusSeconds;
                cap = cap.HasValue ? Math.Max(cap.Value, seconds) : seconds;
            }
            return cap.HasValue ? cap.Value + LaserCapMarginSeconds : (double?)null;
        }

        /// <summary>From stimulus onset to a combination's trial end, in seconds: stimulusToResponseWindowSeconds + responseWindowSeconds (0 without).</summary>
        public static double TrialEndSeconds(IOptoTask task)
        {
            return task.StimulusToResponseWindowSeconds + (task.ResponseWindowSeconds ?? 0);
        }

        static double ArmLeadSeconds(OptoDevice device)
        {
            return device == OptoDevice.ZapitMatlab ? ZapitTrial.ReplyMarginSeconds : ZapitDaqTrial.ArmSeconds;
        }

        static string Who(OptoDevice device)
        {
            return device == OptoDevice.ZapitMatlab ? "MATLAB Zapit" : "Zapit";
        }

        static string LaserName(LaserEndMode end)
        {
            return end == LaserEndMode.Outcome ? "the laser's outcome cap (the longest trigger to response window's close plus 0.25 s)" : "optogenetics.laserDurationSeconds";
        }

        static string OverheadWords(OptoDevice device, LaserEndMode end, BankTiming timing)
        {
            var early = end != LaserEndMode.Duration;
            if (device == OptoDevice.ZapitMatlab)
            {
                return string.Format("the Zapit conditions file's {0} s ramp-down{1} and Zapit's {2} s reply margin", timing.RampDownSeconds,
                    early ? string.Format(", the {0} s stop reply margin", ZapitMatlabOptoSystem.StopReplyMarginSeconds) : "", ZapitTrial.ReplyMarginSeconds);
            }
            return string.Format("what a Zapit trial outlasts its laser (a {0} s scan cycle, the bank's {1} s ramp-down and a {2} s margin{3}) and Zapit's {4} s arm time",
                timing.ScanCycleSeconds, timing.RampDownSeconds, ZapitDaqTrial.FreeMarginSeconds,
                early ? string.Format(", plus ZapitDaq's {0} s early-stop lead", OpenRigs.Zapit.ZapitDaq.EarlyStopLeadSeconds) : "", ZapitDaqTrial.ArmSeconds);
        }

        // Each combination with where it is ("trialConditions[i] (type) with picks: "), all of them or the weighted ones.
        static List<Tuple<string, IOptoTask>> Combinations<TTask>(IList<BuiltTrialCondition<TTask>> conditions, bool weighted) where TTask : IOptoTask
        {
            return conditions.Where(c => !weighted || c.Weight > 0).SelectMany(c => c.Combinations.Select(m => Tuple.Create(
                c.Where + (string.IsNullOrEmpty(m.Picks) ? "" : " with " + m.Picks) + ": ", (IOptoTask)m.Task))).ToList();
        }

        // The lead, on every device and with none, so timing never reveals the laser: finite, whole steps, at most MaxLeadSeconds, the
        // device's arm lead inside the shortest interval, and the trigger no later than the response window's close.
        static void LeadProblems(List<string> problems, string where, double lead, IOptoTask task, OptoDevice device)
        {
            if (double.IsNaN(lead) || double.IsInfinity(lead))
            {
                problems.Add(where + "optogenetics.laserToStimulusSeconds must be a finite number");
                return;
            }
            var steps = lead / LeadStepSeconds;
            if (!(Math.Abs(steps - Math.Round(steps)) < 1e-6)) problems.Add(where + "optogenetics.laserToStimulusSeconds must be a whole number of 0.05 s steps");
            if (lead > MaxLeadSeconds + 1e-9) problems.Add(where + string.Format("optogenetics.laserToStimulusSeconds ({0} s) must be at most {1} s", lead, MaxLeadSeconds));
            var leadProblem = device == OptoDevice.ZapitMatlab ? ZapitTrial.LeadProblem(lead, task.ItiMinSeconds) : ZapitDaqTrial.LeadProblem(lead, task.ItiMinSeconds);
            if (leadProblem != null) problems.Add(where + leadProblem);
            var after = task.StimulusToResponseWindowSeconds + (task.ResponseWindowSeconds ?? UnlimitedWindowTriggerAfterSeconds);
            if (-lead > after + 1e-9)
            {
                problems.Add(where + string.Format("optogenetics.laserToStimulusSeconds ({0} s) puts the trigger more than {1} s after stimulus onset, past the {2}", lead, after,
                    task.ResponseWindowSeconds.HasValue ? "response window's close (stimulusToResponseWindowSeconds + responseWindowSeconds)" : "limit without responseWindowSeconds"));
            }
        }

        // The laser's end: a duration or cap above 0 unless outcome; outcome needs a response window; stimulusOff's own off after the
        // trigger and within the cap.
        static void EndProblems(List<string> problems, string where, IOptoTask task, LaserEndMode end)
        {
            var opto = task.Optogenetics;
            var duration = opto.LaserDurationSeconds;
            if (end != LaserEndMode.Outcome && !(duration > 0 && !double.IsInfinity(duration.Value)))
            {
                problems.Add(where + "optogenetics.laserDurationSeconds must be a finite number above 0 with optogenetics.laserEnd " + (end == LaserEndMode.Duration ? "duration" : "stimulusOff"));
            }
            if (end == LaserEndMode.Outcome && !task.ResponseWindowSeconds.HasValue)
            {
                problems.Add(where + "optogenetics.laserEnd outcome needs trialStructure.responseWindowSeconds: the laser's cap is derived from it");
            }
            var stimulus = task.StimulusDurationSeconds;
            if (end == LaserEndMode.StimulusOff && stimulus.HasValue && duration.HasValue)
            {
                var lead = opto.LaserToStimulusSeconds;
                if (-lead >= stimulus.Value - 1e-9)
                {
                    problems.Add(where + string.Format("optogenetics.laserToStimulusSeconds ({0} s) triggers the laser {1} s after stimulus onset, when the stimulus ({2} s) is already off: with optogenetics.laserEnd stimulusOff the laser would stop as it starts", lead, -lead, stimulus.Value));
                }
                else if (lead + stimulus.Value > duration.Value + 1e-9)
                {
                    problems.Add(where + string.Format("optogenetics.laserDurationSeconds ({0} s) is the laser's cap with optogenetics.laserEnd stimulusOff, but the stimulus goes off {1} s after the trigger (optogenetics.laserToStimulusSeconds {2} s + the stimulus's {3} s): the cap would end the laser before the stimulus off", duration.Value, lead + stimulus.Value, lead, stimulus.Value));
                }
            }
        }

        static List<string> Distinct(List<string> problems)
        {
            return problems.Distinct().ToList();
        }
    }
}
