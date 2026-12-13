using Bonsai;
using Bonsai.Shaders;
using System;
using System.ComponentModel;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Runtime.InteropServices;

namespace CoenRigs.Vision
{
    /// <summary>
    /// Keeps the shader window in front of every other window, so none can cover it. Windows slows a covered window's
    /// frames (13 Dec 2026: a code editor in front of a rig's projector window held it at 60 frames a second).
    /// </summary>
    [Combinator]
    [Description("Passes the sequence it is given (the projector's window) through and, on the window's first frame, puts the shader window above every window that is not itself always on top, where it stays while it is open: Windows slows the frames of a window another covers. It never takes the keyboard from another window. Stops the workflow, saying so, if Windows refuses.")]
    [WorkflowElementCategory(ElementCategory.Combinator)]
    public class KeepWindowOnTop
    {
        static readonly IntPtr Topmost = new IntPtr(-1);
        const uint NoSize = 0x1, NoMove = 0x2, NoActivate = 0x10;

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

        /// <summary>Subscribes the sequence and puts the shader window on top once it runs.</summary>
        public IObservable<TSource> Process<TSource>(IObservable<TSource> source)
        {
            return Observable.Create<TSource>(observer =>
            {
                // Not activated: the rig's own screen keeps the keyboard; nobody types into the projector.
                var window = ShaderManager.WindowSource.Subscribe(
                    w => w.Update(() =>
                    {
                        if (!SetWindowPos(w.WindowInfo.Handle, Topmost, 0, 0, 0, 0, NoSize | NoMove | NoActivate))
                            observer.OnError(new InvalidOperationException(
                                "KeepWindowOnTop: Windows would not put the projector's window on top (error " + Marshal.GetLastWin32Error() + ")."));
                    }),
                    _ => { },
                    () => { });
                return new CompositeDisposable(window, source.Subscribe(observer));
            });
        }
    }
}
