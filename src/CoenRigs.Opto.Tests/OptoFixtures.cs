using System;
using System.Collections.Generic;
using System.IO;
using CoenRigs.Trials;

namespace CoenRigs.Opto.Tests
{
    /// <summary>An optogenetics block whose values a test sets.</summary>
    public class FakeOptogenetics : IOptogenetics
    {
        public OptoDevice Device { get; set; }
        public string ZapitConditionsPath { get; set; } = "conditions.yml";
        public double? LaserPowerMw { get; set; } = 2;   // a power the contract bank holds (2, 8 and 40 mW)
        public double LaserOnProbability { get; set; } = 0.5;
        public double LaserToStimulusSeconds { get; set; } = 0.1;
        public int TrialsBeforeLaser { get; set; } = 2;
        public LaserEndMode LaserEnd { get; set; }
        public double? LaserDurationSeconds { get; set; } = 2.5;
    }

    /// <summary>One combination of a conditioned task whose values a test sets (a two-spout task's shipped timing by default).</summary>
    public class FakeOptoTask : IOptoTask
    {
        public FakeOptogenetics Opto = new FakeOptogenetics();
        IOptogenetics IOptoTask.Optogenetics { get { return Opto; } }
        public double ItiMinSeconds { get; set; } = 2.5;
        public double StimulusToResponseWindowSeconds { get; set; } = 0.5;
        public double? ResponseWindowSeconds { get; set; } = 2.0;
        public double? StimulusDurationSeconds { get; set; }
        public double? ResponseToStimulusOffSeconds { get; set; }
    }

    static class OptoFixtures
    {
        internal static BuiltTrialCondition<FakeOptoTask> Condition(FakeOptoTask task, int weight = 1, string where = "trialConditions[0] (visual)")
        {
            return new BuiltTrialCondition<FakeOptoTask>
            {
                Weight = weight,
                Where = where,
                Combinations = new List<TrialConditionCombination<FakeOptoTask>> { new TrialConditionCombination<FakeOptoTask> { Task = task, Picks = "" } },
            };
        }

        internal static string Repo()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (!File.Exists(Path.Combine(dir.FullName, "CoenRigs.sln"))) dir = dir.Parent;
            return dir.FullName;
        }
    }
}
