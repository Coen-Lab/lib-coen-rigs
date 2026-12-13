using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using CoenRigs.Core;
using CoenRigs.Rigs;

namespace CoenRigs.Trials.Tests
{
    public enum Kind { [System.Runtime.Serialization.EnumMember(Value = "visual")] Visual }

    public class Condition : ITrialCondition
    {
        [YamlDotNet.Serialization.YamlMember(Alias = "weight")][Newtonsoft.Json.JsonProperty("weight")] public int Weight { get; set; }
        [YamlDotNet.Serialization.YamlMember(Alias = "pairs")][Newtonsoft.Json.JsonProperty("pairs")] public List<List<string>> Pairs { get; set; } = new List<List<string>>();
        [YamlDotNet.Serialization.YamlMember(Alias = "set")][Newtonsoft.Json.JsonProperty("set")] public object Set { get; set; }
    }

    public class Stage : ICurriculum
    {
        public int Id { get; set; }
        public string Code { get; set; } = "";
        public string Version { get; set; } = "";
        public string Path { get; set; } = "";
        public string Label { get; set; } = "";
        public string Sha256 { get; set; } = "";
    }

    public class Opto
    {
        [YamlDotNet.Serialization.YamlMember(Alias = "enabled")][Newtonsoft.Json.JsonProperty("enabled")] public bool Enabled { get; set; }
        [YamlDotNet.Serialization.YamlMember(Alias = "power")][Newtonsoft.Json.JsonProperty("power")] public double Power { get; set; }
    }

    public class Params : IConditionedTask
    {
        [YamlDotNet.Serialization.YamlMember(Alias = "rngSeed")][Newtonsoft.Json.JsonProperty("rngSeed")] public double? RngSeed { get; set; }
        [YamlDotNet.Serialization.YamlMember(Alias = "trialConditions")][Newtonsoft.Json.JsonProperty("trialConditions")] public List<Condition> TrialConditions { get; set; } = new List<Condition>();
        [YamlDotNet.Serialization.YamlMember(Alias = "contrasts")][Newtonsoft.Json.JsonProperty("contrasts")] public List<double> Contrasts { get; set; } = new List<double>();
        [YamlDotNet.Serialization.YamlMember(Alias = "delaySeconds")][Newtonsoft.Json.JsonProperty("delaySeconds")] public double DelaySeconds { get; set; }
        [YamlDotNet.Serialization.YamlMember(Alias = "optogenetics")][Newtonsoft.Json.JsonProperty("optogenetics")] public Opto Optogenetics { get; set; } = new Opto();
        IList<ITrialCondition> IConditionedTask.Conditions { get { return TrialConditions.Cast<ITrialCondition>().ToList(); } }
        ICurriculum IConditionedTask.Stage { get { return null; } }
        bool IConditionedTask.OptogeneticsEnabled { get { return Optogenetics.Enabled; } }
    }

    public class Logic { [YamlDotNet.Serialization.YamlMember(Alias = "taskParameters")] public Params TaskParameters { get; set; } = new Params(); }

    public class CostSound
    {
        [YamlDotNet.Serialization.YamlMember(Alias = "levelDbfs")][Newtonsoft.Json.JsonProperty("levelDbfs")] public object LevelDbfs { get; set; }
    }

    public class CostFlash
    {
        [YamlDotNet.Serialization.YamlMember(Alias = "brightness")][Newtonsoft.Json.JsonProperty("brightness")] public double Brightness { get; set; }
        [YamlDotNet.Serialization.YamlMember(Alias = "rateHz")][Newtonsoft.Json.JsonProperty("rateHz")] public double RateHz { get; set; } = 10;
    }

    public class Cost
    {
        [YamlDotNet.Serialization.YamlMember(Alias = "timeoutSeconds")][Newtonsoft.Json.JsonProperty("timeoutSeconds")] public double TimeoutSeconds { get; set; } = 3;
        [YamlDotNet.Serialization.YamlMember(Alias = "sound")][Newtonsoft.Json.JsonProperty("sound")] public CostSound Sound { get; set; } = new CostSound { LevelDbfs = -35.0 };
        [YamlDotNet.Serialization.YamlMember(Alias = "flash")][Newtonsoft.Json.JsonProperty("flash")] public CostFlash Flash { get; set; } = new CostFlash();

        /// <summary>As a task resolves it (Penalties.Of).</summary>
        public ResolvedPenalty Resolve() { return Penalties.Of(TimeoutSeconds, Sound.LevelDbfs, Flash.Brightness, Flash.RateHz); }
    }

    public class PenaltyBlock
    {
        [YamlDotNet.Serialization.YamlMember(Alias = "incorrect")][Newtonsoft.Json.JsonProperty("incorrect")] public Cost Incorrect { get; set; } = new Cost();
        [YamlDotNet.Serialization.YamlMember(Alias = "noResponse")][Newtonsoft.Json.JsonProperty("noResponse")] public Cost NoResponse { get; set; } = new Cost();
    }

    public class PenaltyParams : IConditionedTask
    {
        public double? RngSeed { get; set; }
        [YamlDotNet.Serialization.YamlMember(Alias = "trialConditions")][Newtonsoft.Json.JsonProperty("trialConditions")] public List<Condition> TrialConditions { get; set; } = new List<Condition>();
        [YamlDotNet.Serialization.YamlMember(Alias = "penalty")][Newtonsoft.Json.JsonProperty("penalty")] public PenaltyBlock Penalty { get; set; } = new PenaltyBlock();
        IList<ITrialCondition> IConditionedTask.Conditions { get { return TrialConditions.Cast<ITrialCondition>().ToList(); } }
        ICurriculum IConditionedTask.Stage { get { return null; } }
        bool IConditionedTask.OptogeneticsEnabled { get { return false; } }
    }

    public class PenaltyLogic { [YamlDotNet.Serialization.YamlMember(Alias = "taskParameters")] public PenaltyParams TaskParameters { get; set; } = new PenaltyParams(); }

    public class ListCost
    {
        [YamlDotNet.Serialization.YamlMember(Alias = "timeoutSeconds")][Newtonsoft.Json.JsonProperty("timeoutSeconds")] public List<double> TimeoutSeconds { get; set; } = new List<double> { 4 };
    }

    public class ListPenaltyBlock
    {
        [YamlDotNet.Serialization.YamlMember(Alias = "incorrect")][Newtonsoft.Json.JsonProperty("incorrect")] public ListCost Incorrect { get; set; } = new ListCost();
        [YamlDotNet.Serialization.YamlMember(Alias = "noResponse")][Newtonsoft.Json.JsonProperty("noResponse")] public ListCost NoResponse { get; set; } = new ListCost();
    }

    public class ListPenaltyParams : IConditionedTask
    {
        public double? RngSeed { get; set; }
        [YamlDotNet.Serialization.YamlMember(Alias = "trialConditions")][Newtonsoft.Json.JsonProperty("trialConditions")] public List<Condition> TrialConditions { get; set; } = new List<Condition>();
        [YamlDotNet.Serialization.YamlMember(Alias = "penalty")][Newtonsoft.Json.JsonProperty("penalty")] public ListPenaltyBlock Penalty { get; set; } = new ListPenaltyBlock();
        IList<ITrialCondition> IConditionedTask.Conditions { get { return TrialConditions.Cast<ITrialCondition>().ToList(); } }
        ICurriculum IConditionedTask.Stage { get { return null; } }
        bool IConditionedTask.OptogeneticsEnabled { get { return false; } }
    }

    public class ListPenaltyLogic { [YamlDotNet.Serialization.YamlMember(Alias = "taskParameters")] public ListPenaltyParams TaskParameters { get; set; } = new ListPenaltyParams(); }

    // A task's classes as Bonsai.Sgen generates them: a list's default is an empty list, a block's a new block (the
    // Python model's defaults, conditioned_task tests' Agreed, are not the C#'s).
    public class BareCost
    {
        [YamlDotNet.Serialization.YamlMember(Alias = "timeoutSeconds")][Newtonsoft.Json.JsonProperty("timeoutSeconds")] public List<double> TimeoutSeconds { get; set; } = new List<double>();
    }

    public class BarePenalty
    {
        [YamlDotNet.Serialization.YamlMember(Alias = "incorrect")][Newtonsoft.Json.JsonProperty("incorrect")] public BareCost Incorrect { get; set; } = new BareCost();
        [YamlDotNet.Serialization.YamlMember(Alias = "noResponse")][Newtonsoft.Json.JsonProperty("noResponse")] public BareCost NoResponse { get; set; } = new BareCost();
    }

    public class BareParams : IConditionedTask
    {
        [YamlDotNet.Serialization.YamlMember(Alias = "rngSeed")][Newtonsoft.Json.JsonProperty("rngSeed")] public double? RngSeed { get; set; }
        [YamlDotNet.Serialization.YamlMember(Alias = "trialConditions")][Newtonsoft.Json.JsonProperty("trialConditions")] public List<Condition> TrialConditions { get; set; } = new List<Condition>();
        [YamlDotNet.Serialization.YamlMember(Alias = "contrast")][Newtonsoft.Json.JsonProperty("contrast")] public List<double> Contrast { get; set; } = new List<double>();
        [YamlDotNet.Serialization.YamlMember(Alias = "windowSeconds")][Newtonsoft.Json.JsonProperty("windowSeconds")] public List<double?> WindowSeconds { get; set; } = new List<double?>();
        [YamlDotNet.Serialization.YamlMember(Alias = "delaySeconds")][Newtonsoft.Json.JsonProperty("delaySeconds")] public double DelaySeconds { get; set; }
        [YamlDotNet.Serialization.YamlMember(Alias = "penalty")][Newtonsoft.Json.JsonProperty("penalty")] public BarePenalty Penalty { get; set; } = new BarePenalty();
        IList<ITrialCondition> IConditionedTask.Conditions { get { return TrialConditions.Cast<ITrialCondition>().ToList(); } }
        ICurriculum IConditionedTask.Stage { get { return null; } }
        bool IConditionedTask.OptogeneticsEnabled { get { return false; } }
    }

    public class BareLogic { [YamlDotNet.Serialization.YamlMember(Alias = "taskParameters")] public BareParams TaskParameters { get; set; } = new BareParams(); }

    [TestClass]
    public class TrialConditionsTests
    {
        const string Types = @"[{""trialType"":""visual"",""if"":{""properties"":{""contrasts"":{""contains"":{""exclusiveMinimum"":0}}},""required"":[""contrasts""]}},{""trialType"":""neutral""}]";
        static readonly ConditionsSchema Schema = new ConditionsSchema(new[] { "rngSeed", "trialConditions", "optogenetics.enabled" }, new[] { "contrasts" }, 8, Types);

        static string Text(string conditions)
        {
            return "taskParameters:\n  rngSeed: 3\n  contrasts: [0.5, 1]\n  delaySeconds: 0\n  optogenetics:\n    enabled: false\n    power: 1\n  trialConditions:\n" + conditions;
        }

        static List<BuiltTrialCondition<Params>> Build(string text, List<string> problems)
        {
            var task = TaskYaml.Read<Logic>(text).TaskParameters;
            return TrialConditions.Build(text, task, t => TaskYaml.Read<Logic>(t).TaskParameters, Schema, problems);
        }

        [TestMethod]
        public void EachConditionExpandsIntoItsCombinationsFirstCellFastest()
        {
            var problems = new List<string>();
            var built = Build(Text("  - {weight: 2, set: {delaySeconds: [1, 2]}}\n  - {weight: 1}\n"), problems);
            CollectionAssert.AreEqual(new string[0], problems);
            var first = built[0].Combinations;
            CollectionAssert.AreEqual(new[] { "1 0.5", "1 1", "2 0.5", "2 1" }, first.Select(m => m.Task.DelaySeconds + " " + m.Task.Contrasts.Single()).ToArray());
            CollectionAssert.AreEqual(new[] { 0, 1, 2, 3, 4, 5 }, built.SelectMany(c => c.Combinations).Select(m => m.Id).ToArray());
            Assert.AreEqual("trialConditions[0] (visual)", built[0].Where);
            Assert.AreEqual("contrasts [0.5], delaySeconds 1", first[0].Picks);
            Assert.AreEqual(0, first[0].Task.TrialConditions.Count, "a combination is read without the conditions");
        }

        [TestMethod]
        public void EachBadConditionIsRefusedNamingIt()
        {
            var cases = new Dictionary<string, string>
            {
                { "  - {weight: 1, set: {rngSeed: 1}}\n", "trialConditions[0] (visual) sets or pairs rngSeed, an experiment field (x-experiment-fields: rngSeed)" },
                { "  - {weight: 1, set: {optogenetics: {enabled: true}}}\n", "trialConditions[0] (visual) sets or pairs optogenetics, an experiment field (x-experiment-fields: optogenetics.enabled)" },
                { "  - {weight: 1, set: {nope: 1}}\n", "trialConditions[0] (visual) sets or pairs nope, which is not a task field" },
                { "  - {weight: 1, set: {optogenetics.power: 2}}\n", "trialConditions[0] (visual) sets optogenetics.power with optogenetics off" },
                { "  - {}\n", "trialConditions[0] (visual): it has no weight" },
                { "  - {weight: 1, set: 3}\n", "trialConditions[0] (visual): its set is not a map" },
                { "  - {weight: 1, pairs: [[contrasts]]}\n", "trialConditions[0] (visual): each pairs group needs two paths or more, each path in one group" },
                { "  - {weight: 1, set: {delaySeconds: [1, 2, 3]}}\n", "trialConditions[0] (visual) expands into 6 combinations, more than 8 (x-max-combinations)" },
                { "  - {weight: 0}\n", "trialConditions needs a condition with a weight above 0" },
                { "  - {weight: 1, set: {contrasts: 0.5}}\n", "trialConditions[0] (visual): contrasts is a list: give [0.5]" },
            };
            foreach (var c in cases)
            {
                var problems = new List<string>();
                var built = Build(Text(c.Key), problems);
                if (c.Value.Contains("expands"))
                {
                    Assert.IsNotNull(built, c.Key);
                    continue;
                }
                Assert.IsNull(built, c.Key);
                CollectionAssert.Contains(problems, c.Value, string.Join(" | ", problems));
            }
        }

        // P9: a condition's trialType is derived from its set over the task's values, never stored.
        [TestMethod]
        public void EachConditionsTrialTypeIsDerivedFromItsValues()
        {
            var problems = new List<string>();
            var built = Build(Text("  - {weight: 1}\n  - {weight: 1, set: {contrasts: [0]}}\n"), problems);
            CollectionAssert.AreEqual(new string[0], problems);
            CollectionAssert.AreEqual(new[] { "visual", "neutral" }, built.Select(c => c.TrialType).ToArray());
            Assert.AreEqual("trialConditions[1] (neutral)", built[1].Where);
            StringAssert.Contains(TrialConditions.CombinationsJson(TaskYaml.Read<Logic>(Text("  - {weight: 1}\n")).TaskParameters, built, Schema), "\"trialType\": \"neutral\"");
        }

        [TestMethod]
        public void AStoredTrialTypeIsAnUnknownKey()
        {
            Assert.ThrowsException<YamlDotNet.Core.YamlException>(() => TaskYaml.Read<Logic>(Text("  - {trialType: visual, weight: 1}\n")));
        }

        [TestMethod]
        public void TrialTypesFollowThePythonRule()
        {
            var types = Newtonsoft.Json.Linq.JArray.Parse(@"[{""trialType"":""conflict"",""if"":{""properties"":{""v"":{""contains"":{""exclusiveMinimum"":0}}},""required"":[""v""]},""mirrored"":[""v"",""a""]},{""trialType"":""sound"",""if"":{""properties"":{""level"":{""contains"":{""type"":""number""}}},""required"":[""level""]}},{""trialType"":""neutral""}]");
            Func<object, Newtonsoft.Json.Linq.JToken> j = Newtonsoft.Json.Linq.JToken.FromObject;
            var task = new Dictionary<string, Newtonsoft.Json.Linq.JToken> { { "v", j(new[] { 60, -60 }) }, { "a", j(new[] { -60.0, 60.0 }) }, { "level", j("mute") } };
            var paired = new List<List<string>> { new List<string> { "v", "a" } };
            var none = new Dictionary<string, Newtonsoft.Json.Linq.JToken>();
            Assert.AreEqual("conflict", TrialTypes.Derive(types, task, none, paired));
            Assert.AreEqual("neutral", TrialTypes.Derive(types, task, none, new List<List<string>>()), "mirrored needs the pair");
            var wide = new Dictionary<string, Newtonsoft.Json.Linq.JToken> { { "a", j(new[] { -90, 90 }) } };
            Assert.AreEqual("conflict", TrialTypes.Derive(types, task, wide, paired), "sides, not magnitudes");
            Assert.AreEqual("neutral", TrialTypes.Derive(types, task, new Dictionary<string, Newtonsoft.Json.Linq.JToken> { { "a", j(new[] { -90, -90 }) } }, paired));
            Assert.AreEqual("neutral", TrialTypes.Derive(types, task, new Dictionary<string, Newtonsoft.Json.Linq.JToken> { { "a", j(new[] { 0, -60 }) } }, paired), "0 has no side");
            Assert.AreEqual("sound", TrialTypes.Derive(types, task, new Dictionary<string, Newtonsoft.Json.Linq.JToken> { { "level", j(-40) } }, new List<List<string>>()));
            Assert.IsTrue(TrialTypes.Matches(Newtonsoft.Json.Linq.JToken.Parse(@"{""const"":1}"), j(1.0)));
            Assert.IsFalse(TrialTypes.Matches(Newtonsoft.Json.Linq.JToken.Parse(@"{""const"":1}"), j(true)));
            var unread = Newtonsoft.Json.Linq.JArray.Parse(@"[{""trialType"":""x"",""if"":{""properties"":{""level"":{""pattern"":""m""}},""required"":[""level""]}},{""trialType"":""y""}]");
            StringAssert.Contains(Assert.ThrowsException<InvalidOperationException>(() => TrialTypes.Derive(unread, task, none, paired)).Message, "keyword pattern");
            var missing = Newtonsoft.Json.Linq.JArray.Parse(@"[{""trialType"":""x"",""if"":{""properties"":{""nope"":{}},""required"":[""nope""]}},{""trialType"":""y""}]");
            StringAssert.Contains(Assert.ThrowsException<InvalidOperationException>(() => TrialTypes.Derive(missing, task, none, paired)).Message, "names nope, not in the values");
            var problems = new List<string>();
            var schema = new ConditionsSchema(Schema.ExperimentFields, Schema.ListFields, 8, @"[{""trialType"":""x"",""if"":{""properties"":{""contrasts"":{""items"":{""const"":9}}},""required"":[""contrasts""]}},{""trialType"":""y"",""mirrored"":[""contrasts"",""delaySeconds""]}]");
            var text = Text("  - {weight: 1}\n");
            Assert.IsNull(TrialConditions.Build(text, TaskYaml.Read<Logic>(text).TaskParameters, t => TaskYaml.Read<Logic>(t).TaskParameters, schema, problems));
            CollectionAssert.Contains(problems, "trialConditions[0]: no x-trial-types entry matches the condition's values");
        }

        // A NaN or infinite task value is refused at the build, as the Python task model refuses YAML .nan and .inf, and the
        // writer throws on one rather than write a bare NaN to Settings_Combinations, which the summary build refuses.
        [TestMethod]
        public void ANaNOrInfiniteTaskValueIsRefusedAtTheBuildAndByTheWriter()
        {
            var cases = new Dictionary<string, string>
            {
                { Text("  - {weight: 1, set: {delaySeconds: [1, .inf]}}\n"), "delaySeconds is Infinity: a task value must be a finite number" },
                { Text("  - {weight: 1, set: {contrasts: [0.5, .nan]}}\n"), "contrasts is NaN: a task value must be a finite number" },
            };
            foreach (var c in cases)
            {
                var problems = new List<string>();
                Assert.IsNull(Build(c.Key, problems), c.Key);
                Assert.IsTrue(problems.Any(p => p.StartsWith("trialConditions[0] (visual)") && p.EndsWith(c.Value)), string.Join(" | ", problems));
            }
            var text = Text("  - {weight: 1, set: {delaySeconds: [1, 2]}}\n");
            var task = TaskYaml.Read<Logic>(text).TaskParameters;
            var built = Build(text, new List<string>());
            built[0].Combinations[1].Task.DelaySeconds = double.NaN;
            var refused = Assert.ThrowsException<InvalidOperationException>(() => TrialConditions.CombinationsJson(task, built, Schema));
            Assert.AreEqual("Settings_Combinations: delaySeconds is NaN: a task value must be a finite number", refused.Message);
        }

        // A NaN in the task's own values is named once, by its path, not once for each condition; one in a condition's set is
        // named with that condition; a mute level is text, not a NaN, and builds.
        [TestMethod]
        public void ATaskLevelNaNIsNamedOnceWithoutACondition()
        {
            var schema = new ConditionsSchema(new[] { "trialConditions" }, new string[0], 8, @"[{""trialType"":""any""}]");
            Func<string, string, List<string>> problems = (incorrect, set) =>
            {
                var found = new List<string>();
                var text = "taskParameters:\n  penalty:\n    incorrect: " + incorrect + "\n  trialConditions:\n  - {weight: 1}\n  - {weight: 1, set: " + set + "}\n";
                TrialConditions.Build(text, TaskYaml.Read<PenaltyLogic>(text).TaskParameters, t => TaskYaml.Read<PenaltyLogic>(t).TaskParameters, schema, found);
                return found;
            };
            CollectionAssert.AreEqual(new[] { "penalty.incorrect.timeoutSeconds is NaN: a task value must be a finite number" },
                problems("{timeoutSeconds: .nan}", "{penalty.noResponse.timeoutSeconds: 2}"));
            CollectionAssert.AreEqual(new[] { "trialConditions[1] (any): penalty.noResponse.timeoutSeconds is NaN: a task value must be a finite number" },
                problems("{timeoutSeconds: 4}", "{penalty.noResponse.timeoutSeconds: .nan}"));
            CollectionAssert.AreEqual(new string[0], problems("{timeoutSeconds: 4, sound: {levelDbfs: mute}}", "{penalty.noResponse.sound.levelDbfs: mute}"));
        }

        // The text NaN, or a number too large for a double, in a number field names its line and column in the task file.
        [TestMethod]
        public void AValueThatDoesNotConvertNamesItsLineAndColumn()
        {
            var cases = new Dictionary<string, string>
            {
                { Text("  - {weight: 1}\n").Replace("contrasts: [0.5, 1]", "contrasts: [0.5, NaN]"), "line 3, column 20: " },
                { Text("  - {weight: 1}\n").Replace("delaySeconds: 0", "delaySeconds: 1e400"), "line 4, column 17: " },
            };
            foreach (var c in cases)
            {
                var refused = Assert.ThrowsException<YamlDotNet.Core.YamlException>(() => TaskYaml.Read<Logic>(c.Key));
                Assert.AreEqual(c.Value + refused.InnerException.Message, refused.Message);
            }
        }

        [TestMethod]
        public void TooManyCombinationsAreRefused()
        {
            var problems = new List<string>();
            Assert.IsNull(Build(Text("  - {weight: 1, set: {delaySeconds: [1, 2, 3, 4, 5]}}\n"), problems));
            CollectionAssert.Contains(problems, "trialConditions[0] (visual) expands into 10 combinations, more than 8 (x-max-combinations)");
        }

        [TestMethod]
        public void SettingsCombinationsKeepWhatVariesAndNoExperimentField()
        {
            var problems = new List<string>();
            var text = Text("  - {weight: 2, set: {delaySeconds: 4}}\n");
            var task = TaskYaml.Read<Logic>(text).TaskParameters;
            var built = TrialConditions.Build(text, task, t => TaskYaml.Read<Logic>(t).TaskParameters, Schema, problems);
            var json = Newtonsoft.Json.Linq.JObject.Parse(TrialConditions.CombinationsJson(task, built, Schema));
            var rows = (Newtonsoft.Json.Linq.JArray)json["rows"];
            Assert.AreEqual(2, rows.Count);
            CollectionAssert.AreEqual(new[] { "contrasts", "delaySeconds" }, ((Newtonsoft.Json.Linq.JObject)rows[0]["values"]).Properties().Select(p => p.Name).ToArray());
            Assert.AreEqual(1, (int)rows[1]["trialCombinationId"]);
            Assert.AreEqual(2, (int)rows[1]["conditionWeight"]);
        }

        [TestMethod]
        public void TheMaxIsTheWeightedCombinationsHighest()
        {
            var problems = new List<string>();
            var built = Build(Text("  - {weight: 1, set: {delaySeconds: [1, 3]}}\n  - {weight: 0, set: {delaySeconds: 9}}\n"), problems);
            var max = MaxSoundLevel.Of(built, t => t.DelaySeconds);
            Assert.AreEqual(3, max.LevelDbfs);
            Assert.AreEqual("trialConditions[0] (visual) with contrasts [0.5], delaySeconds 3", max.Where);
            Assert.AreEqual(1, MaxSoundLevel.Of(built, t => t.DelaySeconds < 2 ? (object)t.DelaySeconds : SoundLevels.Mute).LevelDbfs);   // mute plays nothing
            Assert.IsTrue(double.IsNaN(MaxSoundLevel.Of(built, t => SoundLevels.Mute).LevelDbfs));
        }

        // go/no-go: a list field under a null block (penalty.noResponse null) is not drawn, so the block stays null.
        [TestMethod]
        public void AListFieldUnderANullBlockIsNotDrawn()
        {
            var schema = new ConditionsSchema(new[] { "trialConditions" }, new[] { "penalty.incorrect.timeoutSeconds", "penalty.noResponse.timeoutSeconds" }, 8, @"[{""trialType"":""any""}]");
            var text = "taskParameters:\n  penalty:\n    incorrect: {timeoutSeconds: [4, 6]}\n    noResponse: null\n  trialConditions:\n  - {weight: 1}\n";
            var problems = new List<string>();
            var built = TrialConditions.Build(text, TaskYaml.Read<ListPenaltyLogic>(text).TaskParameters, t => TaskYaml.Read<ListPenaltyLogic>(t).TaskParameters, schema, problems);
            CollectionAssert.AreEqual(new string[0], problems);
            CollectionAssert.AreEqual(new[] { 4.0, 6.0 }, built[0].Combinations.Select(m => m.Task.Penalty.Incorrect.TimeoutSeconds.Single()).ToArray());
            Assert.IsTrue(built[0].Combinations.All(m => m.Task.Penalty.NoResponse == null));
        }

        static readonly ConditionsSchema BareSchema = new ConditionsSchema(new[] { "rngSeed", "trialConditions" },
            new[] { "contrast", "penalty.incorrect.timeoutSeconds", "penalty.noResponse.timeoutSeconds", "windowSeconds" }, 8, @"[{""trialType"":""any""}]");

        static List<BuiltTrialCondition<BareParams>> BuildBare(string text, List<string> problems)
        {
            return TrialConditions.Build(text, TaskYaml.Read<BareLogic>(text).TaskParameters, t => TaskYaml.Read<BareLogic>(t).TaskParameters, BareSchema, problems);
        }

        // Shapes the tasks' golden files lack (fixtures/trial-conditions/handover): a field the file leaves out, a null block
        // beside a set, a nullable entry. Each file's Settings_Combinations is kept in fixtures/trial-conditions/combinations,
        // which tests/trials/test_conditioned_task.py holds equal to the Python build's; COMBINATIONS_REGEN=1 rewrites them.
        [TestMethod]
        public void TheBuildAgreesWithThePythonBuildOnShapesTheGoldenFilesLack()
        {
            var fixtures = System.IO.Path.Combine(CoenRigs.Tests.WorkflowPieces.Solution(AppContext.BaseDirectory), "fixtures", "trial-conditions");
            var files = System.IO.Directory.GetFiles(System.IO.Path.Combine(fixtures, "handover"), "*.yml");
            CollectionAssert.AreEquivalent(new[] { "field-left-out", "null-block-with-a-set", "nullable-entry" }, files.Select(System.IO.Path.GetFileNameWithoutExtension).ToArray());
            foreach (var file in files)
            {
                var text = System.IO.File.ReadAllText(file);
                var problems = new List<string>();
                var built = BuildBare(text, problems);
                CollectionAssert.AreEqual(new string[0], problems, file);
                var json = TrialConditions.CombinationsJson(TaskYaml.Read<BareLogic>(text).TaskParameters, built, BareSchema);
                var golden = System.IO.Path.Combine(fixtures, "combinations", System.IO.Path.GetFileNameWithoutExtension(file) + ".json");
                if (Environment.GetEnvironmentVariable("COMBINATIONS_REGEN") == "1") System.IO.File.WriteAllText(golden, json);
                Assert.AreEqual(System.IO.File.ReadAllText(golden).Replace("\r\n", "\n"), json.Replace("\r\n", "\n"), file + ": Settings_Combinations differs from " + golden + " (COMBINATIONS_REGEN=1 rewrites it)");
            }
            // go/no-go's null block stays null in every combination, and a nullable entry is one entry.
            var noGo = BuildBare(System.IO.File.ReadAllText(System.IO.Path.Combine(fixtures, "handover", "null-block-with-a-set.yml")), new List<string>());
            CollectionAssert.AreEqual(new[] { "4 1", "6 1", "8 0.5" }, noGo.SelectMany(c => c.Combinations).Select(m => m.Task.Penalty.Incorrect.TimeoutSeconds.Single() + " " + m.Task.Contrast.Single()).ToArray());
            Assert.IsTrue(noGo.SelectMany(c => c.Combinations).All(m => m.Task.Penalty.NoResponse == null));
            var nullable = BuildBare(System.IO.File.ReadAllText(System.IO.Path.Combine(fixtures, "handover", "nullable-entry.yml")), new List<string>());
            CollectionAssert.AreEqual(new double?[] { null, null, 2, 2, null, null }, nullable.SelectMany(c => c.Combinations).Select(m => m.Task.WindowSeconds.Single()).ToArray());
        }

        // Where the two part: the Python model fills a list field the file leaves out from its default (one combination),
        // the generated C# has no default, so Go refuses it by name and never builds a combination without the entry.
        [TestMethod]
        public void AListFieldTheFileLeavesOutIsRefusedWherePythonFillsItsDefault()
        {
            var text = System.IO.File.ReadAllText(System.IO.Path.Combine(CoenRigs.Tests.WorkflowPieces.Solution(AppContext.BaseDirectory), "fixtures", "trial-conditions", "list-field-left-out.yml"));
            var problems = new List<string>();
            Assert.IsNull(BuildBare(text, problems));
            CollectionAssert.AreEqual(new[] { "trialConditions[0] (any): contrast is null, not one entry: a trial reads one entry of each list" }, problems);
        }

        // The audit's input: penalty.noResponse null in the task file and a set giving the block whole would leave its lists
        // uncombined (timeoutSeconds [2, 8]: every miss 2 s, 8 s never, the row recording [2, 8]).
        [TestMethod]
        public void ASetGivingABlockIsRefused()
        {
            var schema = new ConditionsSchema(new[] { "trialConditions" }, new[] { "penalty.incorrect.timeoutSeconds", "penalty.noResponse.timeoutSeconds" }, 8, @"[{""trialType"":""any""}]");
            var text = "taskParameters:\n  penalty:\n    incorrect: {timeoutSeconds: [4]}\n    noResponse: null\n  trialConditions:\n  - {weight: 1}\n  - {weight: 1, set: {penalty.noResponse: {timeoutSeconds: [2, 8]}}}\n";
            var problems = new List<string>();
            Assert.IsNull(TrialConditions.Build(text, TaskYaml.Read<ListPenaltyLogic>(text).TaskParameters, t => TaskYaml.Read<ListPenaltyLogic>(t).TaskParameters, schema, problems));
            CollectionAssert.AreEqual(new[] { "trialConditions[1] (any): penalty.noResponse is set to a block: set a block's fields one by one by path; a block that is null in the task file cannot be set" }, problems);
        }

        // go/no-go: a field under the null block is no task field, so a condition cannot set it; the block stays null.
        [TestMethod]
        public void ASetUnderANullBlockIsRefused()
        {
            var schema = new ConditionsSchema(new[] { "trialConditions" }, new[] { "penalty.incorrect.timeoutSeconds", "penalty.noResponse.timeoutSeconds" }, 8, @"[{""trialType"":""any""}]");
            var text = "taskParameters:\n  penalty:\n    incorrect: {timeoutSeconds: [4]}\n    noResponse: null\n  trialConditions:\n  - {weight: 1}\n  - {weight: 1, set: {penalty.noResponse.timeoutSeconds: [2, 8]}}\n";
            var problems = new List<string>();
            Assert.IsNull(TrialConditions.Build(text, TaskYaml.Read<ListPenaltyLogic>(text).TaskParameters, t => TaskYaml.Read<ListPenaltyLogic>(t).TaskParameters, schema, problems));
            CollectionAssert.AreEqual(new[] { "trialConditions[1] (any) sets or pairs penalty.noResponse.timeoutSeconds, which is not a task field" }, problems);
        }

        // A trial reads [0] of a list field: no combination is built whose list field holds none, several or no list.
        [TestMethod]
        public void ACombinationWhoseListFieldIsNotOneEntryIsRefused()
        {
            var schema = new ConditionsSchema(new[] { "trialConditions" }, new[] { "penalty.incorrect.timeoutSeconds", "penalty.noResponse.timeoutSeconds" }, 8, @"[{""trialType"":""any""}]");
            var text = "taskParameters:\n  penalty:\n    incorrect: {timeoutSeconds: [4, 6]}\n    noResponse: null\n  trialConditions:\n  - {weight: 1}\n";
            var problems = new List<string>();
            Func<string, ListPenaltyParams> uncombined = t =>
            {
                var read = TaskYaml.Read<ListPenaltyLogic>(t).TaskParameters;
                read.Penalty.Incorrect.TimeoutSeconds = new List<double> { 2, 8 };
                return read;
            };
            Assert.IsNull(TrialConditions.Build(text, TaskYaml.Read<ListPenaltyLogic>(text).TaskParameters, uncombined, schema, problems));
            CollectionAssert.AreEqual(new[] { "trialConditions[0] (any) with penalty.incorrect.timeoutSeconds [4]: penalty.incorrect.timeoutSeconds is [2.0,8.0], not one entry: a trial reads one entry of each list" }, problems);

            // A list field the task file leaves out has no entry to draw.
            var left = "taskParameters:\n  penalty:\n    noResponse: null\n  trialConditions:\n  - {weight: 1}\n";
            problems = new List<string>();
            Assert.IsNull(TrialConditions.Build(left, TaskYaml.Read<ListPenaltyLogic>(left).TaskParameters, t => TaskYaml.Read<ListPenaltyLogic>(t).TaskParameters, schema, problems));
            CollectionAssert.AreEqual(new[] { "trialConditions[0] (any): penalty.incorrect.timeoutSeconds is null, not one entry: a trial reads one entry of each list" }, problems);
        }

        // A condition sets a penalised miss's level by its three-level path; a task file whose misses are never penalised has no noResponse.
        [TestMethod]
        public void AConditionSetsAPenalisedMisssLevelAndTheMaxCountsIt()
        {
            var schema = new ConditionsSchema(new[] { "trialConditions" }, new string[0], 8, @"[{""trialType"":""any""}]");
            Func<string, List<BuiltTrialCondition<PenaltyParams>>> build = text =>
            {
                var problems = new List<string>();
                var built = TrialConditions.Build(text, TaskYaml.Read<PenaltyLogic>(text).TaskParameters, t => TaskYaml.Read<PenaltyLogic>(t).TaskParameters, schema, problems);
                CollectionAssert.AreEqual(new string[0], problems);
                return built;
            };
            Func<PenaltyParams, object> miss = t => t.Penalty.NoResponse == null ? null : t.Penalty.NoResponse.Sound.LevelDbfs;
            var set = build("taskParameters:\n  penalty:\n    incorrect: {timeoutSeconds: 4}\n  trialConditions:\n  - {weight: 1}\n  - {weight: 1, set: {penalty.noResponse.sound.levelDbfs: -20}}\n");
            var max = MaxSoundLevel.Of(set, t => t.Penalty.Incorrect.Sound.LevelDbfs, miss);
            Assert.AreEqual(-20, max.LevelDbfs);
            Assert.AreEqual("trialConditions[1] (any)", max.Where);
            var never = build("taskParameters:\n  penalty:\n    incorrect: {timeoutSeconds: 4}\n    noResponse: null\n  trialConditions:\n  - {weight: 1}\n");
            Assert.IsNull(never[0].Combinations[0].Task.Penalty.NoResponse);
            Assert.AreEqual(-35, MaxSoundLevel.Of(never, t => t.Penalty.Incorrect.Sound.LevelDbfs, miss).LevelDbfs, "a null level is skipped");
            Assert.ThrowsException<InvalidOperationException>(() => MaxSoundLevel.Of(never, miss), "one selector refuses a null");
        }

        [TestMethod]
        public void APenalisedTrialCostsItsKindsOwnBlock()
        {
            var incorrect = Penalties.For(PenaltyKind.Incorrect, 4, -35.0, 0.5, 8, 1, SoundLevels.Mute, 0, 10);
            Assert.AreEqual(4, incorrect.TimeoutSeconds);
            Assert.AreEqual(-35, incorrect.LevelDbfs);
            Assert.AreEqual(0.5, incorrect.Flash.Brightness);
            Assert.AreEqual(8, incorrect.Flash.RateHz);
            var miss = Penalties.For(PenaltyKind.NoResponse, 4, -35.0, 0.5, 8, 1, SoundLevels.Mute, 0, 10);
            Assert.AreEqual(1, miss.TimeoutSeconds);
            Assert.IsTrue(double.IsNaN(miss.LevelDbfs), "mute is NaN");
            Assert.IsFalse(miss.Flash.Plays, "brightness 0: no flash");
            Assert.AreEqual(-40, Penalties.For(PenaltyKind.NoResponse, 4, -35.0, 0, 10, 2, "-40", 1, 10).LevelDbfs);
            StringAssert.Contains(Assert.ThrowsException<InvalidOperationException>(() => Penalties.For(PenaltyKind.NoResponse, 4, -35.0, 0, 10, null, null, null, null)).Message, "penalty.noResponse is null");
            Assert.AreEqual(0, Penalties.Problems(true, true).Count + Penalties.Problems(false, false).Count);
            CollectionAssert.AreEqual(new[] { "penalty.noResponse is null, but this task penalises a miss: give penalty.noResponse its timeoutSeconds and sound" }, Penalties.Problems(true, false));
        }

        // The flash's rules: brightness 0 to 1, rateHz above 0 and at most 120 Hz; its cycle to the tick, on for half.
        [TestMethod]
        public void APenaltyFlashsRulesAndCycle()
        {
            Assert.AreEqual(0, PenaltyFlash.Problems("penalty.incorrect.flash", 0, 10).Count + PenaltyFlash.Problems("p", 1, 120).Count);
            CollectionAssert.AreEqual(new[] { "p.brightness is 1.5, not 0 to 1 (of the projector's full white; 0: no flash)" }, PenaltyFlash.Problems("p", 1.5, 10));
            Assert.AreEqual(1, PenaltyFlash.Problems("p", -0.1, 10).Count);
            Assert.AreEqual(1, PenaltyFlash.Problems("p", double.NaN, 10).Count);
            Assert.AreEqual(1, PenaltyFlash.Problems("p", 0.5, 0).Count);
            Assert.AreEqual(1, PenaltyFlash.Problems("p", 0.5, double.PositiveInfinity).Count);
            StringAssert.Contains(PenaltyFlash.Problems("p", 0.5, 121)[0], "p.rateHz is 121, not above 0 and at most 120 (half the projector's 240 Hz render loop)");
            var flash = new PenaltyFlash(1, 30);
            Assert.AreEqual(333333, flash.Period.Ticks, "1/30 s to the tick, not rounded to 33 ms");
            Assert.AreEqual(166667, flash.OnTime.Ticks);
            Assert.IsTrue(flash.Plays);
            Assert.IsFalse(PenaltyFlash.None.Plays);
        }

        // At Go: the flash blocks the weighted conditions draw, each checked; the shortest timeout with a flash, which the
        // penalty sound must fit; no flash, no sound needed.
        [TestMethod]
        public void PenaltyFlashRulesTakeTheShortestFlashedTimeoutAndTheSound()
        {
            var schema = new ConditionsSchema(new[] { "trialConditions" }, new string[0], 8, @"[{""trialType"":""any""}]");
            Func<string, PenaltyFlashRules> rules = text =>
            {
                var problems = new List<string>();
                var built = TrialConditions.Build(text, TaskYaml.Read<PenaltyLogic>(text).TaskParameters, t => TaskYaml.Read<PenaltyLogic>(t).TaskParameters, schema, problems);
                CollectionAssert.AreEqual(new string[0], problems);
                return PenaltyFlashRules.Of(built, t => t.Penalty.Incorrect.Resolve(), t => t.Penalty.NoResponse == null ? null : t.Penalty.NoResponse.Resolve());
            };
            var none = rules("taskParameters:\n  trialConditions:\n  - {weight: 1}\n");
            Assert.IsFalse(none.Plays);
            Assert.AreEqual(0, none.ProblemsWith(double.NaN).Count, "no flash: no penalty sound needed");

            var flashed = rules("taskParameters:\n  penalty:\n    incorrect: {timeoutSeconds: 4, flash: {brightness: 1}}\n  trialConditions:\n  - {weight: 1}\n" +
                "  - {weight: 1, set: {penalty.noResponse.flash.brightness: 0.5, penalty.noResponse.timeoutSeconds: 2}}\n  - {weight: 0, set: {penalty.incorrect.timeoutSeconds: 0.5}}\n");
            Assert.AreEqual(2, flashed.ShortestTimeoutSeconds, "the weight-0 condition is never drawn");
            Assert.AreEqual("penalty.noResponse.timeoutSeconds in trialConditions[1] (any)", flashed.Where);
            Assert.AreEqual(0, flashed.ProblemsWith(1.0).Count);
            Assert.AreEqual(0, flashed.ProblemsWith(2.0).Count, "a sound as long as the timeout fits");
            CollectionAssert.AreEqual(new[] { "the penalty sound lasts 2.5 s, longer than penalty.noResponse.timeoutSeconds in trialConditions[1] (any) (2 s) with a flash: the flash lasts the sound, so it must fit in the timeout" },
                flashed.ProblemsWith(2.5));
            StringAssert.Contains(flashed.ProblemsWith(double.NaN)[0], "names no penaltySound");

            var broken = rules("taskParameters:\n  penalty:\n    incorrect: {flash: {brightness: 2, rateHz: 240}}\n  trialConditions:\n  - {weight: 1}\n  - {weight: 1}\n");
            CollectionAssert.AreEqual(new[]
            {
                "penalty.incorrect.flash.brightness is 2, not 0 to 1 (of the projector's full white; 0: no flash) (trialConditions[0] (any))",
                "penalty.incorrect.flash.rateHz is 240, not above 0 and at most 120 (half the projector's 240 Hz render loop) (trialConditions[0] (any))",
                "penalty.incorrect.flash.brightness is 2, not 0 to 1 (of the projector's full white; 0: no flash) (trialConditions[1] (any))",
                "penalty.incorrect.flash.rateHz is 240, not above 0 and at most 120 (half the projector's 240 Hz render loop) (trialConditions[1] (any))",
            }, broken.Problems);

            var check = new CheckPenaltyFlashes();
            Assert.AreEqual(TimeSpan.FromSeconds(1), check.Process(System.Reactive.Linq.Observable.Return(Tuple.Create(flashed, 1.0))).Wait());
            StringAssert.Contains(Assert.ThrowsException<InvalidOperationException>(() => check.Process(System.Reactive.Linq.Observable.Return(Tuple.Create(flashed, 2.5))).Wait()).Message,
                "The task's penalty flash is refused: the penalty sound lasts 2.5 s");
        }

        [TestMethod]
        public void SoundLevelsReadNumbersOrMute()
        {
            Assert.AreEqual(-45.0, SoundLevels.Parse(-45));
            Assert.AreEqual(-45.0, SoundLevels.Parse("-45"));
            Assert.IsTrue(double.IsNaN(SoundLevels.Parse("mute")));
            StringAssert.Contains(Assert.ThrowsException<InvalidOperationException>(() => SoundLevels.Parse("off")).Message, "number of dBFS RMS or mute, not off");
            Assert.ThrowsException<InvalidOperationException>(() => SoundLevels.Parse(false));
        }

        [TestMethod]
        public void SoundAzimuthsReadNumbersOrAllAndFindTheNearestSpeaker()
        {
            Assert.AreEqual(-60.0, SoundAzimuths.Parse("-60"));
            Assert.IsTrue(double.IsNaN(SoundAzimuths.Parse("all").Value));
            Assert.IsNull(SoundAzimuths.Parse(true));
            Assert.IsNull(SoundAzimuths.Parse("left"));
            var speakers = new EqualisedSpeakerArray { Speakers = new Dictionary<string, Speaker>
            {
                { "L", new Speaker { Position = new SphericalPosition { Azimuth = -60, Elevation = 0 } } },
                { "R", new Speaker { Position = new SphericalPosition { Azimuth = 60, Elevation = 0 } } },
                { "Up", new Speaker { Position = new SphericalPosition { Azimuth = 0, Elevation = 80 } } },
            } };
            Assert.AreEqual("L", SoundAzimuths.NearestSpeaker(speakers, -50, 0).Key);
            Assert.AreEqual("Up", SoundAzimuths.NearestSpeaker(speakers, 10, 60).Key);
            Assert.ThrowsException<InvalidOperationException>(() => SoundAzimuths.NearestSpeaker(new EqualisedSpeakerArray(), 0, 0));
        }

        [TestMethod]
        public void CurriculumEnumNamesAndTaskBlocks()
        {
            Assert.AreEqual("is empty", CurriculumCheck.Problem(null));
            Assert.IsNull(CurriculumCheck.Problem(new Stage { Id = 1, Code = "S03A", Version = "k7f2", Path = "A", Label = "x", Sha256 = "y" }));
            StringAssert.StartsWith(CurriculumCheck.Problem(new Stage { Id = -1 }), "is malformed (id -1 is below 0; code '' is not like S03A");
            Assert.AreEqual("visual", EnumNames.Name(Kind.Visual));
            CollectionAssert.AreEqual(new[] { "sizeUl must be above 0 and at most 20 ul" }, TaskBlocks.RewardSizeProblems(0, 20));
            CollectionAssert.AreEqual(new[] { "sizeUl (8 ul) x largeMultiplier (3) is 24 ul, more than 20 ul, the most one reward may ask for" }, TaskBlocks.LargeRewardProblems(8, 3, 0.1, 20));
            CollectionAssert.AreEqual(new[] { "largeMultiplier is 1, not above 1" }, TaskBlocks.LargeRewardProblems(2, 1, 0, 20));
            Assert.AreEqual(0, TaskBlocks.LargeRewardProblems(8, 3, 0, 20).Count);
            CollectionAssert.AreEqual(new[] { "laserOnProbability must be in [0, 1]" }, TaskBlocks.LaserOnProbabilityProblems(1.5));
            CollectionAssert.AreEqual(new[] { "visualStimulus.initialContrast must each be a finite number, 0 or more, at least one", "auditoryStimulus.initialLevelDbfs must be mute or a number of dBFS RMS from -120 to -1" }, TaskBlocks.StimulusProblems(new List<double>(), 0));
            Assert.AreEqual(0, TaskBlocks.StimulusProblems(new List<double> { 0, 1 }, -40).Count);
            Assert.AreEqual(0, TaskBlocks.StimulusProblems(new List<double> { 1 }, double.NaN).Count);
        }
    }
}
