using CoenRigs.Vision;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reactive.Subjects;

namespace CoenRigs.Devices.Tests
{
    /// <summary>
    /// ReadSyncSquare on its own, no window: each frame's number and the sync square's level, the syncSquareWhite and
    /// frameNumber columns of Projector-Display_Frames (SyncSquareTests runs it inside ProjectorDisplay).
    /// </summary>
    [TestClass]
    public class ReadSyncSquareTests
    {
        // Frames and levels sent in the order given ('f' a frame, 'W' white, 'B' black, 'c' the levels complete), with
        // what came out, how the output ended and what was written to stderr once the subscription was disposed.
        static (List<ProjectorFrame> Frames, Exception Error, bool Completed, string Stderr) Run(string steps, Action<Subject<int>, Subject<bool>> after = null)
        {
            var frames = new Subject<int>();
            var levels = new Subject<bool>();
            var seen = new List<ProjectorFrame>();
            Exception error = null;
            var completed = false;
            var written = new StringWriter();
            var console = Console.Error;
            Console.SetError(written);
            try
            {
                using (new ReadSyncSquare().Process(frames, levels).Subscribe(f => { Assert.AreEqual(seen.Count, f.Item1); seen.Add(f.Item2); }, e => error = e, () => completed = true))
                {
                    foreach (var step in steps)
                    {
                        if (step == 'f') frames.OnNext(seen.Count);
                        else if (step == 'W') levels.OnNext(true);
                        else if (step == 'B') levels.OnNext(false);
                        else if (step == 'c') levels.OnCompleted();
                    }
                    after?.Invoke(frames, levels);
                }
            }
            finally { Console.SetError(console); }
            return (seen, error, completed, written.ToString());
        }

        static string Levels(IEnumerable<ProjectorFrame> frames) => new string(frames.Select(f => f.SyncSquareWhite ? 'W' : 'B').ToArray());

        // Black until the first level; then each frame carries the latest level sent before it, numbered from 0.
        [TestMethod]
        public void EachFrameCarriesTheLatestLevelAndItsNumber()
        {
            var run = Run("ffWfffBfWWfBBf");
            Assert.IsNull(run.Error);
            CollectionAssert.AreEqual(Enumerable.Range(0, 8).Select(k => (long)k).ToList(), run.Frames.Select(f => f.FrameNumber).ToList());
            Assert.AreEqual("BBWWWBWB", Levels(run.Frames));
            Assert.AreEqual("", run.Stderr);
        }

        // A sender that completes (Preflight's ProjectorCode) leaves its last level drawn, and the frames go on.
        [TestMethod]
        public void TheLevelsCompletingLeavesTheLastLevelAndTheFramesGoOn()
        {
            var run = Run("fWfcfff");
            Assert.IsNull(run.Error);
            Assert.IsFalse(run.Completed, "the output ended with the levels");
            Assert.AreEqual("BWWWW", Levels(run.Frames));
        }

        // The frames' end is the output's; a level sender's error is the output's.
        [TestMethod]
        public void TheFramesEndItAndALevelsErrorStopsIt()
        {
            Assert.IsTrue(Run("fWf", (frames, levels) => frames.OnCompleted()).Completed);
            var failed = Run("fWf", (frames, levels) => levels.OnError(new InvalidOperationException("sender failed")));
            Assert.AreEqual("sender failed", failed.Error?.Message);
        }

        // A run whose square never changed says so once, at its end, as a warning a controller logs without failing the run:
        // an auditory-only session, or a sender that only ever sent black.
        [TestMethod]
        public void ASquareThatNeverChangedWarnsAtTheEnd()
        {
            foreach (var steps in new[] { "fff", "BfBff" })
            {
                var run = Run(steps);
                Assert.AreEqual("ReadSyncSquare: warning: the sync square stayed black for all 3 frames: nothing sent SyncSquare a change this run." + Environment.NewLine, run.Stderr, steps);
            }
            Assert.AreEqual("", Run("fWfBf").Stderr, "a square that changed");
            Assert.AreEqual("", Run("").Stderr, "no frame drawn");
        }
    }
}
