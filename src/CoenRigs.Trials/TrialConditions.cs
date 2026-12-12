#nullable disable
using CoenRigs.Core;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using YamlDotNet.RepresentationModel;

namespace CoenRigs.Trials
{
    /// <summary>One of a task's trialConditions (coen_rigs.trials.conditioned_task TrialCondition): a task's generated
    /// TrialCondition implements it in a small partial class.</summary>
    public interface ITrialCondition
    {
        /// <summary>Gets its relative draw weight.</summary>
        int Weight { get; }
        /// <summary>Gets the groups of paths whose lists share one picked index.</summary>
        List<List<string>> Pairs { get; }
        /// <summary>Gets its set: condition-level values by dotted path, as read.</summary>
        object Set { get; }
    }

    /// <summary>A task whose trials are drawn from weighted trial conditions: a task's generated parameters implement it in a
    /// small partial class.</summary>
    public interface IConditionedTask
    {
        /// <summary>Gets the trial mix.</summary>
        IList<ITrialCondition> Conditions { get; }
        /// <summary>Gets the curriculum stage these values are (null when empty).</summary>
        ICurriculum Stage { get; }
        /// <summary>Gets the seed of the trials' random stream (null: one is drawn).</summary>
        double? RngSeed { get; }
        /// <summary>Gets whether this is an optogenetics experiment.</summary>
        bool OptogeneticsEnabled { get; }
    }

    /// <summary>What a task's C# reads from its schema (its generated TaskSchema): x-experiment-fields, the list fields, x-max-combinations, x-trial-types.</summary>
    public sealed class ConditionsSchema
    {
        /// <summary>Creates the schema's facts; trialTypes is x-trial-types as JSON.</summary>
        public ConditionsSchema(IEnumerable<string> experimentFields, IEnumerable<string> listFields, int maxCombinations, string trialTypes)
        {
            ExperimentFields = experimentFields.ToArray();
            ListFields = listFields.ToArray();
            MaxCombinations = maxCombinations;
            TrialTypes = Newtonsoft.Json.Linq.JArray.Parse(trialTypes);
        }

        /// <summary>Gets what a condition may not set (the path or any path under it).</summary>
        public string[] ExperimentFields { get; private set; }
        /// <summary>Gets the list fields one entry of which each trial draws.</summary>
        public string[] ListFields { get; private set; }
        /// <summary>Gets the most combinations one condition may expand into.</summary>
        public int MaxCombinations { get; private set; }
        /// <summary>Gets x-trial-types: how a condition's trialType is derived from its values (CoenRigs.Trials TrialTypes).</summary>
        public Newtonsoft.Json.Linq.JArray TrialTypes { get; private set; }
    }

    /// <summary>One of the task's trialConditions as built at Go (TrialConditions.Build).</summary>
    public class BuiltTrialCondition<TTask>
    {
        /// <summary>The condition's trialType, its trials', derived from its values (TrialTypes.Derive).</summary>
        public string TrialType;
        /// <summary>Its relative draw weight.</summary>
        public int Weight;
        /// <summary>Where it is, for a message: trialConditions[index] (trialType).</summary>
        public string Where;
        /// <summary>The task with its set over it, one per combination of its list cells, picked uniformly per trial.</summary>
        public List<TrialConditionCombination<TTask>> Combinations;
    }

    /// <summary>One combination of a condition's list cells: the task with the condition's set over it.</summary>
    public class TrialConditionCombination<TTask>
    {
        /// <summary>The task as this combination's trials draw it.</summary>
        public TTask Task;
        /// <summary>The picks that make it, for a message ("" with no list cell).</summary>
        public string Picks;
        /// <summary>Its 0-based row in Settings_Combinations: build order across the experiment, conditions in turn (the trialCombinationId column).</summary>
        public int Id;
    }

    /// <summary>The highest level a sound plays at in a task's weighted conditions, and where (a condition and its picks): what
    /// a sound's buffer is peak-checked at, at Go, so no trial's level can clip.</summary>
    public class MaxSoundLevel
    {
        /// <summary>The level in dBFS RMS; NaN when every combination is mute.</summary>
        public double LevelDbfs;
        /// <summary>The condition that draws it, for a message.</summary>
        public string Where;

        /// <summary>The highest level of the weighted conditions' combinations, by the task's level (a number or mute, SoundLevels.Parse).</summary>
        public static MaxSoundLevel Of<TTask>(IEnumerable<BuiltTrialCondition<TTask>> conditions, Func<TTask, object> levelDbfs)
        {
            return Of(conditions, new[] { levelDbfs }, false);
        }

        /// <summary>The highest of several levels of the weighted conditions' combinations, one sound's buffer for all of them:
        /// a selector's null is a sound that never plays (penalty.noResponse null), skipped. A penalty sound's:
        /// Of(conditions, t => t.Penalty.Incorrect.Sound.LevelDbfs, t => t.Penalty.NoResponse == null ? null : t.Penalty.NoResponse.Sound.LevelDbfs).</summary>
        public static MaxSoundLevel Of<TTask>(IEnumerable<BuiltTrialCondition<TTask>> conditions, params Func<TTask, object>[] levelsDbfs)
        {
            return Of(conditions, levelsDbfs, true);
        }

        static MaxSoundLevel Of<TTask>(IEnumerable<BuiltTrialCondition<TTask>> conditions, Func<TTask, object>[] levelsDbfs, bool skipNull)
        {
            var max = new MaxSoundLevel { LevelDbfs = double.NaN, Where = "no condition" };
            foreach (var condition in conditions.Where(c => c.Weight > 0))
            {
                foreach (var combination in condition.Combinations)
                {
                    foreach (var levelDbfs in levelsDbfs)
                    {
                        var level = levelDbfs(combination.Task);
                        if (level == null && skipNull) continue;
                        var value = SoundLevels.Parse(level);
                        if (value > max.LevelDbfs || (double.IsNaN(max.LevelDbfs) && !double.IsNaN(value)))
                        {
                            max = new MaxSoundLevel { LevelDbfs = value, Where = condition.Where + (combination.Picks.Length == 0 ? "" : " with " + combination.Picks) };
                        }
                    }
                }
            }
            return max;
        }
    }

    /// <summary>A task's trial conditions built from its file, the Python build's rule (coen_rigs.trials.conditioned_task).</summary>
    public static class TrialConditions
    {
        /// <summary>The most a condition's weight may be (conditioned_task.MAX_WEIGHT), so the weights' sum stays an int.</summary>
        public const int MaxWeight = 1000000;

        /// <summary>Each trial condition as drawn: its set and pairs written over a copy of the task file's text (without its
        /// trialConditions) at their dotted paths and read back, once for every combination: each pairs group's lists (the
        /// set's, else the task's) zipped, equally long; then by path each other list cell of its set and every list field one
        /// pick (a scalar field's list one value, a list field's entry a one-entry list; a list field under a null block, such as
        /// penalty.noResponse null, none); all combined as a product, the first
        /// cell's pick changing fastest (each combination's Id its row, across the experiment), at most MaxCombinations. Each
        /// condition's trialType is derived from its set over the task's values (TrialTypes.Derive). Refused, each named: a
        /// condition no x-trial-types entry names, an experiment field, a path that is not a task field, an optogenetics path with optogenetics off, a missing
        /// weight, a YAML merge key, a set that is not a map or a key that is not a path, a bad pairs group, a set giving a list
        /// field one value instead of a list, a set giving a block (a map: its lists would not be combined), a combination
        /// whose list field does not hold exactly one entry (a trial reads [0]), a combination holding a NaN or infinite value
        /// (YAML .nan or .inf, which the Python task model refuses too; one in the task's own values is named once, by its
        /// path, without a condition). Adds a problem for
        /// each condition that cannot be built, and returns null then.</summary>
        public static List<BuiltTrialCondition<TTask>> Build<TTask>(string taskText, IConditionedTask task, Func<string, TTask> read, ConditionsSchema schema, List<string> problems)
        {
            var typed = task.Conditions ?? new List<ITrialCondition>();
            if (typed.Count == 0) { problems.Add("trialConditions needs a condition"); return null; }
            if (typed.Sum(c => (long)c.Weight) > int.MaxValue)
            {
                problems.Add(string.Format("trialConditions' weights add to more than {0}, the most the draw can sum", int.MaxValue));
                return null;
            }
            var nodes = TaskYaml.Parameters(TaskYaml.Load(taskText)).Children;
            // Every field of the typed task, defaults included, for whether a path is a task field.
            var fields = ((YamlMappingNode)TaskYaml.Load(TaskYaml.Text(task)).Documents[0].RootNode).Children;
            YamlNode sequence;
            var conditionNodes = nodes.TryGetValue(new YamlScalarNode("trialConditions"), out sequence) && sequence is YamlSequenceNode
                ? ((YamlSequenceNode)sequence).Children : new List<YamlNode>();
            // Each combination is read from the task without its conditions, which it does not draw from.
            var stripped = TaskYaml.Load(taskText);
            TaskYaml.Parameters(stripped).Children[new YamlScalarNode("trialConditions")] = new YamlSequenceNode();
            var writer = new StringWriter();
            stripped.Save(writer, false);
            var baseText = writer.ToString();
            var leaves = TaskYaml.Flatten(task, new string[0]);
            // A NaN in the task's own values is reported once, by its path, not once for each condition that draws it.
            var taskNotFinite = leaves.Where(leaf => leaf.Key != "trialConditions").SelectMany(leaf => NotFinite(leaf.Key, leaf.Value)).ToList();
            problems.AddRange(taskNotFinite);
            var built = new List<BuiltTrialCondition<TTask>>();
            int id = 0;
            for (int i = 0; i < typed.Count; i++)
            {
                var c = typed[i];
                string trialType;
                try
                {
                    var setValues = c.Set is System.Collections.IDictionary ? Newtonsoft.Json.Linq.JObject.FromObject(c.Set).Properties().ToDictionary(p => p.Name, p => p.Value) : new Dictionary<string, Newtonsoft.Json.Linq.JToken>();
                    trialType = TrialTypes.Derive(schema.TrialTypes, leaves, setValues, c.Pairs);
                }
                catch (InvalidOperationException e)
                {
                    problems.Add(string.Format("trialConditions[{0}]: {1}", i, e.Message));
                    continue;
                }
                var where = string.Format("trialConditions[{0}] ({1})", i, trialType);
                var before = problems.Count;
                if (c.Weight < 0) problems.Add(where + ": its weight is below 0");
                if (c.Weight > MaxWeight) problems.Add(string.Format("{0}: its weight is above {1}", where, MaxWeight));
                var conditionNode = i < conditionNodes.Count ? conditionNodes[i] as YamlMappingNode : null;
                if (conditionNode == null) { problems.Add(where + ": it is not a map in the task file"); continue; }
                // The typed read fills a missing weight with 0 and merges a << key, which the node tree does not: refuse both.
                if (!conditionNode.Children.ContainsKey(new YamlScalarNode("weight"))) problems.Add(where + ": it has no weight");
                var values = new Dictionary<string, YamlNode>();
                YamlNode set;
                var hasSet = conditionNode.Children.TryGetValue(new YamlScalarNode("set"), out set);
                if (conditionNode.Children.ContainsKey(new YamlScalarNode("<<")) || (set is YamlMappingNode && ((YamlMappingNode)set).Children.ContainsKey(new YamlScalarNode("<<"))))
                    problems.Add(where + ": a YAML merge key (<<) is not read by the draw; write the condition out in full");
                if (hasSet && !(set is YamlMappingNode) || c.Set != null && !(c.Set is System.Collections.IDictionary))
                    problems.Add(where + ": its set is not a map");
                else if (set is YamlMappingNode)
                {
                    foreach (var cell in ((YamlMappingNode)set).Children)
                    {
                        if (!(cell.Key is YamlScalarNode)) { problems.Add(where + ": a set key is not a dotted path"); continue; }
                        values[((YamlScalarNode)cell.Key).Value] = cell.Value;
                    }
                }
                var pairs = c.Pairs ?? new List<List<string>>();
                var paired = pairs.SelectMany(g => g ?? new List<string>()).ToList();
                foreach (var path in values.Keys.Concat(paired))
                {
                    var field = TaskYaml.ExperimentField(schema.ExperimentFields, path);
                    if (field != null) problems.Add(string.Format("{0} sets or pairs {1}, an experiment field (x-experiment-fields: {2})", where, path, field));
                    else if (!TaskYaml.Known(fields, path)) problems.Add(string.Format("{0} sets or pairs {1}, which is not a task field", where, path));
                    else if (path.StartsWith("optogenetics.") && !task.OptogeneticsEnabled) problems.Add(string.Format("{0} sets {1} with optogenetics off", where, path));
                }
                if (paired.Distinct().Count() < paired.Count || pairs.Any(g => g == null || g.Count < 2)) problems.Add(where + ": each pairs group needs two paths or more, each path in one group");
                foreach (var cell in values.Where(v => schema.ListFields.Contains(v.Key) && !(v.Value is YamlSequenceNode)))
                    problems.Add(string.Format("{0}: {1} is a list: give [{2}]", where, cell.Key, cell.Value is YamlScalarNode && string.IsNullOrEmpty(((YamlScalarNode)cell.Value).Value) ? "null" : cell.Value.ToString()));
                foreach (var cell in values.Where(v => v.Value is YamlMappingNode))
                    problems.Add(string.Format("{0}: {1} is set to a block: set a block's fields one by one by path; a block that is null in the task file cannot be set", where, cell.Key));
                if (problems.Count > before) continue;
                var cells = new List<KeyValuePair<string[], List<YamlNode[]>>>();
                foreach (var group in pairs)
                {
                    var lists = group.Select(path => Options(nodes, values, path, schema.ListFields)).ToList();
                    if (lists.Select(l => l.Count).Distinct().Count() > 1)
                    {
                        problems.Add(string.Format("{0}: pairs [{1}] have lists of lengths {2}; paired lists must be equally long", where, string.Join(", ", group), string.Join(", ", lists.Select(l => l.Count))));
                        continue;
                    }
                    cells.Add(new KeyValuePair<string[], List<YamlNode[]>>(group.ToArray(), Enumerable.Range(0, lists[0].Count).Select(k => lists.Select(l => l[k]).ToArray()).ToList()));
                }
                // A list field under a null block (penalty.noResponse null) is not drawn: the block has no values.
                var drawn = schema.ListFields.Where(p => !UnderNull(nodes, p) && !UnderNull(fields, p));
                foreach (var path in values.Keys.Concat(drawn).Distinct().Where(p => !paired.Contains(p)).OrderBy(p => p, StringComparer.Ordinal))
                {
                    cells.Add(new KeyValuePair<string[], List<YamlNode[]>>(new[] { path }, Options(nodes, values, path, schema.ListFields).Select(o => new[] { o }).ToList()));
                }
                foreach (var cell in cells.Where(cell => cell.Value.Count == 0)) problems.Add(string.Format("{0}: {1} is an empty list", where, string.Join(", ", cell.Key)));
                var count = cells.Aggregate(1L, (n, cell) => n * cell.Value.Count);
                if (count > schema.MaxCombinations) problems.Add(string.Format("{0} expands into {1} combinations, more than {2} (x-max-combinations)", where, count, schema.MaxCombinations));
                if (problems.Count > before) continue;
                var condition = new BuiltTrialCondition<TTask> { TrialType = trialType, Weight = c.Weight, Where = where, Combinations = new List<TrialConditionCombination<TTask>>() };
                for (int n = 0; n < count; n++)
                {
                    var stream = TaskYaml.Load(baseText);
                    var parameters = TaskYaml.Parameters(stream).Children;
                    var named = new List<string>();
                    int rest = n;
                    foreach (var cell in cells)
                    {
                        var picked = cell.Value[rest % cell.Value.Count];
                        rest /= cell.Value.Count;
                        for (int k = 0; k < cell.Key.Length; k++)
                        {
                            TaskYaml.Put(parameters, cell.Key[k], picked[k]);
                            if (cell.Value.Count > 1) named.Add(cell.Key[k] + " " + TaskYaml.Show(picked[k]));
                        }
                    }
                    writer = new StringWriter();
                    stream.Save(writer, false);
                    var picks = named.Count == 0 ? "" : " with " + string.Join(", ", named);
                    TTask combination;
                    try
                    {
                        combination = read(writer.ToString());
                    }
                    catch (YamlDotNet.Core.YamlException e)
                    {
                        problems.Add(string.Format("{0}{1}: its values do not read as the task's fields ({2})", where, picks, e.InnerException != null ? e.InnerException.Message : e.Message));
                        break;
                    }
                    var uncombined = Uncombined(combination, schema.ListFields).Concat(NotFinite(combination).Except(taskNotFinite)).ToList();
                    problems.AddRange(uncombined.Select(problem => where + picks + ": " + problem));
                    if (uncombined.Count > 0) break;
                    condition.Combinations.Add(new TrialConditionCombination<TTask> { Task = combination, Picks = string.Join(", ", named), Id = id++ });
                }
                built.Add(condition);
            }
            if (problems.Count == 0 && built.Sum(c => (long)c.Weight) <= 0) problems.Add("trialConditions needs a condition with a weight above 0");
            return problems.Count == 0 ? built : null;
        }

        /// <summary>Settings_Combinations: one row per combination of every condition, in build order (its Id, the trial log's
        /// trialCombinationId), with its trialConditionId, trialType, conditionWeight and values. Each task is serialised as
        /// SerializeToJson serialises Settings_Task and flattened to dotted paths, a one-entry list unwrapped only at a list
        /// field (an x-whole list stays a list); a path is in values when it differs between rows or from the task's own, so a
        /// set every condition shares is kept; experiment fields are left out. Throws on a NaN or infinite value, which JSON
        /// cannot hold and Build refuses first.</summary>
        public static string CombinationsJson<TTask>(TTask task, IList<BuiltTrialCondition<TTask>> conditions, ConditionsSchema schema)
        {
            var own = TaskYaml.Flatten(task, schema.ListFields);
            var all = conditions.SelectMany(c => c.Combinations.Select(m => TaskYaml.Flatten(m.Task, schema.ListFields))).ToList();
            var kept = all.SelectMany(r => r.Keys).Distinct()
                .Where(path => !schema.ExperimentFields.Any(f => path == f || path.StartsWith(f + ".")))
                .Where(path => all.Any(r => !TaskYaml.Same(r, own, path) || !TaskYaml.Same(r, all[0], path)))
                .OrderBy(p => p, StringComparer.Ordinal).ToList();
            var notFinite = all.SelectMany(r => kept.Where(r.ContainsKey).SelectMany(path => NotFinite(path, r[path]))).FirstOrDefault();
            if (notFinite != null) throw new InvalidOperationException("Settings_Combinations: " + notFinite);
            var rows = new Newtonsoft.Json.Linq.JArray();
            int n = 0;
            for (int i = 0; i < conditions.Count; i++)
            {
                foreach (var combination in conditions[i].Combinations)
                {
                    var values = new Newtonsoft.Json.Linq.JObject();
                    foreach (var path in kept) values[path] = all[n][path];
                    rows.Add(new Newtonsoft.Json.Linq.JObject(
                        new Newtonsoft.Json.Linq.JProperty("trialCombinationId", combination.Id),
                        new Newtonsoft.Json.Linq.JProperty("trialConditionId", i),
                        new Newtonsoft.Json.Linq.JProperty("trialType", conditions[i].TrialType),
                        new Newtonsoft.Json.Linq.JProperty("conditionWeight", conditions[i].Weight),
                        new Newtonsoft.Json.Linq.JProperty("values", values)));
                    n++;
                }
            }
            var text = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
            var json = new Newtonsoft.Json.JsonTextWriter(text) { Formatting = Newtonsoft.Json.Formatting.Indented };
            new Newtonsoft.Json.Linq.JObject(new Newtonsoft.Json.Linq.JProperty("rows", rows)).WriteTo(json);
            json.Flush();
            return text.ToString();
        }

        // The list fields of a combination that do not hold exactly one entry (conditioned_task.uncombined): a trial reads
        // [0] of each. A list field under a null block is no leaf of the task, so is not looked at.
        static List<string> Uncombined(object task, string[] listFields)
        {
            var leaves = TaskYaml.Flatten(task, new string[0]);
            var found = new List<string>();
            foreach (var path in listFields)
            {
                Newtonsoft.Json.Linq.JToken value;
                if (!leaves.TryGetValue(path, out value)) continue;
                var list = value as Newtonsoft.Json.Linq.JArray;
                if (list == null || list.Count != 1)
                    found.Add(string.Format("{0} is {1}, not one entry: a trial reads one entry of each list", path, value.ToString(Newtonsoft.Json.Formatting.None)));
            }
            return found;
        }

        // A combination's NaN or infinite values (a YAML .nan or .inf), each named: no task value may be one (TaskBlock in
        // coen_rigs.core.task refuses them), and Settings_Combinations could only write it as a bare NaN no reader takes.
        static IEnumerable<string> NotFinite(object task)
        {
            return TaskYaml.Flatten(task, new string[0]).SelectMany(leaf => NotFinite(leaf.Key, leaf.Value));
        }

        static IEnumerable<string> NotFinite(string path, Newtonsoft.Json.Linq.JToken value)
        {
            var container = value as Newtonsoft.Json.Linq.JContainer;
            return (container != null ? container.DescendantsAndSelf() : new[] { value })
                .Where(t => t.Type == Newtonsoft.Json.Linq.JTokenType.Float && (double.IsNaN((double)t) || double.IsInfinity((double)t)))
                .Select(t => string.Format("{0} is {1}: a task value must be a finite number", path, ((double)t).ToString(System.Globalization.CultureInfo.InvariantCulture)))
                .Take(1);
        }

        // Whether a parent of the dotted path is there but not a map: a null block (conditioned_task._under_null).
        static bool UnderNull(IDictionary<YamlNode, YamlNode> nodes, string path)
        {
            var parts = path.Split('.');
            for (int i = 0; i < parts.Length - 1; i++)
            {
                YamlNode node;
                if (!nodes.TryGetValue(new YamlScalarNode(parts[i]), out node)) return false;
                var map = node as YamlMappingNode;
                if (map == null) return true;
                nodes = map.Children;
            }
            return false;
        }

        // A cell's picks (conditioned_task._options): a list field's entries, each a one-entry list; a scalar field's list,
        // else its one value (a whole list, x-whole, is one value). The value is the set's, else the task's.
        static List<YamlNode> Options(IDictionary<YamlNode, YamlNode> nodes, Dictionary<string, YamlNode> values, string path, string[] listFields)
        {
            YamlNode value;
            var own = TaskYaml.At(nodes, path);
            if (!values.TryGetValue(path, out value)) value = own;
            var list = value as YamlSequenceNode;
            var listField = listFields.Contains(path);
            if (list == null || own is YamlSequenceNode && !listField) return new List<YamlNode> { value };
            return listField ? list.Children.Select(entry => (YamlNode)new YamlSequenceNode(entry)).ToList() : list.Children.ToList();
        }
    }
}
