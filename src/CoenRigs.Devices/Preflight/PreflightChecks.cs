using Bonsai;
using CoenRigs.Rigs;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Text.RegularExpressions;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

// A preflight's check, shared by every rig kind's preflight (PreflightChecks.bonsai): the rows are rig.yml's devices,
// counted from the device pieces' own data (PreflightTap), so a device rig.yml has that sends nothing still
// has a row, its error. Bonsai measures: nothing here judges a device.
namespace CoenRigs.Devices
{
    /// <summary>One device of rig.yml a preflight covers: a device (kind: entry: settings) or a single section.</summary>
    public class PreflightDevice
    {
        /// <summary>The rig.yml key, such as camera.</summary>
        public string Kind { get; set; }
        /// <summary>The device's name in the data, such as Camera-Body; SpeakerArray for a single section.</summary>
        public string Name { get; set; }
        /// <summary>What its count is of: messages (a Harp board), frames (a camera, a projector), buffers (a microphone); sounds for a speaker array and tiles for an LED arena, which are not counted.</summary>
        public string Measure { get; set; }
    }

    /// <summary>One item a device piece sent.</summary>
    public class DeviceTick
    {
        /// <summary>The device's name.</summary>
        public string Device { get; set; }
    }

    /// <summary>One raw measurement, a row of the preflight's CSV: device,measure,value,detail.</summary>
    public class PreflightRow
    {
        /// <summary>The device's name.</summary>
        public string device { get; set; }
        /// <summary>What was measured: messages, frames, buffers, seconds, error.</summary>
        public string measure { get; set; }
        /// <summary>The number measured.</summary>
        public string value { get; set; }
        /// <summary>An error's message, with no commas, semicolons or line breaks.</summary>
        public string detail { get; set; }
    }

    /// <summary>What a device sent in one interval of about a second, or why it has no count.</summary>
    public class DeviceReport
    {
        /// <summary>The device's name.</summary>
        public string Device { get; set; }
        /// <summary>What is counted: messages, frames.</summary>
        public string Measure { get; set; }
        /// <summary>Items sent in the interval.</summary>
        public long Count { get; set; }
        /// <summary>The interval's length, by a stopwatch: intervals follow one another with no gap.</summary>
        public double Seconds { get; set; }
        /// <summary>Whether the device sent before this interval began, or has its error: the interval it first sends in
        /// is not settled, as it sent for only part of it.</summary>
        public bool Settled { get; set; }
        /// <summary>Why the device has no count; null once it has sent its first item.</summary>
        public string Error { get; set; }
    }

    /// <summary>A rig kind's check, its task file: how long the counted devices are counted.</summary>
    public class PreflightTask
    {
        /// <summary>Seconds the counted devices are counted in each check, 1 to 45: the count's limit (countSeconds + 5) then stays well inside RunChecks' 60 s deadline.</summary>
        public double CountSeconds { get; set; }

        /// <summary>The task file's text read, or an exception naming the field it refuses: an unknown key, a count outside 1 to 45 s.</summary>
        public static PreflightTask Parse(string text)
        {
            var task = new DeserializerBuilder().WithNamingConvention(CamelCaseNamingConvention.Instance).Build()
                .Deserialize<PreflightTask>(text ?? string.Empty);
            if (task == null) throw new InvalidDataException("The preflight's task file is empty: give countSeconds.");
            if (!(task.CountSeconds >= 1 && task.CountSeconds <= 45))
                throw new InvalidDataException("The preflight's task file has countSeconds " + task.CountSeconds.ToString(CultureInfo.InvariantCulture) + ": give 1 to 45.");
            return task;
        }
    }

    /// <summary>A check begun by the Check command: on CheckStarted, once per check, for the workflow's own parts.</summary>
    public class CheckStarted
    {
        /// <summary>The check's id, its start as yyyyMMdd-HHmmss.</summary>
        public string Id { get; set; }
        /// <summary>The check's folder, ChecksFolder\Id\, ending in a separator: every file of the check goes in it.</summary>
        public string Folder { get; set; }
        /// <summary>The names of the devices checked, in rig.yml's order; every device for an empty command.</summary>
        public string[] Devices { get; set; }
        /// <summary>Those devices' rig.yml kinds, such as projector: a part runs when its kind is here.</summary>
        public string[] Kinds { get; set; }
    }

    /// <summary>A workflow part of a check that has ended, its file closed: into CheckPartDone.</summary>
    public class CheckPartDone
    {
        /// <summary>The check's id, from its CheckStarted.</summary>
        public string Id { get; set; }
        /// <summary>The part's rig.yml kind, as PartKinds names it, such as speakerArray.</summary>
        public string Kind { get; set; }
    }

    /// <summary>The check's news: the check metric's text, and the check when it has just started.</summary>
    public class CheckState
    {
        /// <summary>The check metric: running &lt;Id&gt; &lt;parts left&gt;, then done &lt;Id&gt;.</summary>
        public string Metric { get; set; }
        /// <summary>The check, on the state that starts it; else null.</summary>
        public CheckStarted Started { get; set; }
    }

    static class Preflight
    {
        public static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        public static HashSet<string> Kinds(string kinds)
        {
            return new HashSet<string>(Names(kinds));
        }

        // Names separated by commas, each trimmed, the empty ones dropped, in their order.
        public static List<string> Names(string text)
        {
            return (text ?? string.Empty).Split(',').Select(k => k.Trim()).Where(k => k.Length > 0).Distinct().ToList();
        }

        // An error's message for a CSV field and the devices metric: no commas, semicolons, quotes or line breaks.
        public static string Clean(string message)
        {
            return Regex.Replace((message ?? string.Empty).Replace("\"", "'"), "[,;\\s]+", " ").Trim();
        }

        public static string Pascal(string name)
        {
            return name.Length == 0 ? name : char.ToUpperInvariant(name[0]) + name.Substring(1);
        }
    }

    /// <summary>The rig.yml devices a preflight covers, in the order of Kinds and each kind's entries in rig.yml's order.</summary>
    [Combinator]
    [WorkflowElementCategory(ElementCategory.Transform)]
    [Description("The devices of the kinds named in rig.yml (the input: ReadLabRig's LabRig), kind by kind in the order of Kinds and each kind's entries in rig.yml's order, as one array: the preflight's rows.")]
    public class PreflightDevices
    {
        /// <summary>Every kind a preflight lists, in its order.</summary>
        public static readonly string[] AllKinds = { "behaviorBoard", "timestampGeneratorGen3", "stepperDriver", "licketySplit", "camera", "microphone", "ledArena", "speakerArray", "projector" };

        /// <summary>The kinds listed but not counted, separated by commas: each is checked by a workflow part only (the speakers'
        /// bursts, an LED arena's tiles lit for its camera), from the file the part writes. NotCounted's default.</summary>
        public const string NotCountedKinds = "ledArena,speakerArray";

        /// <summary>The rig.yml keys to list, separated by commas.</summary>
        [Description("The rig.yml keys to list, separated by commas.")]
        public string Kinds { get; set; } = string.Join(",", AllKinds);

        /// <summary>The devices of each rig.</summary>
        public IObservable<PreflightDevice[]> Process(IObservable<LabRig> source)
        {
            return source.Select(rig => List(rig, Kinds).ToArray());
        }

        /// <summary>The rig's devices of the kinds named.</summary>
        public static List<PreflightDevice> List(LabRig rig, string kinds)
        {
            var devices = new List<PreflightDevice>();
            foreach (var kind in Preflight.Kinds(kinds))
            {
                switch (kind)
                {
                    case "behaviorBoard": devices.AddRange(Each(kind, rig.BehaviorBoard, "messages")); break;
                    case "timestampGeneratorGen3": devices.AddRange(Each(kind, rig.TimestampGeneratorGen3, "messages")); break;
                    case "stepperDriver": devices.AddRange(Each(kind, rig.StepperDriver, "messages")); break;
                    case "licketySplit": devices.AddRange(Each(kind, rig.LicketySplit, "messages")); break;
                    case "camera": devices.AddRange(Each(kind, rig.Camera, "frames")); break;
                    case "microphone": devices.AddRange(Each(kind, rig.Microphone, "buffers")); break;
                    case "ledArena": devices.AddRange(Each(kind, rig.LedArena, "tiles")); break;
                    case "speakerArray": if (rig.SpeakerArray != null) devices.Add(Device(kind, Preflight.Pascal(kind), "sounds")); break;
                    case "projector": if (rig.Projector != null) devices.Add(Device(kind, Preflight.Pascal(kind), "frames")); break;
                    default: throw new InvalidOperationException("PreflightDevices' Kinds names '" + kind + "', which is not one of " + string.Join(", ", AllKinds) + ".");
                }
            }
            return devices;
        }

        static IEnumerable<PreflightDevice> Each<T>(string kind, Dictionary<string, T> entries, string measure)
        {
            if (entries == null) yield break;
            foreach (var entry in entries) yield return Device(kind, Preflight.Pascal(kind) + "-" + Preflight.Pascal(entry.Key), measure);
        }

        static PreflightDevice Device(string kind, string name, string measure)
        {
            return new PreflightDevice { Kind = kind, Name = name, Measure = measure };
        }
    }

    /// <summary>
    /// A device piece's data as the preflight's ticks, one per item: a device is known to work from its first item, never
    /// from being tapped. Into DeviceTicks, which PreflightChecks declares.
    /// </summary>
    [Combinator]
    [WorkflowElementCategory(ElementCategory.Transform)]
    [Description("A device's data (its Name.Data) as the preflight's ticks, one per item. Multicast into DeviceTicks.")]
    public class PreflightTap
    {
        /// <summary>The device's name, as rig.yml's entry gives it, such as Camera-Face.</summary>
        [Description("The device's name, as rig.yml's entry gives it, such as Camera-Face.")]
        public string Device { get; set; }

        /// <summary>The ticks of the device's data.</summary>
        public IObservable<DeviceTick> Process<TSource>(IObservable<TSource> source)
        {
            return Observable.Defer(() =>
            {
                var tick = new DeviceTick { Device = Device };
                // Never completes: Bonsai 2.9 passes a multicast source's completion on to DeviceTicks, so one device's
                // data ending (ZapitCameraView on a rig with no Zapit camera, 4 Dec 2026) closed every device's ticks.
                return source.Select(_ => tick).Concat(Observable.Never<DeviceTick>());
            });
        }
    }

    /// <summary>
    /// Each counted device's report about once a second, from the ticks: the items it sent in that interval, or, for a
    /// device rig.yml has that has sent nothing within OpenSeconds, its error, until its first item. A device's reports are
    /// settled from the first interval that began after its first item: the interval it started in has its count over the
    /// whole interval's seconds, so it read low (a behaviour box, 14 Dec 2026: a check sent at Ready counted Camera-Overhead at
    /// 47 frames/s on a 50 Hz trigger, every time; 3 s later, 50).
    /// </summary>
    [Combinator]
    [WorkflowElementCategory(ElementCategory.Combinator)]
    [Description("Each counted device's report once a second from the ticks: items sent in the interval, or an error for a device rig.yml has that has sent nothing yet.")]
    public class DeviceReports
    {
        /// <summary>Kinds with nothing to count, judged from a workflow part's file.</summary>
        [Description("Kinds with nothing to count, judged from a workflow part's file.")]
        public string NotCounted { get; set; } = PreflightDevices.NotCountedKinds;

        /// <summary>Seconds after which a device that has sent nothing is reported with its error.</summary>
        [Description("Seconds after which a device that has sent nothing is reported with its error.")]
        public double OpenSeconds { get; set; } = 5;

        /// <summary>The reports.</summary>
        public IObservable<DeviceReport> Process(IObservable<PreflightDevice[]> devices, IObservable<DeviceTick> ticks)
        {
            var skip = Preflight.Kinds(NotCounted);
            var open = TimeSpan.FromSeconds(OpenSeconds);
            return Observable.Create<DeviceReport>(observer =>
            {
                var gate = new object();
                var clock = Stopwatch.StartNew();
                var last = TimeSpan.Zero;
                PreflightDevice[] list = null;
                var counts = new Dictionary<string, long>();
                var seen = new HashSet<string>();
                var seenBefore = new HashSet<string>();  // seen by the start of the interval being reported
                var listed = devices.Take(1).Subscribe(l => { lock (gate) list = l.Where(d => !skip.Contains(d.Kind)).ToArray(); }, observer.OnError);
                var heard = ticks.Subscribe(t =>
                {
                    lock (gate)
                    {
                        seen.Add(t.Device);
                        long n;
                        counts.TryGetValue(t.Device, out n);
                        counts[t.Device] = n + 1;
                    }
                }, observer.OnError);
                var reported = Observable.Interval(TimeSpan.FromSeconds(1)).Subscribe(_ =>
                {
                    var reports = new List<DeviceReport>();
                    lock (gate)
                    {
                        if (list == null) return;
                        var now = clock.Elapsed;
                        foreach (var device in list)
                        {
                            long count;
                            counts.TryGetValue(device.Name, out count);
                            counts[device.Name] = 0;
                            var report = new DeviceReport { Device = device.Name, Measure = device.Measure, Count = count, Seconds = (now - last).TotalSeconds };
                            if (seenBefore.Contains(device.Name)) report.Settled = true;
                            else if (!seen.Contains(device.Name) && now >= open)
                            {
                                report.Settled = true;
                                report.Error = Preflight.Clean("rig.yml has " + device.Name + " but nothing has come from it in " +
                                    open.TotalSeconds.ToString(Preflight.Invariant) + " s: the rig list has no such device or it sends nothing");
                            }
                            reports.Add(report);
                        }
                        last = now;
                        seenBefore.UnionWith(seen);
                    }
                    foreach (var report in reports) observer.OnNext(report);
                });
                return new CompositeDisposable(listed, heard, reported);
            });
        }
    }

    /// <summary>
    /// The devices metric, once a second once every counted device has sent or has its error: each counted device in
    /// list order as Device measure rate (per second over the last second) or Device error detail, joined by ;.
    /// </summary>
    [Combinator]
    [WorkflowElementCategory(ElementCategory.Combinator)]
    [Description("Each counted device's rate over the last second, or its error, once a second once every counted device has sent or has its error.")]
    public class DeviceRates
    {
        /// <summary>Kinds with nothing to count, left out of the metric.</summary>
        [Description("Kinds with nothing to count, left out of the metric.")]
        public string NotCounted { get; set; } = PreflightDevices.NotCountedKinds;

        /// <summary>The devices metric's text.</summary>
        public IObservable<string> Process(IObservable<PreflightDevice[]> devices, IObservable<DeviceReport> reports)
        {
            var skip = Preflight.Kinds(NotCounted);
            return Observable.Create<string>(observer =>
            {
                var gate = new object();
                PreflightDevice[] list = null;
                var latest = new Dictionary<string, DeviceReport>();
                var listed = devices.Take(1).Subscribe(l => { lock (gate) list = l.Where(d => !skip.Contains(d.Kind)).ToArray(); }, observer.OnError);
                var heard = reports.Subscribe(r => { lock (gate) latest[r.Device] = r; }, observer.OnError);
                var ticks = Observable.Interval(TimeSpan.FromSeconds(1)).Subscribe(_ =>
                {
                    string text;
                    lock (gate)
                    {
                        DeviceReport report;
                        if (list == null || !list.All(d => latest.TryGetValue(d.Name, out report) && report.Settled)) return;
                        text = string.Join(";", list.Select(d => Entry(d, latest[d.Name])));
                    }
                    observer.OnNext(text);
                });
                return new CompositeDisposable(listed, heard, ticks);
            });
        }

        static string Entry(PreflightDevice device, DeviceReport report)
        {
            if (report.Error != null) return device.Name + " error " + report.Error;
            var rate = report.Seconds > 0 ? report.Count / report.Seconds : 0;
            return device.Name + " " + report.Measure + " " + rate.ToString("0.#", Preflight.Invariant);
        }
    }

    /// <summary>
    /// The checks, one at a time, each started by the Check command (its text the device names separated by commas, empty
    /// for every device) and taken whenever the controller takes commands, with no Go. Each check gets its own folder,
    /// ChecksFolder\&lt;Id&gt;\, with check.json ({Id, Devices, Full}) written at its start, then its CheckStarted. Its parts:
    /// Counting, every counted device it names summed over one shared window of the task file's countSeconds from the
    /// device reports, and each workflow part whose kind is in both PartKinds and the check's kinds, done on its
    /// CheckPartDone. When every part has ended, or at DeadlineSeconds with an error row for each part that has not,
    /// raw.csv (device,measure,value,detail) is written whole, once, and the check metric says done. A Check while
    /// one runs, or naming a device rig.yml does not have, is dropped with a stderr line; the metric never says so.
    /// </summary>
    [Combinator]
    [WorkflowElementCategory(ElementCategory.Combinator)]
    [Description("Runs each Check command's check: its folder and check.json, CheckStarted, the counted devices summed over one countSeconds window, each workflow part awaited (PartKinds), then raw.csv written whole and the check metric's done.")]
    public class RunChecks
    {
        /// <summary>The folder each check's own folder is made in.</summary>
        [Description("The folder each check's own folder (its Id) is made in.")]
        public string ChecksFolder { get; set; }

        /// <summary>The rig kind's task file, read at each check.</summary>
        [Description("The rig kind's task file (countSeconds), read at each check.")]
        public string TaskPath { get; set; }

        /// <summary>The rig.yml kinds the workflow has a part for, separated by commas; each reports on CheckPartDone.</summary>
        [Description("The rig.yml kinds the workflow has a part for, separated by commas, such as microphone,speakerArray,projector; empty for none. Each reports its end on CheckPartDone.")]
        public string PartKinds { get; set; } = string.Empty;

        /// <summary>Kinds with nothing to count.</summary>
        [Description("Kinds with nothing to count.")]
        public string NotCounted { get; set; } = PreflightDevices.NotCountedKinds;

        /// <summary>Seconds after a check's start at which a part that has not ended gets an error row and the check is done.</summary>
        [Description("Seconds after a check's start at which a part that has not ended gets an error row and the check is done.")]
        public double DeadlineSeconds { get; set; } = 60;

        /// <summary>The header of raw.csv.</summary>
        public const string Header = "device,measure,value,detail";

        /// <summary>The checks' states: the metric as each part ends, and each check as it starts.</summary>
        public IObservable<CheckState> Process(IObservable<PreflightDevice[]> devices, IObservable<DeviceReport> reports, IObservable<string> commands, IObservable<CheckPartDone> partsDone)
        {
            return Observable.Create<CheckState>(observer =>
            {
                var parts = Preflight.Names(PartKinds);
                var unknown = parts.Where(k => !PreflightDevices.AllKinds.Contains(k)).ToArray();
                if (unknown.Length > 0)
                {
                    observer.OnError(new InvalidOperationException("PreflightChecks' PartKinds names " + string.Join(", ", unknown) + ", which is not one of " + string.Join(", ", PreflightDevices.AllKinds) + "."));
                    return Disposable.Empty;
                }
                var runner = new Runner(this, parts, Preflight.Kinds(NotCounted), observer);
                return new CompositeDisposable(
                    devices.Take(1).Subscribe(runner.Listed, observer.OnError),
                    reports.Subscribe(runner.Reported, observer.OnError),
                    commands.Subscribe(runner.Command, observer.OnError),
                    partsDone.Subscribe(runner.PartDone, observer.OnError),
                    runner);
            });
        }

        // One device's count in the running check.
        class Tally
        {
            public PreflightDevice Device;
            public long Count;
            public double Seconds;
            public string Measure;
            public string Error;
            public bool Done;
        }

        class Check
        {
            public CheckStarted Started;
            public double Window;
            public double Deadline;
            public List<Tally> Counted;
            public bool Counting;
            public List<string> Waiting;
            public List<PreflightRow> Late = new List<PreflightRow>();
            public CompositeDisposable Timers = new CompositeDisposable();
        }

        // Every change under one lock, the states given under it too, so the metric is never seen out of order.
        class Runner : IDisposable
        {
            readonly RunChecks settings;
            readonly List<string> parts;
            readonly HashSet<string> skip;
            readonly IObserver<CheckState> observer;
            readonly object gate = new object();
            readonly Dictionary<string, string> errors = new Dictionary<string, string>();
            PreflightDevice[] list;
            Check check;
            string lastId;
            bool ended;

            public Runner(RunChecks settings, List<string> parts, HashSet<string> skip, IObserver<CheckState> observer)
            {
                this.settings = settings;
                this.parts = parts;
                this.skip = skip;
                this.observer = observer;
            }

            public void Listed(PreflightDevice[] devices)
            {
                lock (gate) list = devices;
            }

            public void Reported(DeviceReport report)
            {
                lock (gate)
                {
                    // A device's latest error: one that has since sent its first item has none.
                    if (report.Error != null) errors[report.Device] = report.Error;
                    else errors.Remove(report.Device);
                    // A device not yet settled sends count 0 with no error: it is not counted, so a check at Ready never
                    // records a slow camera as frames 0 (ClaudioVisual, #77)
                    if (ended || check == null || !check.Counting || !report.Settled) return;
                    var tally = check.Counted.FirstOrDefault(t => t.Device.Name == report.Device);
                    if (tally == null || tally.Done) return;
                    if (report.Error != null)
                    {
                        tally.Error = report.Error;
                        tally.Done = true;
                    }
                    else
                    {
                        tally.Count += report.Count;
                        tally.Seconds += report.Seconds;
                        tally.Measure = report.Measure;
                        tally.Done = tally.Seconds >= check.Window;
                    }
                    if (check.Counted.All(t => t.Done)) EndCounting(check);
                }
            }

            public void Command(string text)
            {
                lock (gate)
                {
                    if (ended) return;
                    if (check != null) { Drop(text, "check " + check.Started.Id + " is running"); return; }
                    if (list == null) { Drop(text, "rig.yml's devices are not listed yet"); return; }
                    var names = Preflight.Names(text);
                    var missing = names.Where(n => !list.Any(d => d.Name == n)).ToArray();
                    if (missing.Length > 0)
                    {
                        Drop(text, "rig.yml has no " + string.Join(", ", missing) + "; its devices are " + string.Join(", ", list.Select(d => d.Name)));
                        return;
                    }
                    try { Start(names); }
                    catch (Exception error) { Fail(error); }
                }
            }

            public void PartDone(CheckPartDone done)
            {
                lock (gate)
                {
                    if (ended || done == null || check == null || done.Id != check.Started.Id || !check.Waiting.Remove(done.Kind)) return;
                    Console.Error.WriteLine("preflight: check " + done.Id + " part " + Preflight.Pascal(done.Kind) + " done");
                    Next(check);
                }
            }

            void Drop(string text, string why)
            {
                Console.Error.WriteLine("preflight: Check '" + text + "' dropped: " + why);
            }

            void Start(List<string> names)
            {
                if (string.IsNullOrWhiteSpace(settings.ChecksFolder)) throw new InvalidOperationException("PreflightChecks has no ChecksFolder: give the folder each check's folder is made in.");
                var task = PreflightTask.Parse(File.ReadAllText(settings.TaskPath));
                var chosen = list.Where(d => names.Count == 0 || names.Contains(d.Name)).ToArray();
                var id = DateTime.Now.ToString("yyyyMMdd-HHmmss", Preflight.Invariant);
                // Two checks within a second: the second takes the next free second, so a folder is never reused.
                while (lastId != null && string.CompareOrdinal(id, lastId) <= 0)
                    id = DateTime.ParseExact(lastId, "yyyyMMdd-HHmmss", Preflight.Invariant).AddSeconds(1).ToString("yyyyMMdd-HHmmss", Preflight.Invariant);
                lastId = id;
                var folder = Path.Combine(Path.GetFullPath(settings.ChecksFolder), id) + Path.DirectorySeparatorChar;
                Directory.CreateDirectory(folder);
                var started = new CheckStarted
                {
                    Id = id,
                    Folder = folder,
                    Devices = chosen.Select(d => d.Name).ToArray(),
                    Kinds = chosen.Select(d => d.Kind).Distinct().ToArray(),
                };
                File.WriteAllText(Path.Combine(folder, "check.json"), new Newtonsoft.Json.Linq.JObject
                {
                    ["Id"] = id,
                    ["Devices"] = new Newtonsoft.Json.Linq.JArray(started.Devices),
                    ["Full"] = names.Count == 0,
                }.ToString(Newtonsoft.Json.Formatting.None));
                var running = new Check
                {
                    Started = started,
                    Window = task.CountSeconds,
                    Deadline = settings.DeadlineSeconds,
                    Counted = chosen.Where(d => !skip.Contains(d.Kind)).Select(d => new Tally { Device = d }).ToList(),
                    Waiting = parts.Where(k => started.Kinds.Contains(k)).ToList(),
                };
                running.Counting = running.Counted.Count > 0;
                // A device whose latest report is its error has that error as its row at once.
                foreach (var tally in running.Counted)
                {
                    string error;
                    if (errors.TryGetValue(tally.Device.Name, out error)) { tally.Error = error; tally.Done = true; }
                }
                check = running;
                Console.Error.WriteLine("preflight: check " + id + " started: " + string.Join(",", started.Devices));
                running.Timers.Add(Observable.Timer(TimeSpan.FromSeconds(running.Deadline)).Subscribe(_ => Deadline(running)));
                running.Timers.Add(Observable.Timer(TimeSpan.FromSeconds(task.CountSeconds + 5)).Subscribe(_ => CountLimit(running)));
                if (running.Counting && running.Counted.All(t => t.Done)) running.Counting = false;
                Next(running, started);
            }

            // The counting's limit, the window and 5 s: each device not yet done keeps what it has, or has its error.
            void CountLimit(Check running)
            {
                lock (gate)
                {
                    if (ended || check != running || !running.Counting) return;
                    foreach (var tally in running.Counted.Where(t => !t.Done && t.Measure == null))
                        tally.Error = "it sent no report in " + (running.Window + 5).ToString(Preflight.Invariant) + " s";
                    EndCounting(running);
                }
            }

            void Deadline(Check running)
            {
                lock (gate)
                {
                    if (ended || check != running) return;
                    var detail = "its part did not finish";
                    if (running.Counting)
                    {
                        foreach (var tally in running.Counted.Where(t => !t.Done)) tally.Error = detail;
                        running.Counting = false;
                    }
                    foreach (var kind in running.Waiting)
                    {
                        Console.Error.WriteLine("preflight: check " + running.Started.Id + " part " + Preflight.Pascal(kind) + " did not finish in " + running.Deadline.ToString(Preflight.Invariant) + " s");
                        foreach (var device in list.Where(d => d.Kind == kind && running.Started.Devices.Contains(d.Name)))
                            running.Late.Add(Row(device.Name, "error", string.Empty, detail));
                    }
                    running.Waiting.Clear();
                    Next(running);
                }
            }

            void EndCounting(Check running)
            {
                running.Counting = false;
                Next(running);
            }

            // The metric after a part ends, or, with none left, raw.csv and done; with the check on its first state.
            void Next(Check running, CheckStarted started = null)
            {
                if (running.Counting || running.Waiting.Count > 0)
                {
                    observer.OnNext(new CheckState { Metric = Running(running), Started = started });
                    return;
                }
                var rows = running.Counted.SelectMany(Rows).Concat(running.Late).ToList();
                var folder = running.Started.Folder;
                try
                {
                    var text = Header + Environment.NewLine + string.Concat(rows.Select(r => r.device + "," + r.measure + "," + r.value + "," + r.detail + Environment.NewLine));
                    var temporary = Path.Combine(folder, "raw.csv.tmp");
                    File.WriteAllText(temporary, text);
                    File.Move(temporary, Path.Combine(folder, "raw.csv"));
                }
                catch (Exception error) { Fail(error); return; }
                foreach (var row in rows) Console.Error.WriteLine("preflight: " + row.device + " " + row.measure + " " + row.value + " " + row.detail);
                running.Timers.Dispose();
                check = null;
                Console.Error.WriteLine("preflight: check " + running.Started.Id + " done");
                observer.OnNext(new CheckState { Metric = "done " + running.Started.Id, Started = started });
            }

            static IEnumerable<PreflightRow> Rows(Tally tally)
            {
                var name = tally.Device.Name;
                if (tally.Error != null) return new[] { Row(name, "error", string.Empty, Preflight.Clean(tally.Error)) };
                return new[]
                {
                    Row(name, tally.Measure, tally.Count.ToString(Preflight.Invariant), string.Empty),
                    Row(name, "seconds", tally.Seconds.ToString("0.###", Preflight.Invariant), string.Empty),
                };
            }

            // running <Id> <parts left>: Counting first, then the workflow's parts in rig.yml kind order.
            static string Running(Check running)
            {
                var left = new List<string>();
                if (running.Counting) left.Add("Counting");
                left.AddRange(PreflightDevices.AllKinds.Where(running.Waiting.Contains).Select(Preflight.Pascal));
                return "running " + running.Started.Id + " " + string.Join(",", left);
            }

            void Fail(Exception error)
            {
                ended = true;
                if (check != null) check.Timers.Dispose();
                observer.OnError(error);
            }

            public void Dispose()
            {
                lock (gate)
                {
                    ended = true;
                    if (check != null) check.Timers.Dispose();
                }
            }
        }

        static PreflightRow Row(string device, string measure, string value, string detail)
        {
            return new PreflightRow { device = device, measure = measure, value = value, detail = detail };
        }
    }

    /// <summary>The checks for a workflow part: those whose devices include one of its kind.</summary>
    [Combinator]
    [WorkflowElementCategory(ElementCategory.Condition)]
    [Description("Passes each check (CheckStarted) whose devices include one of Kind, the part's rig.yml kind.")]
    public class ChecksOfKind
    {
        /// <summary>The part's rig.yml kind, such as projector.</summary>
        [Description("The part's rig.yml kind, such as projector.")]
        public string Kind { get; set; }

        /// <summary>The checks that hold the kind.</summary>
        public IObservable<CheckStarted> Process(IObservable<CheckStarted> source)
        {
            return source.Where(c => c.Kinds != null && c.Kinds.Contains(Kind));
        }
    }

    /// <summary>The checks the states start, for CheckStarted.</summary>
    [Combinator]
    [WorkflowElementCategory(ElementCategory.Transform)]
    [Description("The check each state starts, for CheckStarted.")]
    public class StartedChecks
    {
        /// <summary>Each state's check, where it starts one.</summary>
        public IObservable<CheckStarted> Process(IObservable<CheckState> source)
        {
            return source.Where(s => s.Started != null).Select(s => s.Started);
        }
    }

    /// <summary>
    /// A workflow part's end, for CheckPartDone: once the part's output (its writer's) has completed and CloseSeconds
    /// more have passed, so its file is closed, the check's Id with Kind; then completes. Use it once per check, inside
    /// the part's SelectMany: wired straight into the CheckPartDone subject, its completion would end that subject and
    /// every later check's parts would end at the deadline.
    /// </summary>
    [Combinator]
    [WorkflowElementCategory(ElementCategory.Combinator)]
    [Description("The part's CheckPartDone (the check's Id, Kind) CloseSeconds after the part's output completes, so its file is closed. Inputs: the part's output, the check.")]
    public class PartDone
    {
        /// <summary>The part's rig.yml kind, as PartKinds names it.</summary>
        [Description("The part's rig.yml kind, as PartKinds names it, such as speakerArray.")]
        public string Kind { get; set; }

        /// <summary>Seconds after the part's output completes before it is said done.</summary>
        [Description("Seconds after the part's output completes before it is said done, for its writer to close its file.")]
        public double CloseSeconds { get; set; } = 1;

        /// <summary>One CheckPartDone, then completes.</summary>
        public IObservable<CheckPartDone> Process<TSource>(IObservable<TSource> part, IObservable<CheckStarted> check)
        {
            return Observable.Defer(() =>
            {
                var kind = Kind;
                var close = TimeSpan.FromSeconds(CloseSeconds);
                return Observable.CombineLatest(check.Take(1), part.LastOrDefaultAsync(), (c, _) => c)
                    .Delay(close)
                    .Select(c => new CheckPartDone { Id = c.Id, Kind = kind });
            });
        }
    }
}
