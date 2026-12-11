using CoenRigs.Devices;
using System;

namespace CoenRigs.Trials
{
    /// <summary>The task file's optogenetics.device: which opto system runs the experiment's trials, or none.</summary>
    public enum OptoDevice
    {
        /// <summary>No optogenetics: no trial is armed and the trigger line never rises.</summary>
        None,
        /// <summary>Zapit-Bonsai: ZapitDaq (CoenRigs.Zapit) on the rig's NI card, through ZapitDaqOptoSystem.</summary>
        ZapitBonsai
    }

    /// <summary>The task file's optogenetics.laserEnd: when each trial's laser ends, as the task file words it. The loop's own
    /// enum is LaserTimingEnd (LaserTiming.End).</summary>
    public enum LaserEndMode
    {
        /// <summary>laserDurationSeconds after the trigger (LaserTiming.ForDuration).</summary>
        Duration,
        /// <summary>At the trial's stimulus off, at most laserDurationSeconds after the trigger (LaserTiming.UntilStimulusOff).</summary>
        StimulusOff,
        /// <summary>At the trial's outcome, at most the cap derived at Go (LaserTiming.UntilOutcome, OptoExperiment.LaserCapMarginSeconds).</summary>
        Outcome
    }

    /// <summary>A task file's choice read as one of these enums, whatever enum or string the task's generated class holds it as.</summary>
    public static class OptoChoices
    {
        /// <summary>The value as <typeparamref name="T"/>, by its name, case ignored; ArgumentException naming the value when it is none of T's.
        /// An <see cref="OptoDevice"/> of zapitMatlab, a record label that cannot run, throws <see cref="OptoTaskFile.ZapitMatlabRetired"/>.</summary>
        public static T Parse<T>(object value) where T : struct
        {
            var text = value == null ? "" : value.ToString();
            if (typeof(T) == typeof(OptoDevice) && string.Equals(text.Trim(), OptoTaskFile.ZapitMatlabRecord, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(OptoTaskFile.ZapitMatlabRetired);
            }
            try
            {
                return (T)Enum.Parse(typeof(T), text, true);
            }
            catch (ArgumentException)
            {
                throw new ArgumentException(string.Format("'{0}' is not one of {1}: {2}.", text, typeof(T).Name, string.Join(", ", Enum.GetNames(typeof(T)))));
            }
        }
    }

    /// <summary>Where the task file holds the device, as the launch-time switches read it (CoenRigs.Devices TaskFileSwitch's path=value form).</summary>
    public static class OptoTaskFile
    {
        /// <summary>The device's dotted path in the task file.</summary>
        public const string DevicePath = "taskParameters.optogenetics.device";

        /// <summary>ConnectForTaskZapitDaq's OpenedBy in ConnectOptoForTask: ZapitDaq, the Zapit camera and the setup phase open at launch only for this.</summary>
        public const string OpenedByZapitBonsai = DevicePath + "=zapitBonsai";

        /// <summary>The device a record of a MATLAB Zapit run holds (retired 2026): a record label, never a device, so no experiment runs with it.</summary>
        public const string ZapitMatlabRecord = "zapitMatlab";

        /// <summary>The stop for a task file whose device is <see cref="ZapitMatlabRecord"/>, at Start (RefuseRetiredOptoDevice) and at Go (OptoChoices.Parse).</summary>
        public const string ZapitMatlabRetired = "MATLAB Zapit is retired: set the device to zapitBonsai or none";

        /// <summary>Throws <see cref="ZapitMatlabRetired"/> when the task file at <paramref name="taskPath"/> records <see cref="ZapitMatlabRecord"/>.</summary>
        public static void RefuseRetired(string taskPath)
        {
            if (TaskFileSwitch.Read(taskPath, DevicePath + "=" + ZapitMatlabRecord)) throw new InvalidOperationException(ZapitMatlabRetired);
        }
    }

    /// <summary>A task file's optogenetics block, as every conditioned task's generated class gives it (a task's glue implements it).</summary>
    public interface IOptogenetics
    {
        /// <summary>Gets the opto system, or none.</summary>
        OptoDevice Device { get; }

        /// <summary>Gets the Zapit conditions file, required with a device.</summary>
        string ZapitConditionsPath { get; }

        /// <summary>Gets the power on a laser-on trial, in mW, required with a device.</summary>
        double? LaserPowerMw { get; }

        /// <summary>Gets the chance a trial after trialsBeforeLaser has the laser on.</summary>
        double LaserOnProbability { get; }

        /// <summary>Gets how long the trigger comes before stimulus onset, in seconds (negative: after it).</summary>
        double LaserToStimulusSeconds { get; }

        /// <summary>Gets how many trials at the start never have the laser on.</summary>
        int TrialsBeforeLaser { get; }

        /// <summary>Gets when the laser ends.</summary>
        LaserEndMode LaserEnd { get; }

        /// <summary>Gets the laser's duration (Duration) or cap (StimulusOff), in seconds; null under Outcome.</summary>
        double? LaserDurationSeconds { get; }
    }

    /// <summary>What the opto rules read from one combination of a conditioned task (a task's glue implements it on its parameters).
    /// A combination's trial end is StimulusToResponseWindowSeconds + ResponseWindowSeconds (0 without a window).</summary>
    public interface IOptoTask
    {
        /// <summary>Gets the optogenetics block.</summary>
        IOptogenetics Optogenetics { get; }

        /// <summary>Gets the shortest interval, in seconds.</summary>
        double ItiMinSeconds { get; }

        /// <summary>Gets the time from stimulus onset to the response window's opening, in seconds.</summary>
        double StimulusToResponseWindowSeconds { get; }

        /// <summary>Gets the response window, in seconds; null for none (no outcome cap).</summary>
        double? ResponseWindowSeconds { get; }

        /// <summary>Gets the stimulus's own length, in seconds; null when the task has none fixed.</summary>
        double? StimulusDurationSeconds { get; }

        /// <summary>Gets how long after the outcome the stimulus goes off, in seconds; null for never.</summary>
        double? ResponseToStimulusOffSeconds { get; }
    }

    /// <summary>What ZapitOpto and OptoTrials read from a task's rules (its TrialRules implements it).</summary>
    public interface IOptoRules
    {
        /// <summary>Gets the experiment's laser timing; null with no device.</summary>
        LaserTiming Laser { get; }

        /// <summary>Gets the experiment's opto system.</summary>
        OptoDevice OptoDevice { get; }

        /// <summary>Gets the ZapitTrigger line's pulse width to write at Go, in ms (OptoExperiment.TriggerPulseWidthMs); 0 when the line is not used.</summary>
        int TriggerPulseWidthMs { get; }
    }
}
