using Bonsai;
using System;
using System.ComponentModel;
using System.Reactive.Disposables;
using System.Reactive.Linq;

namespace CoenRigs.Vision
{
    /// <summary>One frame ProjectorDisplay drew: its number from the first, and whether the sync square was white on it.</summary>
    public class ProjectorFrame
    {
        /// <summary>The frame's number, 0 for the first DrawStimuli tick.</summary>
        public long FrameNumber { get; set; }

        /// <summary>Whether the sync square was drawn white on this frame (black when false).</summary>
        public bool SyncSquareWhite { get; set; }
    }

    /// <summary>
    /// The sync square's level on each frame: SyncSquare's latest value, black (false) until the first. A completion of
    /// the levels is ignored, so a task sender that completes (Preflight's ProjectorCode) leaves the last level drawn and
    /// later sends still reach the square. A run whose level never changed says so at its end in one warning line on stderr (a "Name: warning:" line, which a controller logs without failing the run): an auditory-only session sends none.
    /// </summary>
    [Combinator]
    [Description("Each frame with its number and the sync square's level on it (Item2, a ProjectorFrame): SyncSquare's latest value, black (false) until the first; the levels' completion is ignored. Inputs: the frames (DrawStimuli), the levels (SyncSquare).")]
    [WorkflowElementCategory(ElementCategory.Combinator)]
    public class ReadSyncSquare
    {
        /// <summary>Each frame, with its number and the level drawn on it.</summary>
        public IObservable<Tuple<TFrame, ProjectorFrame>> Process<TFrame>(IObservable<TFrame> frames, IObservable<bool> levels)
        {
            return Observable.Create<Tuple<TFrame, ProjectorFrame>>(observer =>
            {
                var gate = new object();
                var level = false;
                var changed = false;
                var count = 0L;
                var read = levels.Subscribe(value =>
                {
                    lock (gate)
                    {
                        changed |= value != level;
                        level = value;
                    }
                }, observer.OnError, () => { });
                var drawn = frames.Subscribe(value =>
                {
                    ProjectorFrame frame;
                    lock (gate) frame = new ProjectorFrame { FrameNumber = count++, SyncSquareWhite = level };
                    observer.OnNext(Tuple.Create(value, frame));
                }, observer.OnError, observer.OnCompleted);
                return new CompositeDisposable(read, drawn, Disposable.Create(() =>
                {
                    if (count > 0 && !changed)
                        Console.Error.WriteLine("ReadSyncSquare: warning: the sync square stayed black for all " + count + " frames: nothing sent SyncSquare a change this run.");
                }));
            });
        }
    }
}
