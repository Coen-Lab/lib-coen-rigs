using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace OpenRigs.Control
{
    /// <summary>
    /// ControlServer's in headless Bonsai (--no-editor). Once the workflow begins to end (its error, as Bonsai's player
    /// writes it to stderr; the controller's stop; an exception that came back out of the workflow; or the teardown
    /// reaching ControlServer), the teardown is given <see cref="Seconds"/>, and a teardown still not done then ends
    /// Bonsai: exit code 1 after an error, 0 after the stop. A teardown held up (threads waiting on each other's locks)
    /// otherwise kept Bonsai running, its devices streaming and its port deaf, until the controller killed it (a Zapit rig,
    /// 28 Nov 2026). The teardown is known to be done when the event that began it on ControlServer's events thread
    /// returns, or, in the player with a layout (the rig's), when Bonsai ends its message loop after the teardown
    /// (Application.ApplicationExit); after that, Bonsai's foreground threads (a video file closing, the manifest's final
    /// write) are given <see cref="AfterSeconds"/>. A teardown neither can see (the player without a layout, an error raised
    /// elsewhere) is given AfterSeconds alone. Headless Bonsai exits 0 after an error, so a workflow that ended with no stop
    /// before it exits 1, a stop that comes later included (<see cref="ControlState.EndedOnError"/>). One per process: a
    /// ControlServer subscribed again cancels the earlier one's watch. Nothing in the editor.
    /// </summary>
    public sealed class TeardownWatchdog
    {
        /// <summary>The seconds the teardown is given: a teardown that ends takes one or two (a device's port, a thread joined).</summary>
        internal static double Seconds = 10;

        /// <summary>The seconds Bonsai is given to end once the teardown is done, or a teardown this cannot see: above a video
        /// file's close (FfmpegVideoWriter, 20 s) and the manifest's wait for it (25 s).</summary>
        internal static double AfterSeconds = 60;

        static readonly object beforeExitGate = new object();

        /// <summary>Gets what Bonsai's end by a watchdog (this one or EndAfterStop) runs before Environment.Exit, where no time
        /// limit applies, in the order added (<see cref="AddBeforeExit"/>): ZapitDaq zeroes its NI lines there. The process-exit
        /// handlers that run after it share 2 s on .NET Framework, so a second zeroing there may be cut short.</summary>
        public static Action BeforeExit { get; internal set; }

        /// <summary>Adds <paramref name="action"/> to what runs before a watchdog's Environment.Exit (<see cref="BeforeExit"/>).</summary>
        /// <param name="action">What must happen before the exit.</param>
        public static void AddBeforeExit(Action action)
        {
            lock (beforeExitGate) BeforeExit = (Action)Delegate.Combine(BeforeExit, action);
        }

        readonly ControlState state;
        readonly bool layoutPlayer;
        readonly double seconds = Seconds;
        readonly double afterSeconds = AfterSeconds;
        readonly ManualResetEventSlim done = new ManualResetEventSlim(false);
        readonly ManualResetEventSlim cancelled = new ManualResetEventSlim(false);
        int began;

        // The process's watchdog, the latest ControlServer's, under armGate: stderr's wrapper and the process-exit handler
        // are hooked once (hooked) and act for it.
        static readonly object armGate = new object();
        static TeardownWatchdog current;
        static bool hooked;

        /// <summary>Whether a teardown this can see is under way on ControlServer's events thread (the stop queued or being
        /// sent, or the teardown an event began there), set by ControlServer.</summary>
        internal Func<bool> TeardownOnEvents = () => false;

        internal TeardownWatchdog(ControlState state, bool layoutPlayer)
        {
            this.state = state;
            this.layoutPlayer = layoutPlayer;
        }

        static TeardownWatchdog Current { get { lock (armGate) return current; } }

        /// <summary>The watchdog for this workflow in headless Bonsai, armed on the thread that subscribes it (Bonsai's main
        /// thread); null in the editor.</summary>
        internal static TeardownWatchdog ArmHeadless(ControlState state)
        {
            if (!Environment.GetCommandLineArgs().Contains("--no-editor")) return null;
            // The player with a layout made its tray menu, a control, on this thread before it subscribed, which installs
            // WinForms' context; it ends its message loop once the teardown is done. The one without a layout does neither.
            var watchdog = new TeardownWatchdog(state, SynchronizationContext.Current is WindowsFormsSynchronizationContext);
            lock (armGate)
            {
                // A ControlServer subscribed again in this process (a second run, a nested group): the earlier one's watch,
                // started at its disposal, would end this healthy run.
                if (current != null) current.Cancel();
                current = watchdog;
                if (!hooked)
                {
                    hooked = true;
                    AppDomain.CurrentDomain.ProcessExit += (sender, e) => Current?.Exiting();
                    Console.SetError(new RunnerErrors(Console.Error, null));
                }
            }
            if (watchdog.layoutPlayer) Application.ApplicationExit += (sender, e) => watchdog.Done();
            return watchdog;
        }

        // Bonsai is exiting: a workflow that ended with no stop before it ended on an error (or ended by itself, early).
        // No lock is waited on: a thread held up may hold the state's.
        void Exiting()
        {
            if (Environment.ExitCode == 0 && !state.EndedOnStop) Environment.ExitCode = 1;
        }

        /// <summary>A newer ControlServer's watchdog replaced this one: its watch, if started, ends nothing.</summary>
        void Cancel() { cancelled.Set(); }

        /// <summary>Bonsai's player wrote the workflow's error: it ended on an error, unless the stop came first, and the
        /// watch starts.</summary>
        internal void Errored()
        {
            errored = true;
            state?.EndOnError();
            Began("the workflow's error");
        }

        volatile bool errored;
        volatile string detached;

        /// <summary>The seconds the teardown is given, as text.</summary>
        internal string SecondsText { get { return Text(seconds); } }

        /// <summary>Whether Bonsai's player has written the workflow's error (so a teardown under way is the workflow's).</summary>
        internal bool RunnerErrored { get { return errored; } }

        /// <summary>A subscriber's exception detached ControlServer alone from the workflow (<paramref name="why"/>), the
        /// rest of it running on with the port closed, and no teardown to wait for: the watch, started now if not already,
        /// ends Bonsai after <see cref="Seconds"/>, saying so.</summary>
        internal void Detached(string why)
        {
            detached = why;
            Began(why);
        }

        /// <summary>The workflow began to end: starts the watch, once.</summary>
        internal void Began(string why)
        {
            if (Interlocked.Exchange(ref began, 1) != 0 || !(seconds > 0)) return;
            new Thread(() => Watch(why)) { IsBackground = true, Name = "ControlServer teardown watchdog" }.Start();
        }

        /// <summary>Whether the workflow's end has been seen (the watch started, or would have, were it armed).</summary>
        internal bool HasBegun { get { return Volatile.Read(ref began) != 0; } }

        /// <summary>The teardown is done.</summary>
        internal void Done() { done.Set(); }

        void Watch(string why)
        {
            string message;
            var first = WaitHandle.WaitAny(new[] { done.WaitHandle, cancelled.WaitHandle }, TimeSpan.FromSeconds(seconds));
            if (first == 1) return;
            if (first == 0)
            {
                // A foreground thread that never ends (one waiting on a device whose teardown never came) keeps Bonsai running.
                if (cancelled.Wait(TimeSpan.FromSeconds(afterSeconds))) return;
                message = "Bonsai was still running " + Text(afterSeconds) + " s after the workflow's teardown, held up by a thread that never ended";
            }
            else if (detached != null)
                message = "Bonsai was still running " + Text(seconds) + " s after " + detached + ", the rest of the workflow running on with the port closed";
            else if (layoutPlayer || TeardownOnEvents())
                message = "Bonsai was still tearing down the workflow " + Text(seconds) + " s after " + why + ", slow or held up";
            else
            {
                if (cancelled.Wait(TimeSpan.FromSeconds(afterSeconds - seconds))) return;
                message = "Bonsai was still running " + Text(afterSeconds) + " s after " + why;
            }
            var code = state.EndedOnStop ? 0 : 1;
            End("ControlServer: " + message + ", so ControlServer ends it with exit code " + Text(code), code);
        }

        /// <summary>The milliseconds <see cref="End"/> waits for its stderr line before it goes on without it.</summary>
        internal const int SayMilliseconds = 500;

        /// <summary>
        /// Ends Bonsai with <paramref name="code"/>, saying why on stderr. The kill that cuts a held-up exit short starts
        /// first (3 s), so nothing below can keep Bonsai running. Then the reason, written on a thread of its own and waited
        /// on <see cref="SayMilliseconds"/> at most, so a stderr write that blocks (a full pipe, its lock held by a thread
        /// held up) costs half a second, and a zeroing that never returns (an NI call on a hung card) cannot lose it: the
        /// kill would end Bonsai with exit code -1 and no reason anywhere. Then what must happen before the exit
        /// (<see cref="BeforeExit"/>: the NI lines zeroed) runs with no time limit but the kill's; then Environment.Exit
        /// runs the process-exit handlers, which share 2 s on .NET Framework.
        /// </summary>
        internal static void End(string message, int code)
        {
            var kill = new Thread(() =>
            {
                Thread.Sleep(3000);
                Process.GetCurrentProcess().Kill();
            }) { IsBackground = true, Name = "Bonsai's end, cut short" };
            kill.Start();
            Say(message);
            try { BeforeExit?.Invoke(); }
            catch (Exception error) { Say("... and what runs before the exit threw " + error.GetType().Name + ": " + error.Message); }
            Environment.Exit(code);
        }

        // Writes the line to stderr on a thread of its own, waiting SayMilliseconds at most for it.
        static void Say(string line)
        {
            var say = new Thread(() =>
            {
                try
                {
                    Console.Error.WriteLine(line);
                    Console.Error.Flush();
                }
                catch (Exception) { }   // stderr closed: nothing to say it on
            }) { IsBackground = true, Name = "Bonsai's end, why" };
            say.Start();
            say.Join(SayMilliseconds);
        }

        static string Text(double value) { return value.ToString(CultureInfo.InvariantCulture); }

        // Bonsai's player writes the workflow's error to stderr (Bonsai.Editor.WorkflowRunner's OnError) before it disposes the workflow:
        // the first sign of an error, whichever node raised it, before a teardown that may be held up before it reaches
        // ControlServer. Everything is passed through. Acts for the process's watchdog unless given one (the tests).
        internal sealed class RunnerErrors : TextWriter
        {
            readonly TextWriter inner;
            readonly TeardownWatchdog watchdog;

            internal RunnerErrors(TextWriter inner, TeardownWatchdog watchdog)
            {
                this.inner = inner;
                this.watchdog = watchdog;
            }

            public override Encoding Encoding { get { return inner.Encoding; } }
            public override void Write(char value) { inner.Write(value); }
            public override void Write(string value) { inner.Write(value); }
            public override void Write(char[] buffer, int index, int count) { inner.Write(buffer, index, count); }
            public override void WriteLine() { inner.WriteLine(); }
            // A string is never matched: text that merely contains "Exception", from anywhere, must not begin a watch,
            // as a watch ends Bonsai.
            public override void WriteLine(string value) { inner.WriteLine(value); }
            public override void Flush() { inner.Flush(); }

            public override void WriteLine(object value)
            {
                if (value is Exception && FromRunner()) (watchdog ?? Current)?.Errored();
                inner.WriteLine(value);
            }

            // The runner is matched exactly: a frame's declaring type, or for the closures and lambdas the compiler nests in
            // it its outermost declaring type, must be one of Runners. A false begin would end a healthy experiment; a
            // missed one only delays the end (the watchdog still starts when the teardown reaches ControlServer, or after
            // AfterSeconds), so nothing looser than the type Bonsai ships is matched. Bonsai 2.9.0 and 2.9.1 (the lab's
            // workflow repos) have Bonsai.Editor.WorkflowRunner in Bonsai.Editor.dll and no other runner type. Any frame is
            // matched, not the writer's caller alone: RunLayout's error lambda only calls Console.Error.WriteLine(Object),
            // and the x64 JIT tail-calls it, leaving no frame of its own (2.9.0's, 29 Nov 2026). So in the player with a
            // layout only an error raised on the main thread, under RunLayout, is seen, and code on that thread writing an
            // exception object is taken for the error (src/OpenRigs.Control/README.md says both).
            static readonly string[] Runners = { "Bonsai.Editor.WorkflowRunner" };

            static bool FromRunner()
            {
                return new StackTrace().GetFrames().Any(frame =>
                {
                    var type = frame.GetMethod()?.DeclaringType;
                    while (type != null && type.DeclaringType != null) type = type.DeclaringType;
                    return type != null && Array.IndexOf(Runners, type.FullName) >= 0;
                });
            }
        }
    }
}
