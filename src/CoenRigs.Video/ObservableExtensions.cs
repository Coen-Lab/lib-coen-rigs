using System;
using System.Reactive;
using System.Reactive.Linq;

namespace CoenRigs.Video
{
    internal static class ObservableExtensions
    {
        /// <summary>
        /// Passes the values through with a default value in place of each one missing, by their counters (a dropped
        /// frame keeps its place, so later frames still pair with their own trigger), and passes the source's error and
        /// completion on. <paramref name="firstCounter"/> is the counter of the first frame the camera takes, so frames
        /// missing before the first value are filled too, and a warning counts them. A counter that goes back stops the
        /// sequence with an error naming <paramref name="name"/>, the camera.
        /// </summary>
        public static IObservable<TSource> FillGaps<TSource>(
            this IObservable<TSource> source,
            Func<TSource, long> counterSelector,
            long firstCounter,
            string name)
        {
            return Observable.Create<TSource>(observer =>
            {
                long? previousCounter = null;
                var gapObserver = Observer.Create<TSource>(value =>
                {
                    var counter = counterSelector(value);
                    var missing = counter - (previousCounter + 1 ?? firstCounter);
                    if (missing < 0)
                    {
                        observer.OnError(new InvalidOperationException(
                            $"{name}: the frame counter went back, from {previousCounter ?? firstCounter} to {counter}, so its frames can no longer be paired with their triggers."));
                        return;
                    }
                    if (previousCounter == null && missing > 0)
                        Console.Error.WriteLine($"TriggeredSpinnaker: warning: {name}'s first frame has FrameID {counter}, not {firstCounter}, so its first {missing} trigger(s) are taken to have given no frame.");

                    for (; missing > 0; missing--) observer.OnNext(default);
                    observer.OnNext(value);
                    previousCounter = counter;
                },
                // A camera's errors (not found, unplugged) reach the workflow: Observer.Create's default threw them on
                // the camera's own thread, where they were lost.
                observer.OnError,
                observer.OnCompleted);
                return source.SubscribeSafe(gapObserver);
            });
        }
    }
}
