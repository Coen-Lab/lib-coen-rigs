using Bonsai;
using Bonsai.Dag;
using Bonsai.Expressions;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;

namespace CoenRigs.Tests
{
    /// <summary>
    /// The test projects' shared way to build and subscribe a workflow piece (a test's Pieces\*.bonsai over Pieces\rig.yml),
    /// and to find the includes inside a workflow. Assertion agnostic: each check returns its problem, or null.
    /// </summary>
    public static class WorkflowPieces
    {
        /// <summary>The errors a piece may stop on with no hardware here: a missing port, camera or microphone.</summary>
        public const string Missing = @"port '?COM97'? does not exist|Spinnaker camera with serial number 1 was not found|no capture device on this PC has that name";

        // From the SDK's install, as on a rig: Bonsai.Spinnaker's own copy is not the SDK's build and does not load.
        static readonly string SpinnakerNet = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Teledyne\Spinnaker\bin64\vs2015\SpinnakerNET_v140.dll");

        static WorkflowPieces()
        {
            AppDomain.CurrentDomain.AssemblyResolve += (sender, args) =>
                new System.Reflection.AssemblyName(args.Name).Name == "SpinnakerNET_v140" && File.Exists(SpinnakerNet)
                    ? System.Reflection.Assembly.LoadFrom(SpinnakerNet) : null;
        }

        /// <summary>Why no camera piece can run here, or null when the Spinnaker SDK loads.</summary>
        public static string SpinnakerProblem()
        {
            try { Type.GetType("SpinnakerNET.ManagedSystem, SpinnakerNET_v140", true); return null; }
            catch (Exception e) { return "The Spinnaker SDK (4.2.0.83) cannot load here, so no camera piece can run: " + e.Message; }
        }

        /// <summary>The folder holding CoenRigs.sln, above <paramref name="from"/>.</summary>
        public static string Solution(string from)
        {
            var directory = new DirectoryInfo(from);
            while (!File.Exists(Path.Combine(directory.FullName, "CoenRigs.sln"))) directory = directory.Parent;
            return directory.FullName;
        }

        /// <summary>The include of <paramref name="path"/> at the top level of <paramref name="workflow"/>.</summary>
        public static IncludeWorkflowBuilder Included(ExpressionBuilderGraph workflow, string path)
        {
            return workflow.Select(node => node.Value).OfType<IncludeWorkflowBuilder>().Single(b => b.Path == path);
        }

        /// <summary>An include anywhere in the workflow, loaded (its public ArgumentRange loads it), so its nodes can be changed before the build.</summary>
        public static IncludeWorkflowBuilder IncludedAnywhere(ExpressionBuilderGraph workflow, string path)
        {
            var include = Nested(workflow).Select(n => ExpressionBuilder.Unwrap(n.Value)).OfType<IncludeWorkflowBuilder>().Single(b => b.Path == path);
            var range = include.ArgumentRange;
            if (include.Workflow == null) throw new InvalidOperationException(path + " did not load");
            return include;
        }

        /// <summary>Every node, however deep in groups and loaded includes.</summary>
        public static IEnumerable<Node<ExpressionBuilder, ExpressionBuilderArgument>> Nested(ExpressionBuilderGraph workflow)
        {
            return workflow.SelectMany(n =>
            {
                var nested = ExpressionBuilder.Unwrap(n.Value) as IWorkflowExpressionBuilder;
                return new[] { n }.Concat(nested != null && nested.Workflow != null ? Nested(nested.Workflow) : Enumerable.Empty<Node<ExpressionBuilder, ExpressionBuilderArgument>>());
            });
        }

        /// <summary>
        /// The pieces' rig.yml given an LED arena of 32 LEDs on COM97, which no machine has, seen by <paramref name="camera"/>.
        /// </summary>
        public static string WithLedArena(string rig, string camera = "Camera-Face")
        {
            return rig.TrimEnd() + "\nledArena:\n  main:\n    portName: COM97\n    ledCount: 32\n    brightness: 10\n    camera: " + camera +
                "\n    tracking: {threshold: 60, mouseIsDark: true, minAreaPixels: 200}\n    tileMapping: {threshold: 128, settleFrames: 5}" +
                "\n    tiles:\n      tile01: {firstLed: 0, ledCount: 16, xCm: 5, yCm: 5}\n      tile02: {firstLed: 16, ledCount: 16, xCm: 15, yCm: 5}" +
                "\n    spoutTiles: {left: tile02}\n";
        }

        /// <summary>Null when the piece stopped, and only on a missing port, camera or microphone (or <paramref name="alsoAllowed"/>); else why not.</summary>
        public static string Unexpected(List<string> errors, string alsoAllowed = null)
        {
            var allowed = alsoAllowed == null ? Missing : Missing + "|" + alsoAllowed;
            if (errors.Count == 0) return "The workflow ran with no error, but no port it names exists.";
            return errors.All(error => !error.StartsWith("teardown") && Regex.IsMatch(error, allowed))
                ? null : "Stopped other than on a missing port or camera: " + string.Join(" || ", errors);
        }

        /// <summary>
        /// Subscribes <paramref name="folder"/>'s <paramref name="file"/> for up to <paramref name="seconds"/> over the folder's
        /// rig.yml (edited by <paramref name="editRig"/>) and the fixture valve calibrations, then tears it down; every error, in order.
        /// </summary>
        public static List<string> Run(string folder, string file, Func<string, string> editRig = null, double seconds = 4, Func<string, string> edit = null)
        {
            var root = Path.Combine(Path.GetTempPath(), "PiecesSubscribeTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(root, Environment.MachineName));
            var rig = File.ReadAllText(Path.Combine(folder, "rig.yml"));
            File.WriteAllText(Path.Combine(root, Environment.MachineName, "rig.yml"), editRig == null ? rig : editRig(rig));
            // Each valve's calibration, measured on this machine, so a RewardValve piece loads its line (LoadRewardLine).
            Directory.CreateDirectory(Path.Combine(root, Environment.MachineName, "calibration"));
            var curve = File.ReadAllText(Path.Combine(Solution(folder), "fixtures", "calibration", "RewardValve-Left.json")).Replace("RIG-NAME", Environment.MachineName);
            foreach (var name in new[] { "Left", "Right" }) File.WriteAllText(Path.Combine(root, Environment.MachineName, "calibration", "RewardValve-" + name + ".json"), curve);
            var xml = File.ReadAllText(Path.Combine(folder, file)).Replace("CONFIG_ROOT", SecurityElement.Escape(root));
            if (edit != null) xml = edit(xml);
            WorkflowBuilder builder;
            using (var reader = XmlReader.Create(new StringReader(xml)))
            {
                builder = (WorkflowBuilder)WorkflowBuilder.Serializer.Deserialize(reader);
            }

            var errors = new List<string>();
            var stopped = new ManualResetEventSlim();
            IDisposable subscription = null;
            try
            {
                subscription = builder.Workflow.BuildObservable().Subscribe(
                    _ => { },
                    e => { lock (errors) errors.Add(Describe(e)); stopped.Set(); },
                    stopped.Set);
            }
            catch (Exception e) { lock (errors) errors.Add("subscribe " + Describe(e)); }
            stopped.Wait(TimeSpan.FromSeconds(seconds));
            try { if (subscription != null) subscription.Dispose(); }
            catch (Exception e) { lock (errors) errors.Add("teardown " + Describe(e)); }
            try { Directory.Delete(root, true); } catch (IOException) { }
            lock (errors) return errors.ToList();
        }

        /// <summary>The exception and each inner one, type and message.</summary>
        public static string Describe(Exception e)
        {
            var parts = new List<string>();
            for (var x = e; x != null; x = x.InnerException) parts.Add(x.GetType().Name + ": " + x.Message);
            return string.Join(" <- ", parts);
        }
    }
}
