using OpenRigs.Opto;
using OpenRigs.Tests;
using OpenRigs.Zapit;

namespace OpenRigs.Opto.Tests
{
    /// <summary>ZapitDaq's replies put into a <see cref="LoopRig"/> on ZapitBonsaiOptoSystem.</summary>
    static class ZapitLoopRig
    {
        /// <summary>ZapitDaq's Armed for the trial, as asked, its power capped at <paramref name="cappedPowerMw"/>.</summary>
        public static void Armed(this LoopRig rig, StubTrial trial, double cappedPowerMw)
        {
            rig.Loop.OnZapitEvent(new ZapitDaqEvent { Kind = ZapitDaqEventKind.Armed, Trial = trial.TrialNumber, Condition = trial.LaserCondition, LaserOn = trial.LaserOn, CappedPowerMw = cappedPowerMw });
        }

        /// <summary>ZapitDaq's Started for the trial: the trigger came and its samples were generated.</summary>
        public static void Started(this LoopRig rig, StubTrial trial)
        {
            rig.Loop.OnZapitEvent(new ZapitDaqEvent { Kind = ZapitDaqEventKind.Started, Trial = trial.TrialNumber });
        }
    }
}
