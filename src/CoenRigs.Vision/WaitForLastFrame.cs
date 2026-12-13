using Bonsai;
using Bonsai.Shaders;
using OpenTK;
using OpenTK.Graphics.OpenGL4;
using System;
using System.ComponentModel;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Threading;

namespace CoenRigs.Vision
{
    /// <summary>
    /// Holds each frame of the shader window until the last one is on screen, so the driver queues no frame ahead. With
    /// VSync and no render timer the driver ran frames ahead of the screen and the light lagged its render (13 Dec 2026:
    /// 1.5.0's render to light rose from 19.0 to 25.3 ms on GREEN-DOME-1 and from 21.8 to 30.0 ms on BLUE-OPTO-1).
    /// </summary>
    [Combinator]
    [Description("Passes the sequence it is given (the projector's window) through and, at the start of every frame of the shader window, before any of the frame's drawing, waits until the last frame is on screen (GL.Finish), so the driver queues no frame ahead of the screen and what is drawn reaches the light one refresh later.")]
    [WorkflowElementCategory(ElementCategory.Combinator)]
    public class WaitForLastFrame
    {
        long waits;

        /// <summary>How many frames have waited, for tests.</summary>
        internal long Waits => Interlocked.Read(ref waits);

        /// <summary>Subscribes the sequence and makes every frame of the shader window wait for the last.</summary>
        public IObservable<TSource> Process<TSource>(IObservable<TSource> source)
        {
            return Observable.Create<TSource>(observer =>
            {
                var stopped = 0;
                // The window's queued updates run before the frame's RenderFrame subscribers, whatever order they
                // subscribed in. One is queued as each frame ends (the window's own RenderFrame event, after its
                // subscribers), for the next: a queue lost to another thread's Update is queued again a frame later.
                Action wait = () =>
                {
                    if (Volatile.Read(ref stopped) != 0) return;
                    GL.Finish();
                    Interlocked.Increment(ref waits);
                };
                var windows = new CompositeDisposable();
                windows.Add(ShaderManager.WindowSource.Subscribe(
                    w =>
                    {
                        EventHandler<FrameEventArgs> queue = (sender, e) => w.Update(wait);
                        w.RenderFrame += queue;
                        w.Update(wait);
                        windows.Add(Disposable.Create(() => w.RenderFrame -= queue));
                    },
                    _ => { },
                    () => { }));
                return new CompositeDisposable(
                    Disposable.Create(() => Volatile.Write(ref stopped, 1)), windows, source.Subscribe(observer));
            });
        }
    }
}
