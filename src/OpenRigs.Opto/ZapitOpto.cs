using Bonsai;
using Bonsai.Harp;
using Harp.Behavior;
using OpenRigs.Devices;
using OpenRigs.Devices.Zapit;
using OpenRigs.Opto.ZapitBonsai;
using OpenRigs.Opto.ZapitMatlab;
using OpenRigs.Trials;
using OpenRigs.Zapit;
using System;
using System.ComponentModel;
using System.Reactive.Linq;

namespace OpenRigs.Opto
{
    /// <summary>The trial loop on the experiment's device: a task's RunTrials is one call to <see cref="Observe"/>.</summary>
    public static class ZapitOpto
    {
        /// <summary>
        /// The trials as TrialLoop runs them, on the first rules' device (the rules an <see cref="IOptoRules"/>): Zapit-MATLAB
        /// on <paramref name="zapitReplies"/> (ZapitMatlabOpto.Observe), else, Zapit-Bonsai or none, on
        /// <paramref name="zapitEvents"/> (ZapitBonsaiOpto.Observe; with none nothing is armed). zapitReplies may be null or
        /// Observable.Never unless the device is Zapit-MATLAB.
        /// </summary>
        public static IObservable<TrialEvent<TTrial, TUpdate, TOutcome>> Observe<TTrial, TUpdate, TOutcome>(
            IObservable<ITrialRules<TTrial, TUpdate, TOutcome>> rules, IObservable<double> clock, IObservable<bool>[] licks,
            IObservable<ZapitDaqEvent> zapitEvents, IObservable<ZapitReply> zapitReplies, IObservable<double> wheelCm = null)
            where TTrial : class, ITrial
            where TOutcome : class, ITrialOutcome
        {
            if (rules == null) throw new ArgumentNullException("rules");
            if (zapitEvents == null) throw new ArgumentNullException("zapitEvents");
            return rules.Take(1).SelectMany(r =>
            {
                var opto = r as IOptoRules;
                if (opto == null) throw new InvalidOperationException(string.Format("The task's rules ({0}) are not IOptoRules, so the loop cannot tell their opto device.", r == null ? "null" : r.GetType().Name));
                var once = Observable.Return(r);
                if (opto.OptoDevice == OptoDevice.ZapitMatlab)
                {
                    if (zapitReplies == null) throw new ArgumentNullException("zapitReplies", "optogenetics.device is zapitMatlab, so the loop needs MATLAB Zapit's replies (ZapitReplies).");
                    return ZapitMatlabOpto.Observe(once, clock, licks, zapitReplies, wheelCm);
                }
                return ZapitBonsaiOpto.Observe(once, clock, licks, zapitEvents, wheelCm);
            });
        }
    }

    /// <summary>Passes each input whose opto device (IOptoRules.OptoDevice) is Device: OptoTrials gives a task's rules to its device's trials this way.</summary>
    [Combinator]
    [Description("Passes each input (a task's rules, IOptoRules) whose opto device is Device; an input that is not IOptoRules stops the workflow.")]
    [WorkflowElementCategory(ElementCategory.Combinator)]
    public class WhereOptoDevice
    {
        /// <summary>Gets or sets the device to pass.</summary>
        [Description("The opto device whose rules pass.")]
        public OptoDevice Device { get; set; }

        /// <summary>The inputs whose device is Device.</summary>
        public IObservable<TSource> Process<TSource>(IObservable<TSource> source)
        {
            return Observable.Defer(() =>
            {
                var device = Device;
                return source.Where(x =>
                {
                    var rules = (object)x as IOptoRules;
                    if (rules == null) throw new InvalidOperationException(string.Format("WhereOptoDevice was given {0}, not a task's rules (IOptoRules).", x == null ? "null" : x.GetType().Name));
                    return rules.OptoDevice == device;
                });
            });
        }
    }

    /// <summary>The ZapitTrigger line's pulse width for the experiment, written at Go: the board ends the line that long after it
    /// rose should the workflow die (rig.yml's TaskPulse; from Start to Go, PulseEnabledLines.ZapitSetupPulseWidthMs).</summary>
    [Combinator]
    [Description("The ZapitTrigger line's pulse width write for the task's rules (IOptoRules.TriggerPulseWidthMs), with the line (ZapitTriggerLine): one PulseDO write for the board's Commands subject; nothing when the rules leave the line unused (0).")]
    [WorkflowElementCategory(ElementCategory.Transform)]
    public class ZapitTriggerPulseWidth
    {
        /// <summary>Each rules' write, with the line.</summary>
        public IObservable<HarpMessage> Process<TRules>(IObservable<Tuple<TRules, DigitalOutputs>> source)
        {
            return source.SelectMany(x =>
            {
                var rules = (object)x.Item1 as IOptoRules;
                if (rules == null) throw new InvalidOperationException(string.Format("ZapitTriggerPulseWidth was given {0}, not a task's rules (IOptoRules).", x.Item1 == null ? "null" : x.Item1.GetType().Name));
                if (rules.TriggerPulseWidthMs <= 0) return Observable.Empty<HarpMessage>();
                return Observable.Return(PulseLines.WidthWrite(x.Item2, rules.TriggerPulseWidthMs));
            });
        }
    }
}
