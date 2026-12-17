using Bonsai;
using Bonsai.Expressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NetMQ;
using NetMQ.Sockets;
using Newtonsoft.Json.Linq;
using CoenRigs.Control;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using System.Security;
using System.Threading;
using System.Xml;

namespace CoenRigs.Devices.Tests
{
    [TestClass]
    public class PreflightChecksTests
    {
        [TestMethod]
        public void TheRowsAreRigYmlsDevicesInKindOrder()
        {
            var rig = LabRigTests.Deserialize(
                "camera:\n  overhead: { discriminatorType: SpinnakerCamera, serialNumber: '1' }\n" +
                "  zapit: { discriminatorType: PylonCamera, serialNumber: '2', pfsPath: calibration/Zapit-Experiment.pfs }\nbehaviorBoard:\n  main: { portName: COM1 }\n" +
                "stepperDriver:\n  a: { portName: COM2 }\nmicrophone:\n  ultraMic: { deviceName: Mic }\n");
            var rows = PreflightDevices.List(rig, string.Join(",", PreflightDevices.AllKinds));
            CollectionAssert.AreEqual(new[] { "BehaviorBoard-Main", "StepperDriver-A", "Camera-Overhead", "Camera-Zapit", "Microphone-UltraMic" }, rows.Select(d => d.Name).ToArray());
            CollectionAssert.AreEqual(new[] { "messages", "messages", "frames", "frames", "buffers" }, rows.Select(d => d.Measure).ToArray());
        }

        // An LED arena is a preflight kind, after the microphones, each entry a row of tiles, and no counted device: its
        // Arduino sends only when commanded, so a workflow part lights each tile for the arena's camera (16 Dec 2026).
        [TestMethod]
        public void AnLedArenaIsARowOfTilesThatIsNotCounted()
        {
            var rig = LabRigTests.Deserialize(
                "ledArena:\n  main: { portName: COM11, ledCount: 32, camera: Camera-Overhead }\nmicrophone:\n  ultraMic: { deviceName: Mic }\n");
            var rows = PreflightDevices.List(rig, string.Join(",", PreflightDevices.AllKinds));
            CollectionAssert.AreEqual(new[] { "Microphone-UltraMic", "LedArena-Main" }, rows.Select(d => d.Name).ToArray());
            CollectionAssert.AreEqual(new[] { "buffers", "tiles" }, rows.Select(d => d.Measure).ToArray());
            Assert.AreEqual("ledArena", rows[1].Kind);
            foreach (var notCounted in new[] { new DeviceReports().NotCounted, new DeviceRates().NotCounted, new RunChecks().NotCounted })
                CollectionAssert.AreEqual(new[] { "ledArena", "speakerArray" }, notCounted.Split(','));
        }

        [TestMethod]
        public void TheTaskFileGivesTheCount()
        {
            Assert.AreEqual(5, PreflightTask.Parse("# written before the launch\ncountSeconds: 5\n").CountSeconds);
        }

        [DataTestMethod]
        [DataRow("countSeconds: 5\nseconds: 5\n", "seconds")]
        [DataRow("countSeconds: 0\n", "give 1 to 45")]
        [DataRow("countSeconds: 5\nquestions: {}\n", "questions")]
        public void TheTaskFileRefusesWhatItDoesNotKnow(string text, string message)
        {
            var error = Assert.ThrowsException<Exception>(() =>
            {
                try { PreflightTask.Parse(text); }
                catch (Exception e) { throw new Exception(e.Message + " " + (e.InnerException == null ? "" : e.InnerException.Message)); }
            });
            StringAssert.Contains(error.Message, message);
        }

        [TestMethod]
        public void ADeviceTheRunDoesNotOpenStillHasItsRow()
        {
            var devices = new[]
            {
                new PreflightDevice { Kind = "behaviorBoard", Name = "BehaviorBoard-Main", Measure = "messages" },
                new PreflightDevice { Kind = "licketySplit", Name = "LicketySplit-Left", Measure = "messages" },
            };
            var ticks = new Subject<DeviceTick>();
            var reports = new DeviceReports { OpenSeconds = 0 }.Process(Observable.Return(devices), ticks)
                .Do(_ => ticks.OnNext(new DeviceTick { Device = "BehaviorBoard-Main" }))
                .Take(6).ToList().Wait().Skip(4).ToList();  // the third interval: the board's first full one
            var board = reports.Single(r => r.Device == "BehaviorBoard-Main");
            var missing = reports.Single(r => r.Device == "LicketySplit-Left");
            Assert.IsTrue(board.Settled && board.Error == null && board.Count > 0);
            Assert.IsTrue(missing.Settled);
            StringAssert.Contains(missing.Error, "rig.yml has LicketySplit-Left but nothing has come from it");
        }

        // A behaviour box, 14 Dec 2026: a check sent at Ready counted the camera's first interval, which it sent in for only part
        // of, at the whole interval's seconds (47 frames/s on a 50 Hz trigger). That interval is not settled; the next is.
        [TestMethod]
        public void TheIntervalADeviceStartsInIsNotSettled()
        {
            var devices = new[] { new PreflightDevice { Kind = "camera", Name = "Camera-Overhead", Measure = "frames" } };
            var ticks = new Subject<DeviceTick>();
            var reports = new DeviceReports { OpenSeconds = 30 }.Process(Observable.Return(devices), ticks)
                .Do(_ => ticks.OnNext(new DeviceTick { Device = "Camera-Overhead" }))
                .Take(3).ToList().Wait();
            Assert.IsFalse(reports[0].Settled, "nothing sent yet");
            Assert.IsTrue(reports[1].Count > 0 && !reports[1].Settled, "the interval it started in is counted as settled");
            Assert.IsTrue(reports[2].Settled && reports[2].Error == null && reports[2].Count > 0);
        }

        // Tapped is not working: a device whose piece sends nothing has its error, as one the rig list lacks does.
        [TestMethod]
        public void ATappedDeviceThatSendsNothingHasItsError()
        {
            var devices = new[] { new PreflightDevice { Kind = "behaviorBoard", Name = "BehaviorBoard-Main", Measure = "messages" } };
            var ticks = new PreflightTap { Device = "BehaviorBoard-Main" }.Process(Observable.Never<int>());
            var report = new DeviceReports { OpenSeconds = 0 }.Process(Observable.Return(devices), ticks).Take(2).ToList().Wait().Last();
            Assert.IsTrue(report.Settled);
            Assert.IsNotNull(report.Error, "A device that sent nothing was reported as working.");
            StringAssert.Contains(report.Error, "nothing has come from it");
        }

        // A tap whose data ends does not end: Bonsai 2.9 passes a multicast source's completion on to DeviceTicks, which
        // every device shares (4 Dec 2026: ZapitCameraView, ending at once on a rig with no Zapit camera, closed them all).
        [TestMethod]
        public void ATapWhoseDataEndsStillTicksOncePerItemAndNeverCompletes()
        {
            var completed = false;
            var ticks = new System.Collections.Generic.List<DeviceTick>();
            using (new PreflightTap { Device = "Camera-Zapit" }.Process(Observable.Range(0, 3)).Subscribe(ticks.Add, () => completed = true))
            {
                Assert.AreEqual(3, ticks.Count, "one tick per item");
                Assert.IsTrue(ticks.All(t => t.Device == "Camera-Zapit"));
                Assert.IsFalse(completed, "the tap completed with its data, which would close DeviceTicks for every device");
            }
        }

        static readonly PreflightDevice Board = new PreflightDevice { Kind = "behaviorBoard", Name = "BehaviorBoard-Main", Measure = "messages" };
        static readonly PreflightDevice Speakers = new PreflightDevice { Kind = "speakerArray", Name = "SpeakerArray", Measure = "sounds" };

        /// <summary>RunChecks alone: the board reporting 10 messages each 0.2 s, commands and part ends sent by hand.</summary>
        sealed class Bench : IDisposable
        {
            public readonly string Root = Path.Combine(Path.GetTempPath(), "PreflightChecksTests", Guid.NewGuid().ToString("N"));
            public readonly Subject<string> Commands = new Subject<string>();
            public readonly Subject<CheckPartDone> Parts = new Subject<CheckPartDone>();
            readonly System.Collections.Generic.List<CheckState> states = new System.Collections.Generic.List<CheckState>();
            readonly IDisposable subscription;
            public Exception Error;

            public Bench(string partKinds, double deadlineSeconds = 60, int unsettled = 0, PreflightDevice[] devices = null)
            {
                Directory.CreateDirectory(Root);
                File.WriteAllText(Path.Combine(Root, "task.yml"), "countSeconds: 1\n");
                // The first `unsettled` reports are a device not yet heard from: count 0, no error, not settled
                var reports = Observable.Interval(TimeSpan.FromMilliseconds(200)).Select(i => i < unsettled
                    ? new DeviceReport { Device = Board.Name, Measure = Board.Measure, Count = 0, Seconds = 0.2 }
                    : new DeviceReport { Device = Board.Name, Measure = Board.Measure, Count = 10, Seconds = 0.2, Settled = true });
                var checks = new RunChecks { ChecksFolder = Path.Combine(Root, "checks"), TaskPath = Path.Combine(Root, "task.yml"), PartKinds = partKinds, DeadlineSeconds = deadlineSeconds };
                subscription = checks.Process(Observable.Return(devices ?? new[] { Board, Speakers }), reports, Commands, Parts)
                    .Subscribe(s => { lock (states) states.Add(s); }, e => Error = e);
            }

            public CheckState[] States { get { lock (states) return states.ToArray(); } }

            public string[] Metrics { get { return States.Select(s => s.Metric).ToArray(); } }

            public CheckStarted[] Started { get { return States.Where(s => s.Started != null).Select(s => s.Started).ToArray(); } }

            public void WaitFor(Func<bool> until, double seconds = 10)
            {
                var clock = Stopwatch.StartNew();
                while (!until())
                {
                    if (Error != null || clock.Elapsed > TimeSpan.FromSeconds(seconds))
                        Assert.Fail("Waited " + clock.Elapsed.TotalSeconds.ToString("0.0") + " s; metrics " + string.Join(" | ", Metrics) + (Error == null ? "" : "; error " + Error));
                    Thread.Sleep(50);
                }
            }

            public string[] Raw(string id) { return File.ReadAllLines(Path.Combine(Root, "checks", id, "raw.csv")); }

            public JObject CheckJson(string id) { return JObject.Parse(File.ReadAllText(Path.Combine(Root, "checks", id, "check.json"))); }

            public void Dispose()
            {
                subscription.Dispose();
                try { Directory.Delete(Root, true); } catch (IOException) { }
            }
        }

        // A check sent before a device has settled counts it from its first item, never its unsettled zeros (ClaudioVisual, #77).
        [TestMethod]
        [Timeout(15000)]
        public void ACheckBeforeADeviceSettlesCountsOnlyItsSettledReports()
        {
            using (var bench = new Bench("", unsettled: 3))
            {
                bench.Commands.OnNext("BehaviorBoard-Main");
                bench.WaitFor(() => bench.Metrics.Any(m => m.StartsWith("done ")));
                var raw = bench.Raw(bench.Started.Single().Id);
                var count = long.Parse(raw[1].Split(',')[2], System.Globalization.CultureInfo.InvariantCulture);
                var seconds = double.Parse(raw[2].Split(',')[2], System.Globalization.CultureInfo.InvariantCulture);
                Assert.AreEqual(seconds * 50, count, 1, "every second counted is a settled one, 10 messages each 0.2 s: " + string.Join(" | ", raw));
            }
        }

        // A check of a device that is not counted, alone: no Counting part, raw.csv its header only.
        [TestMethod]
        [Timeout(15000)]
        public void ACheckOfAnUncountedDeviceAloneHasNoCountingAndAHeaderOnlyRawFile()
        {
            using (var bench = new Bench(""))
            {
                bench.Commands.OnNext("SpeakerArray");
                bench.WaitFor(() => bench.Metrics.Any(m => m.StartsWith("done ")));
                var started = bench.Started.Single();
                CollectionAssert.AreEqual(new[] { "done " + started.Id }, bench.Metrics, "nothing to wait for: done at once");
                CollectionAssert.AreEqual(new[] { "SpeakerArray" }, started.Devices);
                CollectionAssert.AreEqual(new[] { "speakerArray" }, started.Kinds);
                StringAssert.EndsWith(started.Folder, started.Id + Path.DirectorySeparatorChar);
                CollectionAssert.AreEqual(new[] { RunChecks.Header }, bench.Raw(started.Id));
                var json = bench.CheckJson(started.Id);
                Assert.AreEqual(started.Id, (string)json["Id"]);
                Assert.IsFalse((bool)json["Full"]);
                CollectionAssert.AreEqual(new[] { "SpeakerArray" }, json["Devices"].Select(d => (string)d).ToArray());
            }
        }

        // A part of a kind in both PartKinds and the check's kinds is awaited; a part's end for another check counts for nothing.
        [TestMethod]
        [Timeout(15000)]
        public void APartIsAwaitedAndOneForAnotherCheckIsIgnored()
        {
            using (var bench = new Bench("microphone,speakerArray,projector"))
            {
                bench.Commands.OnNext(" SpeakerArray ");
                bench.WaitFor(() => bench.Started.Length == 1);
                var id = bench.Started[0].Id;
                Assert.AreEqual("running " + id + " SpeakerArray", bench.Metrics.Last());
                bench.Parts.OnNext(new CheckPartDone { Id = "20000101-000000", Kind = "speakerArray" });
                bench.Parts.OnNext(new CheckPartDone { Id = id, Kind = "projector" });
                Thread.Sleep(200);
                Assert.IsFalse(File.Exists(Path.Combine(bench.Root, "checks", id, "raw.csv")), "done before its part");
                bench.Parts.OnNext(new CheckPartDone { Id = id, Kind = "speakerArray" });
                bench.WaitFor(() => bench.Metrics.Last() == "done " + id);
                CollectionAssert.AreEqual(new[] { RunChecks.Header }, bench.Raw(id));
            }
        }

        // An LED arena's part is awaited as the speakers' is, its device never counted: alone, no Counting; in a full check,
        // Counting then LedArena, and raw.csv holds the counted board only.
        [TestMethod]
        [Timeout(15000)]
        public void AnLedArenaIsAPartNeverCounted()
        {
            var arena = new PreflightDevice { Kind = "ledArena", Name = "LedArena-Main", Measure = "tiles" };
            using (var bench = new Bench("ledArena", devices: new[] { Board, arena }))
            {
                bench.Commands.OnNext("LedArena-Main");
                bench.WaitFor(() => bench.Started.Length == 1);
                var id = bench.Started[0].Id;
                CollectionAssert.AreEqual(new[] { "ledArena" }, bench.Started[0].Kinds);
                Assert.AreEqual("running " + id + " LedArena", bench.Metrics.Last());
                bench.Parts.OnNext(new CheckPartDone { Id = id, Kind = "ledArena" });
                bench.WaitFor(() => bench.Metrics.Last() == "done " + id);
                CollectionAssert.AreEqual(new[] { RunChecks.Header }, bench.Raw(id));
                bench.Commands.OnNext("");
                bench.WaitFor(() => bench.Started.Length == 2);
                var full = bench.Started[1].Id;
                Assert.AreEqual("running " + full + " Counting,LedArena", bench.Metrics.First(m => m.Contains(full)));
                bench.WaitFor(() => bench.Metrics.Last() == "running " + full + " LedArena");
                bench.Parts.OnNext(new CheckPartDone { Id = full, Kind = "ledArena" });
                bench.WaitFor(() => bench.Metrics.Last() == "done " + full);
                Assert.IsFalse(bench.Raw(full).Any(l => l.StartsWith("LedArena-Main")), string.Join(" | ", bench.Raw(full)));
            }
        }

        // Every counted device over one window, a part awaited after it; a Check while one runs, or naming a device
        // rig.yml lacks, is dropped and the metric never says so.
        [TestMethod]
        [Timeout(15000)]
        public void AFullCheckCountsThenWaitsForItsPartAndDropsAStrayCheck()
        {
            using (var bench = new Bench("speakerArray"))
            {
                bench.Commands.OnNext("");
                bench.WaitFor(() => bench.Started.Length == 1);
                var id = bench.Started[0].Id;
                CollectionAssert.AreEqual(new[] { "behaviorBoard", "speakerArray" }, bench.Started[0].Kinds);
                Assert.AreEqual("running " + id + " Counting,SpeakerArray", bench.Metrics[0]);
                bench.Commands.OnNext("");
                bench.WaitFor(() => bench.Metrics.Last() == "running " + id + " SpeakerArray");
                bench.Parts.OnNext(new CheckPartDone { Id = id, Kind = "speakerArray" });
                bench.WaitFor(() => bench.Metrics.Last() == "done " + id);
                Assert.AreEqual(1, bench.Started.Length, "the Check sent while one ran started nothing");
                var raw = bench.Raw(id);
                CollectionAssert.AreEqual(new[] { RunChecks.Header, "BehaviorBoard-Main,messages", "BehaviorBoard-Main,seconds" },
                    raw.Select(l => l == RunChecks.Header ? l : string.Join(",", l.Split(',').Take(2))).ToArray(), string.Join(" | ", raw));
                Assert.IsTrue(double.Parse(raw[2].Split(',')[2], System.Globalization.CultureInfo.InvariantCulture) >= 1, raw[2]);
                Assert.IsTrue((bool)bench.CheckJson(id)["Full"]);
                bench.Commands.OnNext("Projector");
                Thread.Sleep(300);
                Assert.AreEqual(1, bench.Started.Length, "a name rig.yml lacks starts nothing");
                Assert.AreEqual("done " + id, bench.Metrics.Last());
            }
        }

        // A part that never reports: at the deadline its device has an error row and the check is done, so the next is taken.
        [TestMethod]
        [Timeout(15000)]
        public void ThePartDeadlineWritesAnErrorRowAndFreesTheNextCheck()
        {
            using (var bench = new Bench("speakerArray", deadlineSeconds: 2.5))
            {
                bench.Commands.OnNext("");
                bench.WaitFor(() => bench.Metrics.Any(m => m.StartsWith("done ")));
                var id = bench.Started[0].Id;
                var raw = bench.Raw(id);
                Assert.AreEqual("SpeakerArray,error,,its part did not finish", raw.Last(), string.Join(" | ", raw));
                Assert.AreEqual(4, raw.Length, "the board's two rows kept: " + string.Join(" | ", raw));
                bench.Commands.OnNext("BehaviorBoard-Main");
                bench.WaitFor(() => bench.Started.Length == 2 && bench.Metrics.Last() == "done " + bench.Started[1].Id);
                Assert.AreNotEqual(id, bench.Started[1].Id);
            }
        }

        /// <summary>
        /// Checks at Ready through the controller, as a rig's agent sends them, headless: no Go, the phase Ready throughout.
        /// The piece's microphone part is a 2 s timer; the board stand-in is counted for countSeconds 1.
        /// </summary>
        [TestMethod]
        [Timeout(40000)]
        public void ChecksRunAtReadyEachInItsOwnFolderAndDoneWaitsForThePart()
        {
            Harness("microphone", 55762, (ask, checks) =>
            {
                var clock = Stopwatch.StartNew();
                var full = checks("");
                var waited = clock.Elapsed;
                Assert.IsTrue(waited >= TimeSpan.FromSeconds(3), "done before the 2 s part and its 1 s close: " + waited);
                // The part awaited, before or after the counting ends (a device counts from its first item, ClaudioVisual #77)
                Assert.IsTrue(full.Metrics.Any(m => m.StartsWith("running " + full.Id + " ") && m.Contains("Microphone")), string.Join(" | ", full.Metrics));
                Assert.IsFalse(full.RawBeforeDone, "raw.csv was there before done");
                CollectionAssert.AreEqual(new[] { "BehaviorBoard-Main", "Microphone-UltraMic" }, full.Raw.Skip(1).Select(l => l.Split(',')[0]).Distinct().ToArray(), string.Join(" | ", full.Raw));
                Assert.IsTrue((bool)full.Json["Full"]);

                var retest = checks("BehaviorBoard-Main");
                Assert.AreNotEqual(full.Id, retest.Id);
                Assert.IsTrue(retest.Raw.Skip(1).All(l => l.StartsWith("BehaviorBoard-Main,")), string.Join(" | ", retest.Raw));
                Assert.IsFalse((bool)retest.Json["Full"]);
                CollectionAssert.AreEqual(new[] { "BehaviorBoard-Main" }, retest.Json["Devices"].Select(d => (string)d).ToArray());
                Assert.IsFalse(retest.Metrics.Any(m => m.Contains("Microphone")), "the retest waited for the microphone's part: " + string.Join(" | ", retest.Metrics));
            });
        }

        // Three checks in one session, the third naming only a device that is not counted (SpeakerArray, whose part the
        // piece does not have): each its own folder, check.json and raw.csv, each waiting only for its own parts.
        [TestMethod]
        [Timeout(60000)]
        public void ThreeChecksInOneSessionEachHaveTheirOwnFolderAndParts()
        {
            Harness("microphone", 55764, (ask, checks) =>
            {
                var full = checks("");
                // The part awaited, before or after the counting ends (a device counts from its first item, ClaudioVisual #77)
                Assert.IsTrue(full.Metrics.Any(m => m.StartsWith("running " + full.Id + " ") && m.Contains("Microphone")), string.Join(" | ", full.Metrics));
                CollectionAssert.AreEqual(new[] { "BehaviorBoard-Main", "Microphone-UltraMic", "SpeakerArray" }, full.Json["Devices"].Select(d => (string)d).ToArray());
                Assert.IsTrue((bool)full.Json["Full"]);

                var mic = checks("Microphone-UltraMic");
                // Counting may be over at once (the stand-in microphone sends nothing, so its error is its row): the part is awaited.
                Assert.IsTrue(mic.Metrics.Any(m => m.StartsWith("running " + mic.Id + " ") && m.EndsWith("Microphone")), string.Join(" | ", mic.Metrics));
                Assert.IsTrue(mic.Raw.Skip(1).All(l => l.StartsWith("Microphone-UltraMic,")), string.Join(" | ", mic.Raw));
                CollectionAssert.AreEqual(new[] { "Microphone-UltraMic" }, mic.Json["Devices"].Select(d => (string)d).ToArray());

                var speakers = checks("SpeakerArray");
                CollectionAssert.AreEqual(new[] { "done " + speakers.Id }, speakers.Metrics, "no Counting and no part: done at once");
                CollectionAssert.AreEqual(new[] { RunChecks.Header }, speakers.Raw);
                CollectionAssert.AreEqual(new[] { "SpeakerArray" }, speakers.Json["Devices"].Select(d => (string)d).ToArray());
                Assert.IsFalse((bool)speakers.Json["Full"]);

                var ids = new[] { full.Id, mic.Id, speakers.Id };
                Assert.AreEqual(3, ids.Distinct().Count(), string.Join(", ", ids));
                CollectionAssert.AreEqual(ids.OrderBy(i => i, StringComparer.Ordinal).ToArray(), ids, "Ids in order");
                Assert.IsFalse(full.Raw.Concat(mic.Raw).Any(l => l.Contains("did not finish")), "a deadline row");
            });
        }

        // The box: no workflow parts (PartKinds empty), so a rig.yml with a microphone is done on its count, no deadline row.
        [TestMethod]
        [Timeout(40000)]
        public void WithNoPartKindsACheckIsDoneOnItsCountThoughRigYmlListsAMicrophone()
        {
            Harness("", 55763, (ask, checks) =>
            {
                var clock = Stopwatch.StartNew();
                var full = checks("");
                Assert.IsTrue(clock.Elapsed < TimeSpan.FromSeconds(10), "Took " + clock.Elapsed);
                Assert.IsFalse(full.Raw.Any(l => l.Contains("did not finish")), string.Join(" | ", full.Raw));
                Assert.IsTrue(full.Raw.Any(l => l.StartsWith("Microphone-UltraMic,")), string.Join(" | ", full.Raw));
            });
        }

        sealed class Done
        {
            public string Id;
            public string[] Metrics;
            public string[] Raw;
            public JObject Json;
            public bool RawBeforeDone;
        }

        // Pieces\PreflightCheck.bonsai on a rig.yml with a board, a microphone and a speaker array (nothing reads its
        // speakers here: it is a row, never counted, and no part of the piece's), at Ready; checks(text) sends Check and
        // waits for its done, the phase Ready at every status read.
        static void Harness(string partKinds, int port, Action<Func<object, JObject>, Func<string, Done>> body)
        {
            var root = Path.Combine(Path.GetTempPath(), "PreflightChecksTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(root, Environment.MachineName));
            File.WriteAllText(Path.Combine(root, Environment.MachineName, "rig.yml"), "rootPath: C:\\nowhere\nrigId: D1\nbehaviorBoard:\n  main:\n    portName: COM97\nmicrophone:\n  ultraMic:\n    deviceName: Mic\n" +
                "speakerArray:\n  device:\n    sampleRate: 48000\n    channelCount: 2\n  speakers:\n" +
                "    left:\n      position: {azimuth: -90.0, elevation: 15.0, radius: 1.0}\n      channel: 0\n      filter: calibration/Speaker-Left.json\n");
            File.WriteAllText(Path.Combine(root, "task.yml"), "countSeconds: 1\n");
            var folder = Path.Combine(Path.GetDirectoryName(typeof(PreflightChecksTests).Assembly.Location), "Pieces");
            var xml = File.ReadAllText(Path.Combine(folder, "PreflightCheck.bonsai")).Replace("CONFIG_ROOT", SecurityElement.Escape(root))
                .Replace("PART_KINDS", partKinds).Replace("PORT", port.ToString());
            WorkflowBuilder builder;
            using (var reader = XmlReader.Create(new StringReader(xml))) builder = (WorkflowBuilder)WorkflowBuilder.Serializer.Deserialize(reader);

            Exception error = null;
            var subscription = builder.Workflow.BuildObservable().Subscribe(_ => { }, e => error = e);
            try
            {
                using (var socket = new RequestSocket(">tcp://127.0.0.1:" + port))
                {
                    Func<object, JObject> ask = request => Ask(socket, request);
                    Func<Func<JObject, bool>, double, JObject> waitFor = (until, seconds) =>
                    {
                        var clock = Stopwatch.StartNew();
                        while (true)
                        {
                            var status = ask(new { cmd = "status" });
                            if ((bool)status["ok"] && status["phase"] != null)
                                Assert.AreEqual("Ready", (string)status["phase"], "the phase left Ready: " + status);
                            if (until(status)) return status;
                            if (error != null || clock.Elapsed > TimeSpan.FromSeconds(seconds))
                                Assert.Fail("Waited " + clock.Elapsed.TotalSeconds.ToString("0") + " s; status " + status + (error == null ? "" : "; error " + error));
                            Thread.Sleep(50);
                        }
                    };
                    Func<JObject, string> metric = s => s["metrics"] == null || s["metrics"]["check"] == null ? "" : (string)s["metrics"]["check"];
                    ask(new { cmd = "status" });
                    ControlState.Current.SetPhase(ExperimentPhase.Ready);
                    waitFor(s => (bool)s["ok"] && (string)s["phase"] == "Ready", 20);
                    Func<string, Done> checks = text =>
                    {
                        var before = metric(ask(new { cmd = "status" }));
                        var reply = ask(new { cmd = "command", name = "Check", args = text });
                        Assert.IsTrue((bool)reply["ok"], "Check refused: " + reply);
                        var seen = new System.Collections.Generic.List<string>();
                        var rawBeforeDone = false;
                        var done = waitFor(s =>
                        {
                            var m = metric(s);
                            if (m == before || m.Length == 0) return false;
                            if (seen.Count == 0 || seen.Last() != m) seen.Add(m);
                            var id = m.Split(' ')[1];
                            if (m.StartsWith("running ") && File.Exists(Path.Combine(root, "checks", id, "raw.csv"))) rawBeforeDone = true;
                            return m.StartsWith("done ");
                        }, 20);
                        var checkId = metric(done).Split(' ')[1];
                        var checkFolder = Path.Combine(root, "checks", checkId);
                        return new Done
                        {
                            Id = checkId,
                            Metrics = seen.ToArray(),
                            Raw = File.ReadAllLines(Path.Combine(checkFolder, "raw.csv")),
                            Json = JObject.Parse(File.ReadAllText(Path.Combine(checkFolder, "check.json"))),
                            RawBeforeDone = rawBeforeDone,
                        };
                    };
                    body(ask, checks);
                }
            }
            finally
            {
                subscription.Dispose();
                try { Directory.Delete(root, true); } catch (IOException) { }
            }
            Assert.IsNull(error, error == null ? "" : error.ToString());
        }

        static JObject Ask(RequestSocket socket, object request)
        {
            socket.SendFrame(JObject.FromObject(request).ToString(Newtonsoft.Json.Formatting.None));
            string reply;
            if (!socket.TryReceiveFrameString(TimeSpan.FromSeconds(5), out reply)) return new JObject { ["ok"] = false, ["why"] = "no reply in 5 s" };
            return JObject.Parse(reply);
        }
    }
}
