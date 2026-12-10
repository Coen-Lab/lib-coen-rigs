using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reactive;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using NetMQ;
using NetMQ.Sockets;
using Newtonsoft.Json.Linq;

namespace OpenRigs.Control.Tests
{
    // Fault injection: an error at Go, in a device's stream or at the stop ends the workflow within seconds, its control
    // port closed, and headless Bonsai exits, non-zero after an error (a Zapit rig, 28 Nov 2026: an error at Go hung Bonsai,
    // its port deaf, until the agent killed it). Each case runs in a process of its own, as Bonsai runs a workflow: a case
    // that hangs or crashes takes only its own process with it.
    static class Faults
    {
        // The seconds a case's teardown is given before it counts as held up: the rig's must end within a few.
        const int EndSeconds = 5;

        // A device's own thread sending as fast as it can until disposed, as a Harp board's reader or a camera's grabber.
        static IObservable<int> Device(string name, Func<int, int> each)
        {
            return Observable.Create<int>(observer =>
            {
                var stop = new CancellationTokenSource();
                var thread = new Thread(() =>
                {
                    for (var i = 0; !stop.IsCancellationRequested; i++)
                    {
                        int value;
                        try { value = each(i); }
                        catch (Exception error)
                        {
                            observer.OnError(error);
                            return;
                        }
                        observer.OnNext(value);
                    }
                }) { IsBackground = true, Name = name };
                thread.Start();
                return Disposable.Create(stop.Cancel);
            });
        }

        // The incident's shape, in Rx 2.2.5 as Bonsai runs it: a Harp value into a BehaviorSubject (a ReplaySubject, which
        // calls its observers under its lock), sampled on each camera frame into ReportMetric, and Go into a Zip whose
        // selector throws (TrialRules.Create). The branches are merged as Bonsai merges a workflow's.
        static IObservable<Unit> Workflow(string fault, ControlServer server)
        {
            var harp = new ReplaySubject<double>(1);
            var harpValues = Device("harp", i => i).Select(i => (double)i).Do(harp.OnNext);
            var frames = Device("camera", i =>
            {
                if (fault == "device-throws" && i == 20000) throw new InvalidOperationException("the camera failed (fault injected)");
                return i;
            });
            var metric = new ReportMetric { Name = "harpAtFrame" }.Process(harp.Sample(frames));
            var go = server.Generate().Where(e => e.Kind == ControlEventKind.Go).Take(1).Zip(Observable.Return(true), (e, _) =>
            {
                if (Array.IndexOf(ErrorAtGo, fault) >= 0)
                    throw new InvalidOperationException("The task file's curriculum is empty (fault injected at Go)");
                if (fault == "go-hangs") Thread.Sleep(Timeout.Infinite);
                return e;
            });
            var branches = new List<IObservable<Unit>>
            {
                go.IgnoreElements().Select(_ => Unit.Default),
                harpValues.IgnoreElements().Select(_ => Unit.Default),
                metric.IgnoreElements().Select(_ => Unit.Default),
            };
            if (fault == "stop-throws")
                branches.Add(Observable.Create<Unit>(_ => Disposable.Create(() => { throw new InvalidOperationException("a device's teardown threw (fault injected)"); })));
            // EndAfterStop in the workflow, disposed before the teardown holds up, its grace (1 s) shorter than the watchdog's
            // 2 s, so it is the one that ends Bonsai.
            if (fault == "eas-exit-zero-hangs")
                branches.Add(Observable.Create<Unit>(_ => EndAfterStop.Start(1.0, 0.5)));
            // EndAfterStop as a rig's workflow has it (grace 2 s, hold 1 s), and a device that takes 1 s to close its port, so
            // the port still answers a second stop.
            if (fault == "two-stops")
            {
                branches.Add(Observable.Create<Unit>(_ => EndAfterStop.Start(2.0, 1.0)));
                branches.Add(Observable.Create<Unit>(_ => Disposable.Create(() => Thread.Sleep(1000))));
            }
            // A piece that declares a 2 s stop delay, as the lick spout stage does.
            if (fault.StartsWith("stop-delay"))
                branches.Add(new DeclareControls { Piece = "Stage", StopDelaySeconds = 2 }.Generate());
            // EndAfterStop as a rig's workflow has it (grace 2 s, hold 1 s) and a device that takes 1 s to close its port:
            // its grace is counted from the throw, not from the stop 2 s before it.
            if (fault == "stop-delay-eas")
            {
                branches.Add(Observable.Create<Unit>(_ => EndAfterStop.Start(2.0, 1.0)));
                branches.Add(Observable.Create<Unit>(_ => Disposable.Create(() => Thread.Sleep(1000))));
            }
            // EndAfterStop as a two-camera preflight has it (grace 2 s, hold 1 s) and a camera whose close takes 3 s, its wait
            // registered as OpenRigs.Zapit's camera registers it (deadline 5 s): the grace does not cut the close short
            // (audit L2-M1, 9 Dec 2026). Overrun: a close that never ends, its wait registered with a 3 s deadline.
            if (fault == "stop-close-wait" || fault == "stop-close-overrun")
            {
                branches.Add(Observable.Create<Unit>(_ => EndAfterStop.Start(2.0, 1.0)));
                branches.Add(Observable.Create<Unit>(_ => Disposable.Create(() =>
                {
                    var overrun = fault == "stop-close-overrun";
                    var wait = new Thread(() =>
                    {
                        Thread.Sleep(overrun ? Timeout.Infinite : 3000);
                        Console.WriteLine("camera closed");
                    }) { IsBackground = false, Name = "Zapit camera close" };
                    wait.Start();
                    var domain = AppDomain.CurrentDomain;
                    lock (domain)
                    {
                        var waits = domain.GetData(EndAfterStop.CloseWaitsSlot) as System.Collections.Concurrent.ConcurrentQueue<Tuple<Thread, DateTime>>;
                        if (waits == null) domain.SetData(EndAfterStop.CloseWaitsSlot, waits = new System.Collections.Concurrent.ConcurrentQueue<Tuple<Thread, DateTime>>());
                        waits.Enqueue(Tuple.Create(wait, DateTime.UtcNow.AddSeconds(overrun ? 3 : 5)));
                    }
                })));
            }
            // A device that fails during the stop's delay.
            if (fault == "stop-delay-error")
                branches.Add(DelayError.SelectMany(_ => Observable.Throw<Unit>(new InvalidOperationException("a device failed during the stop's delay (fault injected)"))));
            if (fault == "teardown-hangs" || fault == "teardown-hangs-stop" || fault == "stderr-blocks" || fault == "exit-zero-hangs" || fault == "eas-exit-zero-hangs" || fault == "stop-delay-hangs")
                branches.Add(Observable.Create<Unit>(_ => Disposable.Create(() => Thread.Sleep(Timeout.Infinite))));
            // A subscriber that throws back from OnNext at Go, its error not sent through OnError.
            if (fault == "go-onnext-throws")
                branches[0] = Observable.Create<Unit>(o => server.Generate().Subscribe(e => { if (e.Kind == ControlEventKind.Go) throw new InvalidOperationException("onnext threw (fault injected)"); }, o.OnError, o.OnCompleted));
            // The same behind an Rx operator: Rx's SafeObserver detaches the subscriber, ControlServer's subscription with
            // it, in a finally block as the throw passes, so the error can reach nothing and the rest of the workflow runs on.
            if (fault == "safe-onnext-throws")
                branches[0] = Observable.Create<Unit>(o => server.Generate().Select(e => e).Subscribe(e => { if (e.Kind == ControlEventKind.Go) throw new InvalidOperationException("onnext threw (fault injected)"); }, o.OnError, o.OnCompleted));
            // Held up before the teardown reaches ControlServer: only Bonsai's report of the error says it began.
            if (fault == "early-hang")
                branches.Insert(0, Observable.Create<Unit>(_ => Disposable.Create(() => Thread.Sleep(Timeout.Infinite))));
            // A foreground thread that never ends, as one waiting on a device whose teardown never came.
            if (fault == "foreground-hang")
                branches.Add(Observable.Create<Unit>(_ => Disposable.Create(() => new Thread(() => Thread.Sleep(Timeout.Infinite)) { IsBackground = false }.Start())));
            // A file that takes 3 s to close after the teardown on a foreground thread of its own, as the manifest's final write.
            if (fault == "slow-close")
                branches.Add(Observable.Create<Unit>(_ => Disposable.Create(() => new Thread(() => { Thread.Sleep(3000); Console.WriteLine("file closed"); }) { IsBackground = false }.Start())));
            return Observable.Merge(branches);
        }

        static readonly Subject<Unit> DelayError = new Subject<Unit>();

        static readonly string[] ErrorAtGo ={ "go-throws", "teardown-hangs", "teardown-hangs-stop", "stderr-blocks", "early-hang", "foreground-hang", "slow-close", "exit-zero-hangs", "eas-exit-zero-hangs" };

        // Stderr whose watchdog line never returns, as a full pipe or a write lock a thread held up holds; all else passes.
        sealed class BlockingErrors : System.IO.TextWriter
        {
            readonly System.IO.TextWriter inner;
            public BlockingErrors(System.IO.TextWriter inner) { this.inner = inner; }
            public override System.Text.Encoding Encoding { get { return inner.Encoding; } }
            public override void Write(char value) { inner.Write(value); }
            public override void WriteLine(object value) { inner.WriteLine(value); }
            public override void WriteLine(string value)
            {
                if (value != null && value.StartsWith("ControlServer: Bonsai was still")) Thread.Sleep(Timeout.Infinite);
                inner.WriteLine(value);
            }
        }

        // One case, in a process of its own, run as Bonsai runs a workflow, subscribed on the main thread:
        // "layout": headless, as the player with a layout (the rig's): its tray menu installs WinForms' context, and the
        //   main thread runs the message loop until the teardown is done (Finally, then Application.Exit);
        // "plain": headless, as the player without one: the main thread returns once the error is reported, the teardown
        //   going on, and Bonsai ends once its foreground threads have;
        // "editor": not headless, so no watchdog; the teardown is given EndSeconds, exit code 3 if it is held up past them.
        public static int Child(string fault, int port, string mode)
        {
            var endpoint = "tcp://127.0.0.1:" + port;
            var server = Program.Server(endpoint);
            TeardownWatchdog.Seconds = 2;
            // The close-wait cases are EndAfterStop's to end, not the watchdog's after the teardown.
            TeardownWatchdog.AfterSeconds = fault.StartsWith("stop-close") ? 10 : 4;
            var menu = mode == "layout" ? new ContextMenuStrip() : null;
            var context = SynchronizationContext.Current;
            var torn = new ManualResetEventSlim(false);
            var reported = new ManualResetEventSlim(false);
            // What must happen before a watchdog's exit, as ZapitDaq zeroing its NI lines.
            AppDomain.CurrentDomain.SetData(TeardownWatchdog.BeforeExitSlot, (Action)(() => Console.WriteLine("before exit: lines zeroed")));
            // An earlier ControlServer in this process, ended cleanly (a second run, a group subscribed again).
            if (fault == "resubscribe")
            {
                var earlier = Program.Server("tcp://127.0.0.1:" + (port + 20)).Generate().Subscribe(_ => { }, _ => { });
                Thread.Sleep(300);
                earlier.Dispose();
                Console.WriteLine("earlier server disposed");
            }
            var subscription = Workflow(fault, server).Finally(() =>
            {
                torn.Set();
                if (menu != null) context.Post(_ => Application.Exit(), null);
            }).Subscribe(
                _ => { },
                error =>
                {
                    Console.WriteLine("ended: " + error.GetType().Name + ": " + error.Message);
                    if (fault == "early-hang") Bonsai.Editor.WorkflowRunner.OnError(error);
                    reported.Set();
                },
                () =>
                {
                    Console.WriteLine("completed");
                    reported.Set();
                });
            var state = ControlState.Current;
            state.SetPhase(ExperimentPhase.Ready);
            if (fault == "stderr-blocks") Console.SetError(new BlockingErrors(Console.Error));
            // The zeroing before a watchdog's exit never returns, as an NI call on a hung USB card.
            if (fault.EndsWith("exit-zero-hangs"))
                AppDomain.CurrentDomain.SetData(TeardownWatchdog.BeforeExitSlot, (Action)(() => { Console.WriteLine("before exit: an NI call that never returns"); Thread.Sleep(Timeout.Infinite); }));
            var driver = new Thread(() => Drive(fault, endpoint, state)) { IsBackground = true };
            driver.Start();
            if (mode == "plain")
            {
                reported.Wait();
                driver.Join(10000);
                return 0;
            }
            bool finished;
            if (mode == "layout")
            {
                Application.Run();
                finished = true;
            }
            else finished = torn.Wait(EndSeconds * 1000);
            driver.Join(10000);
            Console.WriteLine(finished ? "torn down" : "teardown held up");
            // Closed once the teardown's last disposal returns to the events thread, within a second.
            var closed = false;
            for (var w = Stopwatch.StartNew(); !(closed = PortFree(port)) && w.ElapsedMilliseconds < 1000;) Thread.Sleep(50);
            Console.WriteLine(closed ? "port closed" : "port still bound");
            Thread.Sleep(500);   // what the teardown's own thread writes after the last disposal (the events thread's catch)
            GC.KeepAlive(subscription);
            return finished ? 0 : 3;
        }

        // The controller's requests, as the agent sends them, from a thread of their own.
        static void Drive(string fault, string endpoint, ControlState state)
        {
            Thread.Sleep(300);   // the devices running
            // A socket per request: one whose request went unanswered can send no other.
            Func<object, string> ask = request =>
            {
                using (var socket = new RequestSocket(">" + endpoint)) return Program.Ask(socket, request).ToString(Newtonsoft.Json.Formatting.None);
            };
            if (fault.StartsWith("go-") || fault.StartsWith("safe-") || Array.IndexOf(ErrorAtGo, fault) >= 0) Console.WriteLine("go: " + ask(new { cmd = "go" }));
            if (fault == "go-hangs")
            {
                Thread.Sleep(300);
                var status = JObject.Parse(ask(new { cmd = "status" }));
                Console.WriteLine("status while Go's work hangs: " + ((bool)status["ok"] ? "answered" : (string)status["why"]));
            }
            if (fault == "resubscribe")
            {
                Thread.Sleep(5000);   // a healthy run going on past the watchdog's 2 s from the earlier server's disposal
                Console.WriteLine("status at 5 s: " + ask(new { cmd = "status" }).Substring(0, 11));
            }
            // A person pressing Stop on a teardown held up after an error: answered, and it changes nothing.
            if (fault.EndsWith("-stop"))
            {
                Thread.Sleep(500);
                Console.WriteLine("stop after the error: " + ask(new { cmd = "stop", why = "a stop after the error" }));
                Console.WriteLine("stop reason after it: " + (state.StopReason ?? "none"));
            }
            if (fault == "go-hangs" || fault.StartsWith("stop") || fault == "resubscribe") Console.WriteLine("stop: " + ask(new { cmd = "stop", why = "fault test" }));
            if (fault.StartsWith("stop-delay"))
            {
                Thread.Sleep(500);
                Console.WriteLine("phase in the delay: " + (string)JObject.Parse(ask(new { cmd = "status" }))["phase"]);
                if (fault == "stop-delay-error") DelayError.OnNext(Unit.Default);
                // Begun at the stop, the watchdog (2 s) would have ended Bonsai before this.
                if (fault == "stop-delay-hangs")
                {
                    Thread.Sleep(2500);
                    Console.WriteLine("alive 3 s after the stop");
                }
            }
            // Past the grace (2 s) and within the close wait's deadline (3 s): not yet ended.
            if (fault == "stop-close-overrun")
            {
                Thread.Sleep(2500);
                Console.WriteLine("alive 2.5 s after the stop");
            }
            // A person pressing Stop twice, with EndAfterStop in the workflow: the second is answered and changes nothing, the
            // stop's reason or EndAfterStop's hold (a second could outlast the grace and end a clean exit as a held-up one).
            if (fault == "two-stops")
            {
                Console.WriteLine("stop: " + ask(new { cmd = "stop", why = "first" }));
                var hold = EndAfterStop.LastHold;
                Console.WriteLine("second stop: " + ask(new { cmd = "stop", why = "second" }));
                Console.WriteLine("stop reason after it: " + state.StopReason);
                Console.WriteLine(hold != null && EndAfterStop.LastHold == hold ? "one hold" : "not one hold");
            }
        }

        static string Run(string fault, int port, string mode, int seconds, out int code, out double elapsed)
        {
            var exe = Assembly.GetEntryAssembly().Location;
            var start = new ProcessStartInfo(exe, "--fault " + fault + " --port " + port + " --mode " + mode + (mode == "editor" ? "" : " --no-editor"))
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            var watch = Stopwatch.StartNew();
            using (var child = Process.Start(start))
            {
                var output = child.StandardOutput.ReadToEndAsync();
                var errors = child.StandardError.ReadToEndAsync();
                if (!child.WaitForExit(seconds * 1000))
                {
                    try { child.Kill(); } catch (InvalidOperationException) { }
                    child.WaitForExit(5000);
                    code = int.MinValue;
                }
                else code = child.ExitCode;
                elapsed = watch.Elapsed.TotalSeconds;
                output.Wait(5000);
                errors.Wait(5000);
                return output.Result + errors.Result;
            }
        }

        static bool PortFree(int port)
        {
            try
            {
                using (var socket = new ResponseSocket()) socket.Bind("tcp://127.0.0.1:" + port);
                return true;
            }
            catch (NetMQException) { return false; }
        }

        // A case's process: ended within the bound, with the exit code and the lines wanted (one of a|b; !a, not a).
        static void Case(string what, string fault, string mode, int port, double within, int wantCode, params string[] wanted)
        {
            int code;
            double elapsed;
            // A process still running after 20 s is held up for good: killed, so the run goes on.
            var output = Run(fault, port, mode, 20, out code, out elapsed);
            var missing = Array.Find(wanted, w => w.StartsWith("!") ? output.Contains(w.Substring(1)) : !Array.Exists(w.Split('|'), output.Contains));
            var why = code == int.MinValue ? "still running after 20 s (killed)"
                : code != wantCode ? "exit code " + code + ", not " + wantCode
                : elapsed > within ? "ended after " + elapsed.ToString("0.0") + " s, not within " + within + " s"
                : missing == null ? null
                : missing.StartsWith("!") ? "'" + missing.Substring(1) + "' said" : "no '" + missing + "'";
            Program.Check(what, why == null, why + "\n" + output.Trim());
        }

        // The watchdog's match of the runner on the stack, without a process: only the exception object written by
        // Bonsai.Editor.WorkflowRunner, or a closure nested in it, begins the watch. The same from any other type (even one
        // named WorkflowRunner in another namespace), or a string from the runner, must not: a false begin ends Bonsai.
        static void RunnerMatch()
        {
            var seconds = TeardownWatchdog.Seconds;
            TeardownWatchdog.Seconds = 0; // Began notes the end but starts no thread
            try
            {
                Func<Action<System.IO.TextWriter>, bool> began = act =>
                {
                    var watchdog = new TeardownWatchdog(ControlState.Current, true);
                    act(new TeardownWatchdog.RunnerErrors(System.IO.TextWriter.Null, watchdog));
                    return watchdog.HasBegun;
                };
                var error = new InvalidOperationException("x");
                Program.Check("the runner's error object on stderr begins the watch", began(w => Bonsai.Editor.WorkflowRunner.OnErrorTo(w, error)), "not begun");
                Program.Check("... so does a closure nested in the runner", began(w => Bonsai.Editor.WorkflowRunner.OnErrorInClosure(w, error)), "not begun");
                Program.Check("... but an exception written by a WorkflowRunner of another namespace does not", !began(w => Bonsai.Player.WorkflowRunner.Report(w, error)), "begun");
                Program.Check("... nor a string containing Exception, written by the runner", !began(w => Bonsai.Editor.WorkflowRunner.OnStringTo(w, error.ToString())), "begun");
                Program.Check("... but an exception written from anything else does not", !began(w => w.WriteLine((object)error)), "begun");
            }
            finally { TeardownWatchdog.Seconds = seconds; }
        }

        public static void Checks()
        {
            RunnerMatch();
            Console.WriteLine("Faults, each in a process of its own:");
            const string tearing = "ControlServer: Bonsai was still tearing down the workflow 2 s after ";
            // Startup and the devices' 300 ms take about a second of each bound; the watchdog gives the teardown 2 s and
            // Bonsai 4 s once it is done, then 3 s to exit.
            Case("an error at Go with a device and a camera reporting a metric: the teardown finishes within " + EndSeconds + " s, the port closed",
                "go-throws", "editor", 5651, EndSeconds + 3, 0, "ended: InvalidOperationException: The task file's curriculum is empty", "torn down", "port closed");
            Case("... headless with a layout (the rig's), Bonsai exits by itself with code 1",
                "go-throws", "layout", 5652, EndSeconds + 3, 1, "torn down", "port closed");
            Case("a stop with nothing wrong: headless, exit code 0 at once, the port closed",
                "stop", "layout", 5653, EndSeconds + 3, 0, "ended: ExperimentStoppedException", "torn down", "port closed");
            Case("... and two stops in a workflow with EndAfterStop: the second is answered and changes nothing, one hold, exit code 0",
                "two-stops", "layout", 5675, EndSeconds + 3, 0, "stop: {\"ok\":true}", "second stop: {\"ok\":true}", "stop reason after it: first", "one hold", "torn down", "port closed", "!EndAfterStop: Bonsai was still", "!ControlServer: Bonsai was still");
            Case("a stop with EndAfterStop (grace 2 s) and a registered camera close of 3 s: the close finishes and Bonsai exits by itself, exit code 0",
                "stop-close-wait", "layout", 5681, 3 + EndSeconds, 0, "stop: {\"ok\":true}", "camera closed", "!EndAfterStop: Bonsai was still", "!ControlServer: Bonsai was still");
            Case("... and a close that never ends holds the end only to its wait's 3 s deadline, then EndAfterStop ends Bonsai with exit code 0, saying so",
                "stop-close-overrun", "layout", 5682, 3 + 1 + 3 + 1, 0, "alive 2.5 s after the stop", "EndAfterStop: Bonsai was still running 2 s after the stop (fault test) and 1 s after the close waits it was given (Zapit camera close), its teardown held up, so EndAfterStop ends it with exit code 0", "!camera closed", "!ControlServer: Bonsai was still");
            Case("a stop with a piece's 2 s stop delay: Stopping meanwhile, then thrown, exit code 0",
                "stop-delay", "layout", 5677, 2 + EndSeconds + 3, 0, "phase in the delay: Stopping", "ended: ExperimentStoppedException", "torn down", "port closed");
            Case("... with EndAfterStop (grace 2 s), whose grace starts at the throw, not the stop: exit code 0, not ended by it",
                "stop-delay-eas", "layout", 5678, 2 + EndSeconds + 3, 0, "ended: ExperimentStoppedException", "torn down", "!EndAfterStop: Bonsai was still");
            Case("... and a teardown held up after it: the watchdog begins at the throw, ending Bonsai 2 s later with code 0",
                "stop-delay-hangs", "layout", 5679, 2 + 2 + 3 + 3, 0, "alive 3 s after the stop", tearing + "the controller's stop, slow or held up, so ControlServer ends it with exit code 0");
            Case("... and an error during the delay ends the run on that error, never the stop: exit code 1",
                "stop-delay-error", "layout", 5680, 2 + EndSeconds + 3, 1, "ended: InvalidOperationException: a device failed during the stop's delay", "torn down", "!ExperimentStoppedException");
            Case("a device's teardown that throws at the stop does not crash Bonsai: exit code 0",
                "stop-throws", "layout", 5654, EndSeconds + 3, 0, "ended: ExperimentStoppedException", "ControlServer: an exception came back out of the workflow", "torn down", "port closed");
            // The camera's error holds Sample's gate as it tears the workflow down, which waits for the BehaviorSubject's lock
            // the Harp thread holds as it waits for that gate: Rx's own, so the watchdog's to end.
            Case("an error in a device's stream while ready (setup): headless, Bonsai exits with code 1, torn down or ended by the watchdog",
                "device-throws", "layout", 5655, 2 + 3 + 3, 1, "ended: InvalidOperationException: the camera failed", "torn down|" + tearing);
            Case("... and without a layout, Bonsai exits with code 1 as its main thread returns",
                "device-throws", "plain", 5656, EndSeconds + 3, 1, "ended: InvalidOperationException: the camera failed");
            Case("a teardown held up after an error at Go: ControlServer ends Bonsai with code 1",
                "teardown-hangs", "layout", 5657, 2 + 3 + 3, 1, tearing + "the workflow began to end, slow or held up");
            Case("... the NI lines zeroed before the exit, where the process-exit handlers' shared 2 s do not apply",
                "teardown-hangs", "layout", 5664, 2 + 3 + 3, 1, "before exit: lines zeroed");
            Case("... and a stop after the error (a person pressing Stop on the teardown held up) is answered and changes nothing: no stop recorded, exit code 1",
                "teardown-hangs-stop", "layout", 5665, 2 + 3 + 3, 1, "stop after the error: {\"ok\":true}", "stop reason after it: none", tearing + "the workflow began to end, slow or held up, so ControlServer ends it with exit code 1");
            Case("... the same without a layout, its main thread returning",
                "teardown-hangs-stop", "plain", 5666, EndSeconds + 3, 1, "stop after the error: {\"ok\":true}", "stop reason after it: none");
            // The reason is written on a thread of its own, waited on 0.5 s: the zeroing and the exit go on without it (the
            // kill, started first, stays the backstop).
            Case("... and with stderr blocked as the watchdog writes, Bonsai still ends within 3 s, the lines zeroed, with its exit code",
                "stderr-blocks", "layout", 5667, 2 + 3 + 3, 1, "before exit: lines zeroed");
            Case("a teardown held up before it reaches ControlServer: Bonsai's report of the error starts the watchdog, exit code 1",
                "early-hang", "layout", 5658, 2 + 3 + 3, 1, tearing + "the workflow's error, slow or held up");
            Case("... and without a layout, Bonsai exits with code 1 as its main thread returns",
                "early-hang", "plain", 5659, EndSeconds + 3, 1, "ended: InvalidOperationException: The task file's curriculum is empty");
            Case("Go's work that never returns: status and stop still answered, and ControlServer ends Bonsai after the stop with code 0",
                "go-hangs", "layout", 5660, 2 + 3 + 3, 0, "status while Go's work hangs: answered", "stop: {\"ok\":true}", tearing + "the controller's stop, slow or held up");
            Case("... and without a layout, the stop waiting behind it on the events thread",
                "go-hangs", "plain", 5661, 2 + 3 + 3, 0, "stop: {\"ok\":true}", tearing + "the controller's stop, slow or held up");
            Case("a foreground thread that never ends after the teardown: ControlServer ends Bonsai with code 1 once it has waited for it",
                "foreground-hang", "layout", 5662, 4 + 3 + 3, 1, "torn down", "ControlServer: Bonsai was still running 4 s after the workflow's teardown");
            Case("... while a file closing for 3 s after the teardown, as the manifest's final write, is left to finish: Bonsai exits by itself",
                "slow-close", "layout", 5663, 3 + 3 + 3, 1, "torn down", "file closed", "!ControlServer:");
            Case("a subscriber that throws back from Go's OnNext ends the workflow through its error path, every branch torn down, the port closed",
                "go-onnext-throws", "editor", 5668, EndSeconds + 3, 0, "ControlServer: a subscriber threw back from Go", "ended: InvalidOperationException: onnext threw", "torn down", "port closed");
            Case("... headless with a layout, Bonsai exits by itself with code 1",
                "go-onnext-throws", "layout", 5669, EndSeconds + 3, 1, "ended: InvalidOperationException: onnext threw", "torn down", "!ControlServer: Bonsai was still");
            // Re-audit RA-M1 (28 Nov 2026): the "send the workflow the error" choice was made in a catch filter, which .NET
            // runs before the SafeObserver's finally detaches ControlServer, so the error went nowhere, the watchdog was told
            // the teardown was done (60 s more on a rig), and the log said the workflow was ended through its error path.
            Case("a subscriber behind an Rx operator that throws back from Go detaches ControlServer alone: headless, the watchdog ends Bonsai after its 2 s with code 1, saying so",
                "safe-onnext-throws", "layout", 5671, 2 + 3 + 3, 1, "was detached from ControlServer as it threw", "ControlServer: Bonsai was still running 2 s after a subscriber's exception detached ControlServer from the workflow", "!so the workflow is ended through its error path", "!held up by a thread that never ended");
            Case("... and in the editor (no watchdog) the log does not claim the workflow was ended through its error path",
                "safe-onnext-throws", "editor", 5672, EndSeconds + 3, 3, "ControlServer: an exception came back out of the workflow", "!so the workflow is ended through its error path");
            // Re-audit RA-L1: the zeroing ran before the reason was written, so one that never returned lost it (exit -1, no line).
            Case("a zeroing before the exit that never returns (an NI call on a hung card): the watchdog's reason is still on stderr, the kill ending Bonsai",
                "exit-zero-hangs", "layout", 5673, 2 + 3 + 3, -1, "before exit: an NI call that never returns", tearing + "the workflow began to end, slow or held up, so ControlServer ends it with exit code 1");
            Case("... and EndAfterStop's reason too",
                "eas-exit-zero-hangs", "layout", 5674, 1 + 3 + 3, -1, "before exit: an NI call that never returns", "EndAfterStop: Bonsai was still running 1 s after the workflow began to end with no stop, after an error");
            Case("a ControlServer subscribed again after an earlier one ended: the earlier one's watch does not end the healthy run, which exits 0 at its stop",
                "resubscribe", "layout", 5670, 5 + 3 + 3, 0, "earlier server disposed", "status at 5 s: {\"ok\":true", "stop: {\"ok\":true}", "!ControlServer: Bonsai was still");
        }
    }
}

namespace Bonsai.Editor
{
    // Stands in for Bonsai's player, which writes the workflow's error to stderr from WorkflowRunner before it disposes the workflow.
    static class WorkflowRunner
    {
        // Bonsai reaches it through an Rx delegate, which the JIT does not inline; a Release build would inline this.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public static void OnError(System.Exception error) { System.Console.Error.WriteLine(error); }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public static void OnErrorTo(System.IO.TextWriter writer, System.Exception error) { writer.WriteLine(error); }

        // A closure: the compiler nests its method in a class inside WorkflowRunner.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public static void OnErrorInClosure(System.IO.TextWriter writer, System.Exception error)
        {
            System.Action write = () => writer.WriteLine(error);
            write();
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public static void OnStringTo(System.IO.TextWriter writer, string text) { writer.WriteLine(text); }
    }
}

namespace Bonsai.Player
{
    // A look-alike under another namespace, writing the exception object: it must not be matched.
    static class WorkflowRunner
    {
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public static void Report(System.IO.TextWriter writer, System.Exception error) { writer.WriteLine(error); }
    }
}
