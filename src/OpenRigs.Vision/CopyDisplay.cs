using Bonsai;
using Bonsai.Shaders;
using OpenCV.Net;
using OpenTK.Graphics.OpenGL4;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Reactive.Concurrency;
using System.Reactive.Linq;
using System.Threading;

namespace OpenRigs.Vision
{
    /// <summary>
    /// A small copy of what the projector's window shows, for a controller's live view; view only, never recorded.
    /// Taken at Rate, after ShaderName's draws (BonVision's gamma correction, the window's last), shrunk on the GPU
    /// to Width and read into a pixel buffer that is collected on a later frame, so the render loop never waits on it.
    /// </summary>
    [Combinator]
    [Description("A small copy of what the window shows, for a live view: at Rate copies per second, taken after ShaderName's draws (the window's last), shrunk on the GPU to Width pixels wide, its height keeping the window's shape, and read back on a later frame, so the render loop never waits. 8-bit BGR, right way up, sent off the render thread. Passes nothing when Enabled is false. Stops the workflow on a Rate not above 0 and at most 60, or a Width not from 1 to the window's.")]
    [WorkflowElementCategory(ElementCategory.Transform)]
    public class CopyDisplay
    {
        /// <summary>Gets or sets whether copies are taken.</summary>
        [Description("Whether copies are taken; false passes nothing and touches no OpenGL.")]
        public bool Enabled { get; set; } = true;

        /// <summary>Gets or sets how many copies are taken a second.</summary>
        [Description("Copies per second, above 0 and at most 60 (one a frame at most).")]
        public double Rate { get; set; }

        /// <summary>Gets or sets the copy's width, in pixels.</summary>
        [Description("The copy's width, in pixels, from 1 to the window's; its height keeps the window's shape.")]
        public int Width { get; set; }

        /// <summary>Gets or sets the shader whose draws come last in each frame.</summary>
        [Description("The shader whose draws come last in each frame (BonVision's Gamma, after GammaCorrection): the copy is taken after them.")]
        public string ShaderName { get; set; }

        /// <summary>Takes a copy of the window on the frames due, from each frame of the source.</summary>
        /// <param name="source">The window's frames, each after ShaderName's last draw is queued.</param>
        /// <returns>The copies, each collected on a frame after it was taken.</returns>
        public IObservable<IplImage> Process<TSource>(IObservable<TSource> source)
        {
            return Observable.Defer(() =>
            {
                // Still subscribed when off: the frames it is fed from are the window's corrections.
                if (!Enabled) return source.IgnoreElements().Select(_ => default(IplImage));
                var copies = new DisplayCopies(Rate, Width);
                return source.CombineLatest(ShaderManager.ReserveShader(ShaderName), (_, shader) => copies.Next(shader))
                    .Where(image => image != null)
                    .Finally(copies.Dispose)
                    .ObserveOn(Scheduler.Default);
            });
        }
    }

    /// <summary>
    /// The OpenGL side of CopyDisplay, all on the render thread: the framebuffers of each halving down to the copy's
    /// size (a linear blit at exactly half averages each 2 by 2, so fine stripes become grey, not aliased), the pixel
    /// buffer it is read into and the fence that says when the read has landed.
    /// </summary>
    sealed class DisplayCopies : IDisposable
    {
        public const double MaxRate = 60;
        readonly TimeSpan interval;
        readonly int width;
        readonly Stopwatch clock = Stopwatch.StartNew();
        TimeSpan due;
        bool queued, disposed;
        Exception error;
        Thread renderThread;
        Size[] sizes;
        int[] framebuffers, renderbuffers;
        int pixels, bytes;
        IntPtr fence;

        public DisplayCopies(double rate, int width)
        {
            if (!(rate > 0 && rate <= MaxRate))
                throw new ArgumentOutOfRangeException("rate", rate, "CopyDisplay's Rate (rig.yml's projector.liveView.rate) must be above 0 and at most 60 copies per second.");
            if (width < 1)
                throw new ArgumentOutOfRangeException("width", width, "CopyDisplay's Width (rig.yml's projector.liveView.width) must be at least 1 pixel.");
            interval = TimeSpan.FromSeconds(1 / rate);
            this.width = width;
        }

        public Size CopySize { get { return sizes[sizes.Length - 1]; } }

        // A frame of the window: hands on the copy that has landed, if any, and queues the next if it is due.
        public IplImage Next(Shader shader)
        {
            if (error != null) throw error;
            var image = Collect();
            var window = shader.Window;
            if (Due())
            {
                if (width > window.Width)
                    throw new InvalidOperationException(string.Format("CopyDisplay's Width {0} (rig.yml's projector.liveView.width) is wider than the window's {1} pixels.", width, window.Width));
                int sourceWidth = window.Width, sourceHeight = window.Height;
                shader.Update(() => Take(0, sourceWidth, sourceHeight));
            }
            return image;
        }

        // Whether a copy is due: none queued or in flight, and Rate's interval since the last.
        internal bool Due()
        {
            var now = clock.Elapsed;
            if (queued || fence != IntPtr.Zero || now < due) return false;
            due = due + interval > now ? due + interval : now;
            queued = true;
            return true;
        }

        // Shrinks the source framebuffer (0, the window's) to the copy and starts reading it into the pixel buffer.
        internal void Take(int source, int sourceWidth, int sourceHeight)
        {
            if (disposed) return;
            try
            {
                if (sizes == null) Create(sourceWidth, sourceHeight);
                int read = GL.GetInteger(GetPName.ReadFramebufferBinding), draw = GL.GetInteger(GetPName.DrawFramebufferBinding);
                var scissor = GL.IsEnabled(EnableCap.ScissorTest);
                if (scissor) GL.Disable(EnableCap.ScissorTest);
                int from = source, fromWidth = sourceWidth, fromHeight = sourceHeight;
                for (var i = 0; i < framebuffers.Length; i++)
                {
                    GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, from);
                    GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, framebuffers[i]);
                    GL.BlitFramebuffer(0, 0, fromWidth, fromHeight, 0, 0, sizes[i].Width, sizes[i].Height, ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Linear);
                    from = framebuffers[i]; fromWidth = sizes[i].Width; fromHeight = sizes[i].Height;
                }
                GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, from);
                GL.BindBuffer(BufferTarget.PixelPackBuffer, pixels);
                GL.PixelStore(PixelStoreParameter.PackAlignment, 4);  // rows padded to 4 bytes, as an IplImage's are
                GL.PixelStore(PixelStoreParameter.PackRowLength, 0);
                GL.ReadPixels(0, 0, CopySize.Width, CopySize.Height, PixelFormat.Bgr, PixelType.UnsignedByte, IntPtr.Zero);
                GL.BindBuffer(BufferTarget.PixelPackBuffer, 0);
                GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, read);
                GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, draw);
                if (scissor) GL.Enable(EnableCap.ScissorTest);
                fence = GL.FenceSync(SyncCondition.SyncGpuCommandsComplete, WaitSyncFlags.None);
            }
            catch (Exception ex) { error = ex; }  // thrown on the next frame, into the workflow, not out of the render loop
            finally { queued = false; }
        }

        // The copy, right way up, once its read has landed; null before.
        internal IplImage Collect()
        {
            if (fence == IntPtr.Zero) return null;
            var state = GL.ClientWaitSync(fence, ClientWaitSyncFlags.None, 0);
            if (state == WaitSyncStatus.TimeoutExpired) return null;
            if (state == WaitSyncStatus.WaitFailed) throw new InvalidOperationException("CopyDisplay: OpenGL could not say whether the copy had been read.");
            GL.DeleteSync(fence);
            fence = IntPtr.Zero;
            GL.BindBuffer(BufferTarget.PixelPackBuffer, pixels);
            try
            {
                var data = GL.MapBufferRange(BufferTarget.PixelPackBuffer, IntPtr.Zero, bytes, BufferAccessMask.MapReadBit);
                if (data == IntPtr.Zero) throw new InvalidOperationException("CopyDisplay: OpenGL could not map the copy's pixel buffer.");
                var image = new IplImage(CopySize, IplDepth.U8, 3);
                using (var read = new IplImage(CopySize, IplDepth.U8, 3, data))
                {
                    CV.Flip(read, image, FlipMode.Vertical);  // OpenGL's rows run bottom up
                }
                return image;
            }
            finally
            {
                GL.UnmapBuffer(BufferTarget.PixelPackBuffer);
                GL.BindBuffer(BufferTarget.PixelPackBuffer, 0);
            }
        }

        // Each halving of the source while it stays at least the copy's width, then the copy's own size if the last is not it (or there was none).
        internal static Size[] Steps(int sourceWidth, int sourceHeight, int width)
        {
            var target = new Size(width, Math.Max(1, (int)Math.Round((double)width * sourceHeight / sourceWidth)));
            var steps = new List<Size>();
            var size = new Size(sourceWidth, sourceHeight);
            while (size.Width / 2 >= target.Width)
            {
                size = new Size(size.Width / 2, Math.Max(1, size.Height / 2));
                steps.Add(size);
            }
            if (steps.Count == 0 || !size.Equals(target)) steps.Add(target);
            return steps.ToArray();
        }

        void Create(int sourceWidth, int sourceHeight)
        {
            renderThread = Thread.CurrentThread;
            sizes = Steps(sourceWidth, sourceHeight, width);
            framebuffers = new int[sizes.Length];
            renderbuffers = new int[sizes.Length];
            GL.GenFramebuffers(sizes.Length, framebuffers);
            GL.GenRenderbuffers(sizes.Length, renderbuffers);
            var draw = GL.GetInteger(GetPName.DrawFramebufferBinding);
            for (var i = 0; i < sizes.Length; i++)
            {
                GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, renderbuffers[i]);
                GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer, RenderbufferStorage.Rgba8, sizes[i].Width, sizes[i].Height);
                GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, framebuffers[i]);
                GL.FramebufferRenderbuffer(FramebufferTarget.DrawFramebuffer, FramebufferAttachment.ColorAttachment0, RenderbufferTarget.Renderbuffer, renderbuffers[i]);
                var status = GL.CheckFramebufferStatus(FramebufferTarget.DrawFramebuffer);
                if (status != FramebufferErrorCode.FramebufferComplete)
                    throw new InvalidOperationException("CopyDisplay: OpenGL refused the copy's framebuffer " + sizes[i].Width + " x " + sizes[i].Height + ": " + status + ".");
            }
            GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, 0);
            GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, draw);
            bytes = ((CopySize.Width * 3 + 3) & ~3) * CopySize.Height;  // an IplImage's rows, padded to 4 bytes
            pixels = GL.GenBuffer();
            GL.BindBuffer(BufferTarget.PixelPackBuffer, pixels);
            GL.BufferData(BufferTarget.PixelPackBuffer, bytes, IntPtr.Zero, BufferUsageHint.StreamRead);
            GL.BindBuffer(BufferTarget.PixelPackBuffer, 0);
        }

        // On the render thread, where the context is current (ProjectorDisplay disposes there); elsewhere the
        // objects go with the window's context, and an OpenGL call with none would kill Bonsai.
        public void Dispose()
        {
            disposed = true;
            if (renderThread != Thread.CurrentThread) return;
            if (fence != IntPtr.Zero) GL.DeleteSync(fence);
            fence = IntPtr.Zero;
            GL.DeleteFramebuffers(framebuffers.Length, framebuffers);
            GL.DeleteRenderbuffers(renderbuffers.Length, renderbuffers);
            GL.DeleteBuffer(pixels);
            renderThread = null;
        }
    }
}
