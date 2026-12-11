using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Threading;
using Bonsai;

namespace OpenRigs.Control
{
    /// <summary>
    /// Ends headless Bonsai if it is still running GraceSeconds after the controller's stop (exit code 0) or after the
    /// workflow began to end for any other reason, an error (exit code 1): a device's teardown held up (the live view's
    /// publisher threads keep the process alive until every device's teardown reaches them) would otherwise keep Bonsai
    /// running until the controller kills it, and headless Bonsai exits 0 after an error. It also keeps headless Bonsai
    /// running HoldSeconds once the workflow begins to end, so devices finish closing their serial ports first: a workflow
    /// that logs nothing has no writer thread to do that, and Bonsai exiting mid-close crashed it in SerialStream.Finalize
    /// (ObjectDisposedException) on every preflight stop. A close that must not be cut short (the Zapit camera's) registers
    /// its wait in <see cref="CloseWaitsSlot"/>: once the grace has passed, each wait still running is joined up to its own
    /// deadline, again for any registered meanwhile, and Bonsai, if still running 1 s after them, is ended then. Nothing in
    /// the editor.
    /// </summary>
    [Combinator]
    [WorkflowElementCategory(ElementCategory.Source)]
    [Description("Keeps headless Bonsai running HoldSeconds once the workflow begins to end, so devices finish closing their ports, and ends it if it is still running GraceSeconds after the controller's stop (exit code 0) or after the workflow began to end for any other reason, an error (exit code 1); nothing in the editor.")]
    public class EndAfterStop
    {
        double graceSeconds = 2;
        double holdSeconds = 1;

        /// <summary>Gets or sets the seconds the workflow's own teardown is given after the stop; 0 or less leaves it to the controller's kill.</summary>
        [Description("Seconds the workflow's own teardown is given after the stop; 0 or less leaves it to the controller's kill.")]
        public double GraceSeconds { get { return graceSeconds; } set { graceSeconds = value; } }

        /// <summary>Gets or sets the seconds headless Bonsai is kept running once the workflow begins to end; 0 or less keeps it for nothing.</summary>
        [Description("Seconds headless Bonsai is kept running once the workflow begins to end, so devices finish closing their ports; 0 or less keeps it for nothing. Below GraceSeconds.")]
        public double HoldSeconds { get { return holdSeconds; } set { holdSeconds = value; } }

        /// <summary>Never gives anything; in headless Bonsai (--no-editor), watches for the stop from a background thread and holds the process once the workflow ends.</summary>
        public IObservable<string> Process()
        {
            var grace = GraceSeconds;
            var hold = HoldSeconds;
            if (grace > 0 && hold >= grace)
                return Observable.Throw<string>(new InvalidOperationException(string.Format(CultureInfo.InvariantCulture,
                    "EndAfterStop: HoldSeconds ({0}) must be below GraceSeconds ({1}), or the grace ends every clean exit", hold, grace)));
            return Observable.Create<string>(observer =>
                Environment.GetCommandLineArgs().Contains("--no-editor") ? Start(grace, hold) : Disposable.Empty);
        }

        /// <summary>The AppDomain data slot holding a ConcurrentQueue of (thread, UTC deadline): close waits registered by
        /// <see cref="AddCloseWait"/> (OpenRigs.Zapit's camera), so the end waits for each, up to its deadline.</summary>
        internal const string CloseWaitsSlot = "OpenRigs.CloseWaits";

        /// <summary>Registers <paramref name="wait"/> in <see cref="CloseWaitsSlot"/>, to be joined up to <paramref name="deadline"/> (UTC).</summary>
        internal static void AddCloseWait(Thread wait, DateTime deadline)
        {
            var domain = AppDomain.CurrentDomain;
            ConcurrentQueue<Tuple<Thread, DateTime>> waits;
            lock (domain)
            {
                waits = CloseWaits();
                if (waits == null) domain.SetData(CloseWaitsSlot, waits = new ConcurrentQueue<Tuple<Thread, DateTime>>());
            }
            waits.Enqueue(Tuple.Create(wait, deadline));
        }

        /// <summary>The seconds Bonsai is given to exit by itself once the close waits it was still running for have ended.</summary>
        internal const double AfterCloseWaitsSeconds = 1;

        /// <summary>The close waits registered in <see cref="CloseWaitsSlot"/>, or null for none.</summary>
        internal static ConcurrentQueue<Tuple<Thread, DateTime>> CloseWaits()
        {
            return AppDomain.CurrentDomain.GetData(CloseWaitsSlot) as ConcurrentQueue<Tuple<Thread, DateTime>>;
        }

        /// <summary>Joins each registered close wait still running, up to its deadline, looking again after each pass for
        /// waits registered meanwhile (a camera opened late, after the stop), so each is joined once and the whole stays
        /// bounded by the latest deadline; the names of those it joined, or null for none.</summary>
        internal static string JoinCloseWaits()
        {
            var joined = new List<Thread>();
            while (true)
            {
                var waits = CloseWaits();
                var running = waits == null ? new List<Tuple<Thread, DateTime>>() : waits.Where(wait => wait.Item1.IsAlive && !joined.Contains(wait.Item1)).ToList();
                if (running.Count == 0) break;
                foreach (var wait in running)
                {
                    joined.Add(wait.Item1);
                    var left = wait.Item2 - DateTime.UtcNow;
                    if (left > TimeSpan.Zero) wait.Item1.Join(left);
                }
            }
            return joined.Count == 0 ? null : string.Join(", ", joined.Select(thread => thread.Name));
        }

        static double armedHold;
        static int stopHeld;

        /// <summary>
        /// What Process does in headless Bonsai: arms the hold, so the controller's stop starts it (HoldOnStop) before any
        /// device's teardown, and watches for the stop when <paramref name="grace"/> is above 0. Once disposed it holds only
        /// if no stop did: a second hold after the stop's could outlast the grace and end a clean exit as a held-up one.
        /// </summary>
        public static IDisposable Start(double grace, double hold)
        {
            Volatile.Write(ref armedHold, hold);
            Volatile.Write(ref stopHeld, 0);
            var ending = new ManualResetEventSlim(false);
            if (grace > 0)
            {
                var watch = new Thread(() => Watch(ending, TimeSpan.FromSeconds(grace)));
                watch.IsBackground = true;
                watch.Name = "EndAfterStop";
                watch.Start();
            }
            // Disposed means the workflow is ending: the watch goes on, since a teardown held up is what it is for. Still
            // armed, so a second EndAfterStop disposed first takes nothing from the stop.
            return Disposable.Create(() =>
            {
                ending.Set();
                if (Volatile.Read(ref stopHeld) == 0) Hold(hold); // an ending after an error, with no stop
            });
        }

        /// <summary>Called by the control server as it takes a stop: starts the armed hold, if an EndAfterStop runs headless.</summary>
        public static Thread HoldOnStop()
        {
            var held = Hold(Volatile.Read(ref armedHold));
            if (held != null) Volatile.Write(ref stopHeld, 1);
            return held;
        }

        /// <summary>The last hold started, for the tests.</summary>
        public static Thread LastHold { get; private set; }

        /// <summary>Starts a foreground thread that keeps the process running <paramref name="seconds"/>; null for 0 or less.</summary>
        public static Thread Hold(double seconds)
        {
            if (seconds <= 0) return null;
            var hold = new Thread(() => Thread.Sleep(TimeSpan.FromSeconds(seconds)));
            hold.IsBackground = false;
            hold.Name = "EndAfterStop hold";
            hold.Start();
            LastHold = hold;
            return hold;
        }

        /// <summary>
        /// Why the workflow is ending, or null while it runs: the controller's stop (<paramref name="stopReason"/>, exit
        /// code 0), else, once the workflow began to end (<paramref name="ended"/>), an error (exit code 1).
        /// </summary>
        public static string Why(string stopReason, bool ended, out int exitCode)
        {
            exitCode = stopReason != null ? 0 : 1;
            if (stopReason != null) return "the stop (" + stopReason + ")";
            return ended ? "the workflow began to end with no stop, after an error" : null;
        }

        /// <summary>What EndAfterStop writes to stderr as it ends Bonsai; <paramref name="closeWaits"/> names the close waits it
        /// was still running for after the grace, or is null.</summary>
        public static string Message(double graceSeconds, string why, int exitCode, string closeWaits = null)
        {
            return "EndAfterStop: Bonsai was still running " + graceSeconds.ToString(CultureInfo.InvariantCulture) + " s after " + why +
                   (closeWaits == null ? "" : " and " + AfterCloseWaitsSeconds.ToString(CultureInfo.InvariantCulture) + " s after the close waits it was given (" + closeWaits + ")") +
                   ", its teardown held up, so EndAfterStop ends it with exit code " + exitCode.ToString(CultureInfo.InvariantCulture);
        }

        static void Watch(ManualResetEventSlim ending, TimeSpan grace)
        {
            string why = null;
            var code = 1;
            ControlState control = null;
            while (why == null)
            {
                var ended = ending.Wait(100);
                // Kept once seen: the control server forgets its state as it is disposed.
                control = ControlState.Current ?? control;
                // A run that began to end on an error stays one, a stop after it changing nothing (EndedOnError).
                why = Why(control == null || !control.EndedOnStop ? null : control.StopReason, ended, out code);
            }
            Thread.Sleep(grace);
            // A close still under way (the Zapit camera's) is not cut short: Bonsai exits by itself once it ends.
            var closeWaits = JoinCloseWaits();
            if (closeWaits != null) Thread.Sleep(TimeSpan.FromSeconds(AfterCloseWaitsSeconds));
            // The kill first, then the message, then the NI lines zeroed, then the exit, as ControlServer's watchdog ends it.
            TeardownWatchdog.End(Message(grace.TotalSeconds, why, code, closeWaits), code);
        }
    }
}
