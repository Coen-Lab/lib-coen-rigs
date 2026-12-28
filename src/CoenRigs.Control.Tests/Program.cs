using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reactive.Concurrency;
using System.Reactive.Linq;
using System.Threading;
using NetMQ;
using NetMQ.Sockets;
using Newtonsoft.Json.Linq;
using CoenRigs.Control;

// Runs ControlServer on a local port and talks to it as a controller does, over a ZeroMQ request
// socket, without Bonsai's editor or hardware: exit 0 when every check passes.
// dotnet run --project src\CoenRigs.Control.Tests
namespace CoenRigs.Control.Tests
{
    public class MetricTrial { public int trialNumber = 7; public string trialType = "visual"; public double rewardOfferedUl = 2.5; public int laserCondition { get { return 0; } } }

    static class Program
    {
        // Not 5561, so a rig agent's workflow running on this machine is left alone.
        const string Endpoint = "tcp://127.0.0.1:5641";
        static int failed;

        internal static void Check(string what, bool ok, string why)
        {
            Console.WriteLine((ok ? "  ok    " : "  FAIL  ") + what + (ok ? "" : " - " + why));
            if (!ok) failed++;
        }

        internal static JObject Ask(RequestSocket socket, object request)
        {
            socket.SendFrame(JObject.FromObject(request).ToString(Newtonsoft.Json.Formatting.None));
            string reply;
            if (!socket.TryReceiveFrameString(TimeSpan.FromSeconds(5), out reply)) return new JObject { ["ok"] = false, ["why"] = "no reply in 5 s" };
            return JObject.Parse(reply);
        }

        static bool Ok(JObject reply) { return (bool)reply["ok"]; }

        // Two requests answered: the second's turn of the server's loop began after the first's reply, so the server has
        // looked at its clock (a stop delay's deadline) since this was called.
        static void Turned(RequestSocket socket)
        {
            Ask(socket, new { cmd = "status" });
            Ask(socket, new { cmd = "status" });
        }

        // Polled, never a fixed sleep: an event from the server's thread is waited for up to a bound.
        static void WaitFor(Func<bool> done, int ms = 30000)
        {
            for (var w = Stopwatch.StartNew(); !done() && w.ElapsedMilliseconds < ms;) Thread.Sleep(10);
        }

        static Exception Catch(Action action)
        {
            try { action(); return null; }
            catch (Exception error) { return error; }
        }

        internal static ControlServer Server(string endpoint = Endpoint)
        {
            return new ControlServer
            {
                ConnectionString = "@" + endpoint,
                SubjectId = "TC002",
                SessionId = "003B1",
                LaunchId = "rig-TC002-003B1-20261116T090000Z",
                Parameters = new Collection<Parameter>
                {
                    new Parameter { Name = "RunLengthMinutes", Value = "30", Minimum = 1, Maximum = 9999, WholeNumber = true },
                    new Parameter { Name = "RewardUl", Value = "2.5", Minimum = 0, Maximum = 10 },
                    new Parameter { Name = "Note", Value = "" },
                },
                Commands = new Collection<Command> { new Command { Name = "reward" } },
            };
        }

        static int Main(string[] args)
        {
            // A fault case's own process (Faults): --fault <case> --port <port> --mode <layout|plain|editor> [--no-editor]
            var fault = Array.IndexOf(args, "--fault");
            if (fault >= 0)
                return Faults.Child(args[fault + 1], int.Parse(args[Array.IndexOf(args, "--port") + 1]), args[Array.IndexOf(args, "--mode") + 1]);

            Console.WriteLine("Parameters before Go:");
            var events = new System.Collections.Generic.List<ControlEvent>();
            Exception ended = null;
            var stoppedAt = new ManualResetEvent(false);
            var subscription = Server().Generate().Subscribe(e => { lock (events) events.Add(e); }, e => { ended = e; stoppedAt.Set(); });
            using (var socket = new RequestSocket(">" + Endpoint))
            {
                var state = ControlState.Current;
                Check("the running server's state is ControlState.Current", state != null, "null");
                // Status would say Recording or Finished of an experiment nobody released.
                var early = Catch(() => state.SetPhase(ExperimentPhase.Recording));
                var earlyFinished = Catch(() => new ReportPhase { Phase = ExperimentPhase.Finished }.Process(Observable.Return(1)).Wait());
                Check("Recording or Finished before Go is refused, and the phase stays", early is InvalidOperationException && earlyFinished is InvalidOperationException && earlyFinished.Message.Contains("Finished before Go") && state.Phase == ExperimentPhase.Starting,
                    (early == null ? "Recording taken" : early.Message) + " / " + (earlyFinished == null ? "Finished taken" : earlyFinished.Message) + " / " + state.Phase);
                Check("a whole number in range is taken", Ok(Ask(socket, new { cmd = "set", name = "RunLengthMinutes", value = "45" })), "refused");
                var half = Ask(socket, new { cmd = "set", name = "RunLengthMinutes", value = "2.5" });
                Check("a fraction for a whole-number parameter is refused, with the range", !Ok(half) && ((string)half["why"]).Contains("whole number from 1 to 9999"), half.ToString());
                Check("a number above the maximum is refused", !Ok(Ask(socket, new { cmd = "set", name = "RewardUl", value = "11" })), "taken");
                Check("NaN is refused for a parameter with limits", !Ok(Ask(socket, new { cmd = "set", name = "RewardUl", value = "NaN" })), "taken");
                Check("a parameter without limits takes any text", Ok(Ask(socket, new { cmd = "set", name = "Note", value = "left eye shut" })), "refused");
                Check("an undeclared parameter is refused", !Ok(Ask(socket, new { cmd = "set", name = "Nope", value = "1" })), "taken");

                // A set is an event, for settings the hardware takes live while ready.
                Console.WriteLine("Live parameters before Go:");
                WaitFor(() => { lock (events) return events.Count(e => e.Kind == ControlEventKind.Set) >= 2; });
                ControlEvent[] sets;
                lock (events) sets = events.ToArray();
                var lengths = new OnParameterSet { Name = "RunLengthMinutes" }.Process(sets.ToObservable()).ToList().Wait();
                Check("each accepted set is an event, and only accepted ones", sets.Length == 2 && sets.All(e => e.Kind == ControlEventKind.Set), string.Join("; ", sets.Select(e => e.ToString())));
                Check("OnParameterSet passes the named parameter's new values", lengths.SequenceEqual(new[] { "45" }), string.Join(",", lengths));
                Check("OnGo drops sets", !new OnGo().Process(sets.ToObservable()).ToList().Wait().Any(), "passed one");
                new ParameterDefault { Name = "RewardUl" }.Process(Observable.Return(3.5)).Wait();
                new ParameterDefault { Name = "RunLengthMinutes" }.Process(Observable.Return(60)).Wait();
                var launched = Ask(socket, new { cmd = "status" });
                Check("status carries the launcher's run id", (string)launched["launch_id"] == "rig-TC002-003B1-20261116T090000Z", launched.ToString());
                var defaults = launched["parameters"];
                Check("ParameterDefault sets a parameter no controller has set, shown in status", (string)defaults[1]["value"] == "3.5", defaults.ToString());
                Check("... but leaves one a controller set", (string)defaults[0]["value"] == "45", defaults.ToString());
                new ParameterMaximum { Name = "RewardUl" }.Process(Observable.Return(5.0)).Wait();
                var over = Ask(socket, new { cmd = "set", name = "RewardUl", value = "6" });
                Check("ParameterMaximum lowers the limit a set is checked against", !Ok(over) && ((string)over["why"]).Contains("from 0 to 5"), over.ToString());
                var unknown = Catch(() => new ParameterDefault { Name = "Nope" }.Process(Observable.Return(1)).Wait());
                Check("ParameterDefault of an undeclared parameter stops, naming the declared ones", unknown is ArgumentException && unknown.Message.Contains("RunLengthMinutes, RewardUl, Note"), unknown == null ? "no error" : unknown.Message);

                Console.WriteLine("Go:");
                Check("Go is refused before Ready", !Ok(Ask(socket, new { cmd = "go" })), "taken");
                state.SetPhase(ExperimentPhase.Ready);
                // A value taken before the workflow learned the limit is refused at Go, not recorded.
                Check("a set within the limit as it stands is taken", Ok(Ask(socket, new { cmd = "set", name = "RewardUl", value = "4" })), "refused");
                new ParameterMaximum { Name = "RewardUl" }.Process(Observable.Return(3.0)).Wait();
                var stale = Ask(socket, new { cmd = "go" });
                Check("Go is refused while a value is above a maximum learned after it, naming it", !Ok(stale) && ((string)stale["why"]).Contains("RewardUl must be") && ((string)stale["why"]).Contains("from 0 to 3") && ((string)stale["why"]).Contains("'4' is not"), stale.ToString());
                Check("... and not requested", !state.GoRequested, "requested");
                // A parameter with limits that nothing has set (a value rig.yml fills in later) does not block Go.
                state.Parameters.Add(new Parameter { Name = "Blank", Value = "", Description = "", Minimum = 1, Maximum = 2 });
                Check("an empty value is refused as a set", new Parameter { Name = "Blank", Minimum = 1, Maximum = 2 }.Refusal("") != null, "taken");
                Check("set again within it, Go goes on", Ok(Ask(socket, new { cmd = "set", name = "RewardUl", value = "2" })), "refused");
                Check("Go is taken once Ready", Ok(Ask(socket, new { cmd = "go", by = new { id = "JoB", name = "Jo Bloggs" }, launched_by = new { id = "AnnO", name = "Ann Other" } })), "refused");
                // Who launched and released the experiment, for the manifest.
                Check("Go keeps who launched the experiment and who sent it", state.LaunchedBy?.ToString() == "Ann Other (AnnO)" && state.GoBy?.ToString() == "Jo Bloggs (JoB)", state.LaunchedBy + " / " + state.GoBy);
                var named = Ask(socket, new { cmd = "status" });
                Check("status names them", (string)named["launched_by"]["id"] == "AnnO" && (string)named["go_by"]["name"] == "Jo Bloggs" && named["stopped_by"].Type == JTokenType.Null, named.ToString());
                Check("... and only once", !Ok(Ask(socket, new { cmd = "go" })), "taken twice");
                Check("parameters cannot change after Go", !Ok(Ask(socket, new { cmd = "set", name = "Note", value = "x" })), "taken");
                WaitFor(() => { lock (events) return events.Exists(e => e.Kind == ControlEventKind.Go); });
                ControlEvent go;
                lock (events) go = events.Find(e => e.Kind == ControlEventKind.Go);
                Check("the Go event carries the parameters as they stood", go != null && go.Parameters["RunLengthMinutes"] == "45" && go.Parameters["Note"] == "left eye shut", go == null ? "no Go event" : go.ToString());
                Check("ControlState.Go is that event", state.Go == go, "differs");
                var settings = ExperimentSettings.Settings(go, state, new JObject { ["workflow"] = "src/main.bonsai", ["commit"] = "abc123" });
                Check("ExperimentSettings has the subject, session, rig and workflow", (string)settings["subject_id"] == "TC002" && (string)settings["session_id"] == "003B1" && (string)settings["rig"] == Environment.MachineName && (string)settings["workflow"] == "src/main.bonsai" && (string)settings["commit"] == "abc123", settings.ToString());
                Check("... who launched it and sent Go, and when", (string)settings["launched_by"]["id"] == "AnnO" && (string)settings["go_by"]["name"] == "Jo Bloggs" && ((string)settings["go"]).EndsWith("Z"), settings.ToString());
                Check("... and every parameter at Go, in order", string.Join(",", ((JObject)settings["parameters"]).Properties().Select(p => p.Name + "=" + p.Value)) == "RunLengthMinutes=45,RewardUl=2,Note=left eye shut,Blank=", settings["parameters"].ToString());
                var written = new ExperimentSettings().Process(new[] { go }.ToObservable()).ToList().Wait();
                Check("ExperimentSettings gives one JSON text for the Go event, with the repository read at Start", written.Count == 1 && JObject.Parse(written[0])["parameters"]["RunLengthMinutes"].ToString() == "45" && JObject.Parse(written[0]).Property("commit") != null, string.Join(" | ", written));

                Console.WriteLine("Commands and status:");
                state.SetPhase(ExperimentPhase.Recording);
                var before = (int)Ask(socket, new { cmd = "status" })["commands"][0]["taken"];
                Check("a declared command is taken while recording", Ok(Ask(socket, new { cmd = "command", name = "reward", args = "5" })), "refused");
                Check("an undeclared one is refused", !Ok(Ask(socket, new { cmd = "command", name = "flash" })), "taken");
                // After a command whose reply was lost, the count says whether it ran.
                var after = (int)Ask(socket, new { cmd = "status" })["commands"][0]["taken"];
                Check("status counts each command taken, from 0", before == 0 && after == 1, before + " then " + after);
                state.SetPhase(ExperimentPhase.Ready);
                var culture = Thread.CurrentThread.CurrentCulture;
                Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
                try { new ReportMetric { Name = "water_ml" }.Process(Observable.Return(0.25)).Wait(); }
                finally { Thread.CurrentThread.CurrentCulture = culture; }
                new ReportTrialMetrics().Process(Observable.Return(new MetricTrial())).Wait();
                var trialMissing = Catch(() => ReportTrialMetrics.Values(new MetricTrial(), "trialNumber,nope"));
                Check("ReportTrialMetrics refuses a member the trial lacks, naming it", trialMissing != null && trialMissing.Message.Contains("has no member nope"), trialMissing == null ? "no error" : trialMissing.Message);
                var status = Ask(socket, new { cmd = "status" });
                Check("status reports the phase, which only moves forward", (string)status["phase"] == "Recording", (string)status["phase"]);
                Check("a metric is reported in the invariant culture, whatever the rig's", (string)status["metrics"]["water_ml"] == "0.25", status["metrics"]?.ToString());
                Check("ReportTrialMetrics reports the shared trial members under their names", (string)status["metrics"]["trialNumber"] == "7" && (string)status["metrics"]["trialType"] == "visual" && (string)status["metrics"]["rewardOfferedUl"] == "2.5" && (string)status["metrics"]["laserCondition"] == "0", status["metrics"]?.ToString());
                // A second frame left unread made the reply throw, which ended the experiment.
                socket.SendMoreFrame("{\"cmd\": \"status\"}").SendFrame("{\"cmd\": \"status\"}");
                string twoFrames;
                var gotTwoFrames = socket.TryReceiveFrameString(TimeSpan.FromSeconds(5), out twoFrames);
                Check("a request of two frames is refused, saying so", gotTwoFrames && !Ok(JObject.Parse(twoFrames)) && ((string)JObject.Parse(twoFrames)["why"]) == "one frame per request, got 2", twoFrames ?? "no reply in 5 s");
                Check("... and the experiment goes on", Ok(Ask(socket, new { cmd = "status" })) && ended == null, ended == null ? "no status" : ended.Message);

                Console.WriteLine("Finished:");
                Check("FinishedAt is null until the run finishes", state.FinishedAt == null, state.FinishedAt.ToString());
                state.SetPhase(ExperimentPhase.Finished);
                var finishedSince = state.Locked(() => state.PhaseSince);
                Check("... then the moment the phase became Finished, in UTC", state.FinishedAt == finishedSince && state.FinishedAt.Value.Kind == DateTimeKind.Utc, state.FinishedAt + " / " + finishedSince);
                Thread.Sleep(20);
                state.SetPhase(ExperimentPhase.Finished);
                Check("... which Finished reported again keeps", state.FinishedAt == finishedSince && state.Locked(() => state.PhaseSince) == finishedSince, state.FinishedAt + " / " + finishedSince);
                // The manifest reads it as Bonsai exits, when a thread held up may hold the state's lock.
                using (var holding = new ManualResetEventSlim())
                using (var release = new ManualResetEventSlim())
                {
                    var holder = new Thread(() => state.Locked(() => { holding.Set(); release.Wait(); return 0; }));
                    holder.Start();
                    holding.Wait();
                    var read = System.Threading.Tasks.Task.Run(() => state.FinishedAt);
                    Check("... read with no lock, while another thread holds the state's", read.Wait(2000) && read.Result == finishedSince, read.IsCompleted ? read.Result.ToString() : "still waiting after 2 s");
                    release.Set();
                    holder.Join();
                }

                Console.WriteLine("Stop:");
                Check("stop is answered", Ok(Ask(socket, new { cmd = "stop", why = "mouse unwell", by = "Jo Bloggs" })), "refused");
                stoppedAt.WaitOne(5000);
                Check("... then ends the sequence with ExperimentStoppedException", ended is ExperimentStoppedException, ended == null ? "no error" : ended.GetType().Name);
                // Timed from the sequence's end, so the request's round trip and the events thread's turn are not counted:
                // what is left is the disposal, where a join on the server's own thread waited out its 2 s timeout. The bound
                // sits just under that 2 s, so the bug fails it and a slow machine does not.
                var watch = Stopwatch.StartNew();
                while (ControlState.Current != null && watch.ElapsedMilliseconds < 5000) Thread.Sleep(5);
                Check("... and the server is gone without a 2 s wait on itself", watch.ElapsedMilliseconds < 1900, watch.ElapsedMilliseconds + " ms");
                Check("the stop's reason is kept", state.StopReason == "mouse unwell", state.StopReason);
                Check("... and with no stop delay declared it is thrown at once, no Stopping event before it", state.StopThrown && !events.Exists(e => e.Kind == ControlEventKind.Stopping), state.StopThrown + " / " + string.Join("; ", events));
                Check("... and who sent it, a name alone taken as a name", state.StoppedBy?.Name == "Jo Bloggs" && state.StoppedBy.Id == "", state.StoppedBy?.ToString());
            }

            Console.WriteLine("A controller that names nobody:");
            Check("no field, a JSON null, an empty object or a list is nobody", new JToken[] { null, JValue.CreateNull(), new JObject(), new JArray("x"), new JObject { ["id"] = new JObject() } }.All(t => Person.From(t) == null), "a person");
            Check("an ID alone is kept", Person.From(new JObject { ["id"] = "AnnO" })?.Id == "AnnO", "lost");
            subscription.Dispose();

            Console.WriteLine("Work downstream of Go or a command:");
            {
                // A subscriber whose work on each event lasts until the check lets it end, as an experiment folder or
                // file writer may take seconds; a reply that waited for it would come after Ask's 5 s, if at all. A port
                // of its own: the last server's may not be released yet.
                const string slowEndpoint = "tcp://127.0.0.1:5642";
                var letEnd = new SemaphoreSlim(0);
                var finished = 0;
                var slow = Server(slowEndpoint).Generate().Subscribe(e =>
                {
                    if (e.Kind == ControlEventKind.Set) return;
                    letEnd.Wait(10000);
                    Interlocked.Increment(ref finished);
                }, _ => { });
                using (var socket = new RequestSocket(">" + slowEndpoint))
                {
                    ControlState.Current.SetPhase(ExperimentPhase.Ready);
                    var go = Ask(socket, new { cmd = "go" });
                    Check("Go is answered before the work downstream of it", Ok(go) && Volatile.Read(ref finished) == 0, go + ", " + finished + " finished");
                    letEnd.Release();
                    var command = Ask(socket, new { cmd = "command", name = "reward" });
                    Check("... and so is a command", Ok(command) && Volatile.Read(ref finished) < 2, command + ", " + finished + " finished");
                    letEnd.Release();
                    WaitFor(() => Volatile.Read(ref finished) == 2);
                }
                slow.Dispose();
            }

            Console.WriteLine("While work downstream of Go runs:");
            {
                const string busyEndpoint = "tcp://127.0.0.1:5648";
                var release = new ManualResetEventSlim(false);
                var working = new ManualResetEventSlim(false);
                var busyStopped = new ManualResetEventSlim(false);
                Exception busyEnded = null;
                var busy = Server(busyEndpoint).Generate().Subscribe(e =>
                {
                    if (e.Kind != ControlEventKind.Go) return;
                    working.Set();
                    release.Wait(10000);
                }, e => { busyEnded = e; busyStopped.Set(); });
                using (var socket = new RequestSocket(">" + busyEndpoint))
                {
                    var state = ControlState.Current;
                    state.SetPhase(ExperimentPhase.Ready);
                    Check("Go is answered", Ok(Ask(socket, new { cmd = "go" })), "refused");
                    // Go's work holds until released below: a status queued behind it would come after Ask's 5 s, if at all.
                    working.Wait(10000);
                    var status = Ask(socket, new { cmd = "status" });
                    Check("status is answered while Go's work runs, not after it", working.IsSet && Ok(status), (working.IsSet ? "" : "Go's work never began; ") + status);
                    Check("... and so is the stop", Ok(Ask(socket, new { cmd = "stop", why = "2026-12-28T10:00:00+05:00", by = "Jo Bloggs" })), "refused");
                    Check("... and a second stop, which changes nothing, the first's date-like reason as sent", Ok(Ask(socket, new { cmd = "stop", why = "second", by = "Ann Other" })) && state.StopReason == "2026-12-28T10:00:00+05:00" && state.StoppedBy?.Name == "Jo Bloggs", state.StopReason + " / " + state.StoppedBy);
                    var stopping = Ask(socket, new { cmd = "status" });
                    Check("status says Stopping while the workflow ends", (string)stopping["phase"] == "Stopping", stopping.ToString());
                    Check("the stop comes after Go's work, in order", busyEnded == null, "ended while Go's work ran");
                    release.Set();
                    busyStopped.Wait(5000);
                    Check("... then ends the sequence", busyEnded is ExperimentStoppedException, busyEnded == null ? "no error" : busyEnded.GetType().Name);
                }
                busy.Dispose();
            }

            Console.WriteLine("Reports during the teardown:");
            {
                var frames = new System.Reactive.Subjects.Subject<int>();
                Exception reportError = null;
                var server = Server("tcp://127.0.0.1:5649").Generate().Subscribe(_ => { }, _ => { });
                using (new ReportMetric { Name = "frame" }.Process(frames).Subscribe(_ => { }, e => reportError = e))
                {
                    frames.OnNext(1);
                    server.Dispose();
                    // A camera frame's metric after ControlServer was disposed, the rest of the teardown still going.
                    frames.OnNext(2);
                    Check("a report after its workflow's ControlServer ended goes nowhere, raising no second error into the teardown", reportError == null, reportError?.Message);
                }
                var none = Catch(() => new ReportMetric { Name = "frame" }.Process(Observable.Return(3)).Wait());
                Check("... while one subscribed with no ControlServer running still names what is missing", none is InvalidOperationException && none.Message.Contains("needs a running ControlServer"), none?.Message ?? "no error");
            }

            Console.WriteLine("Go with no SessionId:");
            {
                const string blankEndpoint = "tcp://127.0.0.1:5644";
                var server = Server(blankEndpoint);
                server.SessionId = " ";
                using (server.Generate().Subscribe(_ => { }, _ => { }))
                using (var socket = new RequestSocket(">" + blankEndpoint))
                {
                    ControlState.Current.SetPhase(ExperimentPhase.Ready);
                    var go = Ask(socket, new { cmd = "go" });
                    Check("Go is refused, naming the empty SessionId", !Ok(go) && ((string)go["why"]).Contains("no SessionId"), go.ToString());
                    Check("... and not requested", !ControlState.Current.GoRequested, "requested");
                }
            }

            Console.WriteLine("Two declared with one name:");
            {
                // The second was shadowed by the first in set and command.
                foreach (var twice in new[] { "parameters", "commands" })
                {
                    var server = Server("tcp://127.0.0.1:5643");
                    if (twice == "parameters") server.Parameters.Add(new Parameter { Name = "RewardUl", Value = "1" });
                    else server.Commands.Add(new Command { Name = "reward" });
                    Exception refused = null;
                    using (server.Generate().Subscribe(_ => { }, e => refused = e)) { }
                    var which = twice == "parameters" ? "parameters 2 and 4 are both named 'RewardUl'" : "commands 1 and 2 are both named 'reward'";
                    Check("two " + twice + " with one name stop it at Start, naming both", refused is InvalidOperationException && refused.Message.Contains(which), refused == null ? "no error" : refused.Message);
                }
            }

            Console.WriteLine("A piece's own declarations (DeclareControls):");
            {
                const string pieceEndpoint = "tcp://127.0.0.1:5645";
                var stage = new DeclareControls
                {
                    Piece = "Stage",
                    Parameters = new Collection<Parameter> { new Parameter { Name = "StepSize", Minimum = 1, WholeNumber = true } },
                    Commands = new Collection<Command> { new Command { Name = "In", Description = "Spouts in." } },
                };
                var rewards = new DeclareControls { Piece = "Rewards", Commands = new Collection<Command> { new Command { Name = "RewardLeft" } } };
                // One piece subscribed before the server, one after: both are the server's.
                var early = stage.Generate().Subscribe(_ => { }, _ => { });
                var server = Server(pieceEndpoint).Generate().Subscribe(_ => { }, _ => { });
                var late = rewards.Generate().Subscribe(_ => { }, _ => { });
                using (var socket = new RequestSocket(">" + pieceEndpoint))
                {
                    var status = Ask(socket, new { cmd = "status" });
                    var commands = string.Join(",", status["commands"].Select(c => (string)c["name"] + "/" + (string)c["piece"]));
                    Check("status lists the pieces' commands with the piece's name, after the task's", commands == "reward/,In/Stage,RewardLeft/Rewards", commands);
                    Check("... and their parameters", status["parameters"].Any(p => (string)p["name"] == "StepSize" && (string)p["piece"] == "Stage"), status["parameters"].ToString());
                    ControlState.Current.SetPhase(ExperimentPhase.Ready);
                    Check("a piece's command is taken", Ok(Ask(socket, new { cmd = "command", name = "RewardLeft" })), "refused");
                    var refused = Ask(socket, new { cmd = "set", name = "StepSize", value = "0" });
                    Check("a piece's parameter is set within its limits", !Ok(refused) && ((string)refused["why"]).Contains("at least 1"), refused.ToString());
                    new ParameterDefault { Name = "StepSize" }.Process(Observable.Return(150)).Wait();
                    Check("ParameterDefault reaches a piece's parameter", (string)Ask(socket, new { cmd = "status" })["parameters"].First(p => (string)p["name"] == "StepSize")["value"] == "150", "not set");
                    late.Dispose();
                    Check("a piece that stops takes its declarations with it", !Ok(Ask(socket, new { cmd = "command", name = "RewardLeft" })), "taken");
                    Exception clash = null;
                    using (new DeclareControls { Piece = "Other", Commands = new Collection<Command> { new Command { Name = "In" } } }.Generate().Subscribe(_ => { }, e => clash = e)) { }
                    Check("a piece declaring a name another declares stops, naming both", clash is InvalidOperationException && clash.Message.Contains("'In' is declared by Stage and by Other"), clash == null ? "no error" : clash.Message);
                }
                server.Dispose();
                // The task's own copy of a piece's command stops the server at Start, naming both.
                var copy = Server("tcp://127.0.0.1:5646");
                copy.Commands.Add(new Command { Name = "In" });
                Exception refusedCopy = null;
                using (copy.Generate().Subscribe(_ => { }, e => refusedCopy = e)) { }
                Check("a task's copy of a piece's command stops it at Start, naming both", refusedCopy is InvalidOperationException && refusedCopy.Message.Contains("'In' is declared by ExperimentControl and by Stage"), refusedCopy == null ? "no error" : refusedCopy.Message);
                early.Dispose();
            }

            Console.WriteLine("A device's own declarations (DeclareDeviceControls), one per camera:");
            {
                const string deviceEndpoint = "tcp://127.0.0.1:5647";
                Func<string, DeclareDeviceControls> camera = name => new DeclareDeviceControls
                {
                    Name = name,
                    Parameters = new Collection<Parameter> { new Parameter { Name = "ExposureUs", Minimum = 100 }, new Parameter { Name = "GainDb", Minimum = 0, Maximum = 48 } },
                };
                var server = Server(deviceEndpoint).Generate().Subscribe(_ => { }, _ => { });
                Exception clash = null;
                var face = camera("Camera-Face").Generate().Subscribe(_ => { }, e => clash = e);
                var body = camera("Camera-Body").Generate().Subscribe(_ => { }, e => clash = e);
                using (var socket = new RequestSocket(">" + deviceEndpoint))
                {
                    var status = Ask(socket, new { cmd = "status" });
                    var names = string.Join(",", status["parameters"].Where(p => (string)p["piece"] != null && ((string)p["piece"]).StartsWith("Camera-")).Select(p => (string)p["name"] + "/" + (string)p["piece"]));
                    Check("two cameras declare their own, named from each, the piece each camera", clash == null && names == "Camera-Face.ExposureUs/Camera-Face,Camera-Face.GainDb/Camera-Face,Camera-Body.ExposureUs/Camera-Body,Camera-Body.GainDb/Camera-Body", names + (clash == null ? "" : " " + clash.Message));
                    Check("a set within the limits is taken", Ok(Ask(socket, new { cmd = "set", name = "Camera-Body.GainDb", value = "2" })), "refused");
                    new DeviceParameterMaximum { Name = "Camera-Face", Parameter = "ExposureUs" }.Process(Observable.Return(9000.0)).Wait();
                    new DeviceParameterDefault { Name = "Camera-Face", Parameter = "ExposureUs" }.Process(Observable.Return(5000.0)).Wait();
                    var over = Ask(socket, new { cmd = "set", name = "Camera-Face.ExposureUs", value = "9500" });
                    Check("DeviceParameterMaximum limits that device's parameter alone", !Ok(over) && ((string)over["why"]).Contains("from 100 to 9000") && Ok(Ask(socket, new { cmd = "set", name = "Camera-Body.ExposureUs", value = "9500" })), over.ToString());
                    new DeviceParameterDefault { Name = "Camera-Face", Parameter = "GainDb" }.Process(Observable.Return(20.0)).Wait();
                    Check("a pupil camera's gain of 20 dB starts as its value and a set of 20 is taken", (string)Ask(socket, new { cmd = "status" })["parameters"].First(p => (string)p["name"] == "Camera-Face.GainDb")["value"] == "20" && Ok(Ask(socket, new { cmd = "set", name = "Camera-Face.GainDb", value = "20" })), "refused");
                    Check("DeviceParameterDefault sets that device's", (string)Ask(socket, new { cmd = "status" })["parameters"].First(p => (string)p["name"] == "Camera-Face.ExposureUs")["value"] == "5000", "not set");
                }
                var cameraSets = new[]
                {
                    new ControlEvent { Kind = ControlEventKind.Set, Name = "Camera-Face.GainDb", Arguments = "1" },
                    new ControlEvent { Kind = ControlEventKind.Set, Name = "Camera-Body.GainDb", Arguments = "2" },
                };
                var heard = new OnDeviceParameterSet { Name = "Camera-Body", Parameter = "GainDb" }.Process(cameraSets.ToObservable()).ToList().Wait();
                Check("OnDeviceParameterSet passes its device's parameter alone", heard.SequenceEqual(new[] { "2" }), string.Join(",", heard));
                var valveCommands = new[]
                {
                    new ControlEvent { Kind = ControlEventKind.Command, Name = "RewardValve-Left.Reward", Arguments = "" },
                    new ControlEvent { Kind = ControlEventKind.Command, Name = "RewardValve-Right.Reward", Arguments = "x" },
                    new ControlEvent { Kind = ControlEventKind.Set, Name = "RewardValve-Left.Reward", Arguments = "y" },
                };
                var rewards = new OnDeviceCommand { Name = "RewardValve-Left", Command = "Reward" }.Process(valveCommands.ToObservable()).ToList().Wait();
                Check("OnDeviceCommand passes its device's command alone", rewards.SequenceEqual(new[] { "" }), string.Join(",", rewards));
                Exception unnamed = null;
                try { new DeclareDeviceControls { Parameters = { new Parameter { Name = "GainDb" } } }.Generate(); }
                catch (InvalidOperationException e) { unnamed = e; }
                Check("a device control with no device Name is refused", unnamed != null && unnamed.Message.Contains("(GainDb) has no device Name"), unnamed == null ? "taken" : unnamed.Message);
                body.Dispose();
                face.Dispose();
                server.Dispose();
            }

            Console.WriteLine("A piece's stop delay (DeclareControls StopDelaySeconds):");
            {
                const string delayEndpoint = "tcp://127.0.0.1:5676";
                Func<string, double, IDisposable> declare = (piece, seconds) => new DeclareControls { Piece = piece, StopDelaySeconds = seconds }.Generate().Subscribe(_ => { }, _ => { });
                var stage = declare("Stage", 1);
                var valves = declare("Valves", 0.5);
                var gone = declare("Gone", 5);
                gone.Dispose();
                var delayed = new System.Collections.Generic.List<ControlEvent>();
                Exception delayEnded = null;
                var delayStopped = new ManualResetEventSlim(false);
                // The delay on a virtual clock, moved only by the checks: a loaded machine can neither stretch it nor end it early.
                var clock = new HistoricalScheduler();
                var delayServer = Server(delayEndpoint);
                delayServer.Scheduler = clock;
                var server = delayServer.Generate().Subscribe(e => { lock (delayed) delayed.Add(e); }, e => { delayEnded = e; delayStopped.Set(); });
                using (var socket = new RequestSocket(">" + delayEndpoint))
                {
                    var state = ControlState.Current;
                    state.SetPhase(ExperimentPhase.Ready);
                    Check("the largest declared delay is taken, a removed piece's gone", state.StopDelaySeconds == 1, state.StopDelaySeconds.ToString());
                    // The clock stands still, so a stop answered only after its delay would get no reply at all.
                    var stop = Ask(socket, new { cmd = "stop", why = "first", by = "Jo Bloggs" });
                    Check("the stop is answered at once", Ok(stop) && !state.StopThrown, stop.ToString());
                    WaitFor(() => { lock (delayed) return delayed.Exists(e => e.Kind == ControlEventKind.Stopping); });
                    ControlEvent stopping;
                    lock (delayed) stopping = delayed.Find(e => e.Kind == ControlEventKind.Stopping);
                    Check("... the Stopping event is sent, carrying the reason", stopping != null && stopping.ToString() == "Stopping first" && new OnStopping().Process(new[] { stopping }.ToObservable()).ToList().Wait().Count == 1, stopping == null ? "none" : stopping.ToString());
                    var status = Ask(socket, new { cmd = "status" });
                    var command = Ask(socket, new { cmd = "command", name = "reward" });
                    Check("... status reads Stopping and requests are answered during the delay", (string)status["phase"] == "Stopping" && !Ok(command) && ((string)command["why"]).Contains("phase Stopping"), status["phase"] + " / " + command);
                    Check("... a second stop changes nothing", Ok(Ask(socket, new { cmd = "stop", why = "second" })) && state.StopReason == "first", state.StopReason);
                    clock.AdvanceBy(TimeSpan.FromSeconds(1) - TimeSpan.FromTicks(1));
                    Turned(socket);
                    Check("... and nothing is thrown before the deadline", delayEnded == null && !state.StopThrown && !state.EndedOnStop, delayEnded == null ? "thrown" : delayEnded.Message);
                    clock.AdvanceBy(TimeSpan.FromTicks(1));
                    delayStopped.Wait(10000);
                    Check("the stop is thrown at the deadline", delayEnded is ExperimentStoppedException && state.StopThrown, delayEnded == null ? "nothing thrown" : delayEnded.GetType().Name);
                }
                server.Dispose();

                // The teardown, or an error, during the delay: no hold, no throw, and the run ended on an error. A hold is
                // armed, as headless Bonsai's EndAfterStop arms it, so a stop thrown would start one (grace 0: no watch).
                var armed = EndAfterStop.Start(0, 0.3);
                var lastHold = EndAfterStop.LastHold;
                foreach (var teardown in new[] { true, false })
                {
                    Exception thrown = null;
                    var during = new HistoricalScheduler();
                    var duringServer = Server("tcp://127.0.0.1:" + (teardown ? "5685" : "5686"));
                    duringServer.Scheduler = during;
                    var run = duringServer.Generate().Subscribe(_ => { }, e => thrown = e);
                    var state = ControlState.Current;
                    state.SetPhase(ExperimentPhase.Ready);
                    using (var socket = new RequestSocket(">tcp://127.0.0.1:" + (teardown ? "5685" : "5686")))
                    {
                        Ask(socket, new { cmd = "stop", why = "during" });
                        if (teardown) run.Dispose();
                        else state.EndOnError();   // as an error reaching Bonsai's player (TeardownWatchdog.Errored)
                        during.AdvanceBy(TimeSpan.FromSeconds(1));
                        // The server still running after an error has looked at its clock past the deadline; after the
                        // teardown it has ended.
                        if (!teardown) Turned(socket);
                    }
                    Check((teardown ? "a teardown" : "an error") + " during the delay throws nothing, holds nothing, and the run ended on an error", thrown == null && !state.StopThrown && !state.EndedOnStop && state.EndedOnError && EndAfterStop.LastHold == lastHold,
                        (thrown == null ? "" : "thrown; ") + state.StopThrown + " " + state.EndedOnError + (EndAfterStop.LastHold == lastHold ? "" : " a new hold"));
                    run.Dispose();
                }
                armed.Dispose();
                EndAfterStop.Start(0, 0).Dispose();   // disarmed again for the checks below
                if (EndAfterStop.LastHold != null) EndAfterStop.LastHold.Join(2000);
                stage.Dispose();
                valves.Dispose();
            }

            Console.WriteLine("EndAfterStop:");
            {
                int code;
                Check("nothing while the workflow runs", EndAfterStop.Why(null, false, out code) == null, "a reason");
                Check("the controller's stop is exit code 0", EndAfterStop.Why("operator", false, out code) == "the stop (operator)" && code == 0, code.ToString());
                Check("ending with no stop is an error, exit code 1", EndAfterStop.Why(null, true, out code).Contains("no stop, after an error") && code == 1, code.ToString());
                var message = EndAfterStop.Message(2, "the stop (operator)", 0);
                Check("its message names itself, the grace and the code", message == "EndAfterStop: Bonsai was still running 2 s after the stop (operator), its teardown held up, so EndAfterStop ends it with exit code 0", message);
                var gave = 0;
                using (new EndAfterStop().Process().Subscribe(_ => gave++)) { }
                Check("outside headless Bonsai it watches nothing and gives nothing", gave == 0, gave.ToString());
                Check("the hold is below the grace, so a teardown that ends lets Bonsai exit by itself", new EndAfterStop().HoldSeconds < new EndAfterStop().GraceSeconds, "hold not below grace");
                var hold = EndAfterStop.Hold(0.2);
                Check("the hold is a foreground thread, so it keeps the process running", hold != null && hold.IsAlive && !hold.IsBackground, hold == null ? "none" : hold.IsBackground ? "background" : "ended");
                Check("the hold ends by itself", hold != null && hold.Join(2000), "still running");
                Check("a hold of 0 starts nothing", EndAfterStop.Hold(0) == null, "a thread");
                Exception tooLong = null;
                new EndAfterStop { HoldSeconds = 2 }.Process().Subscribe(_ => { }, e => tooLong = e);
                Check("a hold not below the grace stops the workflow at Start", tooLong is InvalidOperationException && tooLong.Message.Contains("HoldSeconds (2) must be below GraceSeconds (2)"), tooLong == null ? "taken" : tooLong.Message);
                Check("with no EndAfterStop running headless, a stop holds nothing", EndAfterStop.HoldOnStop() == null, "a hold");
                // Grace 0, so no watch ends this process.
                var errored = EndAfterStop.Start(0, 0.3);
                var before = EndAfterStop.LastHold;
                errored.Dispose();
                var onDispose = EndAfterStop.LastHold;
                Check("an ending with no stop holds at disposal", onDispose != null && onDispose != before && onDispose.IsAlive && !onDispose.IsBackground, "no new foreground hold");
                var stopped = EndAfterStop.Start(0, 0.3);
                var second = EndAfterStop.Start(0, 0.3);
                second.Dispose();
                var onStop = EndAfterStop.HoldOnStop();
                Check("headless, the controller's stop starts the hold at once, though another EndAfterStop was disposed first", onStop != null && onStop.IsAlive && !onStop.IsBackground, onStop == null ? "none" : "not a live foreground thread");
                stopped.Dispose();
                Check("after a stop, disposal adds no second hold that could outlast the grace", EndAfterStop.LastHold == onStop, "a second hold");
                Check("the holds end by themselves", onStop != null && onStop.Join(2000) && onDispose.Join(2000), "still running");

                // A camera that opens late (Configure more than the grace after the stop) registers its close wait while the
                // first is being joined: it is joined too, to its own deadline, and the whole stays bounded (review of #49).
                EndAfterStop.closeWaits = new System.Collections.Concurrent.ConcurrentQueue<Tuple<Thread, DateTime>>();
                Thread late = null, never = null;
                var neverDeadline = DateTime.MaxValue;
                var first = new Thread(() =>
                {
                    Thread.Sleep(300);
                    late = new Thread(() => Thread.Sleep(1500)) { Name = "late close" };
                    late.Start();
                    EndAfterStop.AddCloseWait(late, DateTime.UtcNow.AddSeconds(10));
                    never = new Thread(() => Thread.Sleep(Timeout.Infinite)) { Name = "never closes", IsBackground = true };
                    never.Start();
                    neverDeadline = DateTime.UtcNow.AddSeconds(2);
                    EndAfterStop.AddCloseWait(never, neverDeadline);
                    Thread.Sleep(300);
                }) { Name = "first close" };
                first.Start();
                EndAfterStop.AddCloseWait(first, DateTime.UtcNow.AddSeconds(10));
                var joining = Stopwatch.StartNew();
                var names = EndAfterStop.JoinCloseWaits();
                var took = joining.Elapsed.TotalSeconds;
                var over = (DateTime.UtcNow - neverDeadline).TotalSeconds;
                Check("a close wait registered while the first is joined is joined too", names == "first close, late close, never closes" && !late.IsAlive, names + (late != null && late.IsAlive ? "; the late close still running" : ""));
                // never's deadline is 2.3 s from the start. The join ends within 2.5 s of never's own registered deadline (the
                // Video tests' margin for a loaded machine's stall); first's and late's 10 s deadlines are far later, so a join to the wrong one misses by seconds.
                Check("... and a wait that never ends holds the join only to its own deadline", never.IsAlive && took >= 2.2 && over < 2.5,
                    took.ToString("0.00") + " s, " + over.ToString("0.00") + " s past never's deadline");
                EndAfterStop.closeWaits = new System.Collections.Concurrent.ConcurrentQueue<Tuple<Thread, DateTime>>();
            }

            Faults.Checks();

            Console.WriteLine("Two servers on one port:");
            {
                var first = Server().Generate().Subscribe(_ => { }, _ => { });
                // The first answering before the second starts, so the two threads cannot race to bind.
                using (var socket = new RequestSocket(">" + Endpoint)) Check("the first server answers", Ok(Ask(socket, new { cmd = "status" })), "no reply");
                Exception second = null;
                var failedAt = new ManualResetEvent(false);
                var other = Server().Generate().Subscribe(_ => { }, e => { second = e; failedAt.Set(); });
                failedAt.WaitOne(5000);
                Check("the second ends with an error naming the port in use", second is NetMQ.AddressAlreadyInUseException, second == null ? "no error" : second.GetType().Name);
                other.Dispose();
                first.Dispose();
                // The second's socket was never closed, so NetMQ's cleanup
                // waited for it forever. Last, as it ends NetMQ for this process.
                var cleanup = System.Threading.Tasks.Task.Run(() => NetMQConfig.Cleanup(true));
                Check("... and closes its socket: NetMQ's cleanup returns within 5 s", cleanup.Wait(5000), "it did not");
            }

            Console.WriteLine(failed == 0 ? "All checks passed." : failed + " check(s) failed.");
            return failed == 0 ? 0 : 1;
        }
    }
}
