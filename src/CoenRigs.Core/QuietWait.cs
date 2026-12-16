using System;
using System.Collections.Generic;

namespace CoenRigs.Core
{
    /// <summary>
    /// A trial's quiet waits on the Harp clock, counted from the interval's start: the trial start needs every spout released for
    /// lickQuietSeconds (a held contact blocks it), and the wheel's distance (forward and back added) within wheelQuietCm over
    /// the last wheelQuietSeconds; with a start gate (a freely moving mouse in its start zone, say), the gate open as well. The start
    /// is the first moment at or after earliest at which all of them hold. With every wait off and no gate, the start is
    /// earliest. One class for every task, so all of them wait alike. Not thread-safe, as a List is not: a task calls it
    /// under the one lock its lick, wheel, gate and clock inputs share.
    /// </summary>
    public class QuietWait
    {
        /// <summary>The longest quiet wait, in seconds, lick or wheel: a longer one is a typo, not a training stage.</summary>
        public const double MaxQuietSeconds = 10;
        /// <summary>The most wheel travel, in cm, a wheel quiet wait may allow.</summary>
        public const double MaxWheelQuietCm = 20;

        readonly double earliest, lickQuietSeconds, wheelQuietSeconds, wheelQuietCm;

        /// <summary>
        /// What is wrong with the lick quiet wait, empty when nothing is: a finite number from 0 to MaxQuietSeconds. A task
        /// checks it where its file holds it (a training stage or the task) when it loads the file, and WheelProblems
        /// likewise; the constructor refuses both.
        /// </summary>
        public static List<string> LickProblems(double lickQuietSeconds)
        {
            var problems = new List<string>();
            Check(problems, "lickQuietSeconds", lickQuietSeconds, MaxQuietSeconds, "s");
            return problems;
        }

        /// <summary>
        /// What is wrong with the wheel quiet wait, empty when nothing is: each a finite number from 0, the seconds at most
        /// MaxQuietSeconds and the cm at most MaxWheelQuietCm. wheelQuietSeconds 0 is the only off; wheelQuietCm 0 allows no movement.
        /// </summary>
        public static List<string> WheelProblems(double wheelQuietSeconds, double wheelQuietCm)
        {
            var problems = new List<string>();
            Check(problems, "wheelQuietSeconds", wheelQuietSeconds, MaxQuietSeconds, "s");
            Check(problems, "wheelQuietCm", wheelQuietCm, MaxWheelQuietCm, "cm");
            return problems;
        }

        static void Check(List<string> problems, string name, double value, double max, string unit)
        {
            if (double.IsNaN(value) || double.IsInfinity(value) || value < 0 || value > max)
                problems.Add(string.Format("{0} is {1}, not from 0 to {2} {3}", name, value, max, unit));
        }
        readonly Queue<KeyValuePair<double, double>> moves = new Queue<KeyValuePair<double, double>>();  // (Harp time, cm) in the window
        double lickSince, wheelSince, lastWheel, recentCm, gateSince;
        bool held, gateOpen;
        readonly bool gated;

        /// <summary>
        /// Starts the waits for one interval, with no start gate.
        /// </summary>
        /// <param name="intervalStart">Harp time the interval began, where both waits start.</param>
        /// <param name="earliest">The soonest the trial may start: the interval's end less the lead.</param>
        /// <param name="lickQuietSeconds">How long every spout must be released before the trial starts; 0 for no lick wait.</param>
        /// <param name="wheelQuietSeconds">The window the wheel's travel is counted over; 0 for no wheel wait.</param>
        /// <param name="wheelQuietCm">The most travel, in cm, the window may hold; 0 for none.</param>
        /// <param name="wheelAtStart">The wheel's distance in cm at the interval's start, NaN if none has been read.</param>
        /// <param name="lickHeld">Whether a spout is touched at the interval's start.</param>
        public QuietWait(double intervalStart, double earliest, double lickQuietSeconds, double wheelQuietSeconds, double wheelQuietCm, double wheelAtStart, bool lickHeld)
            : this(intervalStart, earliest, lickQuietSeconds, wheelQuietSeconds, wheelQuietCm, wheelAtStart, lickHeld, false, false)
        {
        }

        /// <summary>
        /// Starts the waits for one interval as the constructor above, with a start gate when <paramref name="gated"/>: the trial
        /// starts only while the gate is open, and no sooner than it last opened.
        /// </summary>
        /// <param name="intervalStart">Harp time the interval began, where the waits start.</param>
        /// <param name="earliest">The soonest the trial may start: the interval's end less the lead.</param>
        /// <param name="lickQuietSeconds">How long every spout must be released before the trial starts; 0 for no lick wait.</param>
        /// <param name="wheelQuietSeconds">The window the wheel's travel is counted over; 0 for no wheel wait.</param>
        /// <param name="wheelQuietCm">The most travel, in cm, the window may hold; 0 for none.</param>
        /// <param name="wheelAtStart">The wheel's distance in cm at the interval's start, NaN if none has been read.</param>
        /// <param name="lickHeld">Whether a spout is touched at the interval's start.</param>
        /// <param name="gated">Whether the start waits for a gate; false for no gate (gateOpen is then ignored).</param>
        /// <param name="gateOpen">Whether the gate is open at the interval's start; open then holds nothing.</param>
        public QuietWait(double intervalStart, double earliest, double lickQuietSeconds, double wheelQuietSeconds, double wheelQuietCm, double wheelAtStart, bool lickHeld, bool gated, bool gateOpen)
        {
            var problems = LickProblems(lickQuietSeconds);
            problems.AddRange(WheelProblems(wheelQuietSeconds, wheelQuietCm));
            if (double.IsNaN(intervalStart) || double.IsInfinity(intervalStart)) problems.Add("the interval's start is " + intervalStart);
            if (double.IsNaN(earliest) || double.IsInfinity(earliest)) problems.Add("the earliest start is " + earliest);
            if (problems.Count > 0) throw new ArgumentException("QuietWait: " + string.Join("; ", problems) + ".");
            this.earliest = earliest;
            this.lickQuietSeconds = lickQuietSeconds;
            this.wheelQuietSeconds = wheelQuietSeconds;
            this.wheelQuietCm = wheelQuietCm;
            lickSince = wheelSince = gateSince = intervalStart;
            lastWheel = wheelAtStart;
            held = lickHeld;
            this.gated = gated;
            this.gateOpen = gated && gateOpen;
        }

        /// <summary>The start gate opened or closed at Harp time now: closed holds the start; opening lets it come no sooner than
        /// now. Opening while open changes nothing. Refused on a wait with no gate.</summary>
        public void Gate(bool open, double now)
        {
            if (!gated) throw new InvalidOperationException("QuietWait: this wait has no start gate.");
            if (open && !gateOpen) gateSince = Math.Max(gateSince, now);
            gateOpen = open;
        }

        /// <summary>A spout touched or released at Harp time now (anyHeld: any spout still touched) restarts the lick wait.</summary>
        public void Lick(bool anyHeld, double now)
        {
            held = anyHeld;
            lickSince = Math.Max(lickSince, now);
        }

        /// <summary>The wheel's distance in cm at Harp time now: once the travel within the last wheelQuietSeconds passes wheelQuietCm,
        /// the wait restarts at the latest move that still takes it past.</summary>
        public void Wheel(double cm, double now)
        {
            if (double.IsNaN(cm)) throw new ArgumentException(string.Format("QuietWait: the wheel's distance at Harp time {0} is NaN.", now));
            var moved = double.IsNaN(lastWheel) ? 0 : Math.Abs(cm - lastWheel);
            lastWheel = cm;
            if (!(wheelQuietSeconds > 0)) return;
            while (moves.Count > 0 && moves.Peek().Key <= now - wheelQuietSeconds) recentCm -= moves.Dequeue().Value;
            if (moved == 0) return;
            moves.Enqueue(new KeyValuePair<double, double>(now, moved));
            recentCm += moved;
            while (moves.Count > 0 && recentCm > wheelQuietCm)
            {
                var oldest = moves.Dequeue();
                recentCm -= oldest.Value;
                wheelSince = Math.Max(wheelSince, oldest.Key);
            }
            if (moves.Count == 0) recentCm = 0;   // no rounding left over from the moves dropped
        }

        /// <summary>When the trial starts if nothing more restarts a wait (infinity while a spout is held or the start gate is closed): exact, not rounded to a clock tick.</summary>
        public double TrialStartTime
        {
            get
            {
                if (lickQuietSeconds > 0 && held) return double.PositiveInfinity;
                if (gated && !gateOpen) return double.PositiveInfinity;
                var quiet = Math.Max(earliest, Math.Max(lickQuietSeconds > 0 ? lickSince + lickQuietSeconds : 0, wheelSince + wheelQuietSeconds));
                return gated ? Math.Max(quiet, gateSince) : quiet;
            }
        }

        /// <summary>The soonest the trial may start, as given.</summary>
        public double Earliest { get { return earliest; } }
    }
}
