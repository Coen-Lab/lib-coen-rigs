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

namespace CoenRigs.Vision
{
    /// <summary>
    /// A small copy of what the projector's window shows, for a controller's live view; view only, never recorded.
    /// Taken at Rate, after ShaderName's draws (BonVision's gamma correction, the window's last), shrunk on the GPU
    /// to Width and read into a pixel buffer that is collected on a later frame, so the render loop never waits on it.
    /// </summary>
    [Combinator]
    [Description("A small copy of what the window shows, for a live view: at Rate copies per second, taken after ShaderName's draws (the window's last), shrunk on the GPU to Width pixels wide, its height keeping the window's shape, and read back on a later frame, so the render loop never waits. 8-bit BGR, right way up, sent off the render thread. Passes nothing when Enabled is false. A Width wider than the window is shrunk to the window's. Stops the workflow at the window's first frame on a Rate not above 0 and at most 60, or a Width not from 1 to 4096; a failure while copying is written once on stderr and ends the copies, never the display.")]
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
        [Description("The copy's width, in pixels, from 1 to 4096, shrunk to the window's if wider (never enlarged); its height keeps the window's shape.")]
        public int Width { get; set; }

        /// <summary>Gets or sets the shader whose draws come last in each frame.</summary>
        [Description("The shader whose draws come last in each frame (BonVision's Gamma, after GammaCorrection): the copy is taken after them.")]
        public string ShaderName { get; set; }

        /// <summary>Takes a copy of the window on the frames due, from each frame of the source.</summary>
        /// <param name="source">The window's frames, each after ShaderName's last draw is queued.</param>
        /// <returns>The copies, each collected on a frame after it was taken.</returns>
        public IObservable<IplImage> Process<TSource>(IObservable<TSource> source)
        {
            return DisplayCopies.Of(
                source.CombineLatest(ShaderManager.ReserveShader(ShaderName), (_, shader) => shader), () => Enabled,
                () => new DisplayCopies("CopyDisplay", "display", Rate, Width), (copies, shader) => copies.Next(shader));
        }
    }

    /// <summary>
    /// The OpenGL side of CopyDisplay and CopyScene, all on the render thread: the framebuffers of each halving down to the copy's
    /// size (a linear blit at exactly half averages each 2 by 2, so fine stripes become grey, not aliased), the pixel
    /// buffer it is read into and the fence that says when the read has landed. A failure ends the copies, never the
    /// display: it is written once on stderr and the objects are freed (Stop).
    /// </summary>
    sealed class DisplayCopies : IDisposable
    {
        public const double MaxRate = 60;
        public const int MaxWidth = 4096;
        // One clock for every copy, so the offset between two of them holds however late each is made.
        static readonly Stopwatch Clock = Stopwatch.StartNew();
        readonly string name, pictured;
        readonly TimeSpan interval, offset;
        readonly int width;
        readonly double shape;
        TimeSpan due;
        bool queued, disposed;
        Thread renderThread;
        Size[] sizes;
        int[] framebuffers, renderbuffers;
        int pixels, bytes;
        int scene, sceneWidth, sceneHeight;
        IntPtr fence;

        // name: the operator, and pictured: what it copies, as its errors say them. shape: the copy's width over its height,
        // 0 for the source's own. offset: how far into each interval the copies fall due, as a fraction of it.
        public DisplayCopies(string name, string pictured, double rate, int width, double shape = 0, double offset = 0)
        {
            if (!(rate > 0 && rate <= MaxRate))
                throw new ArgumentOutOfRangeException("rate", rate, name + "'s Rate (rig.yml's projector.liveView.rate) must be above 0 and at most 60 copies per second.");
            if (width < 1 || width > MaxWidth)
                throw new ArgumentOutOfRangeException("width", width, name + "'s Width (rig.yml's projector.liveView.width) must be from 1 to 4096 pixels.");
            this.name = name;
            this.pictured = pictured;
            interval = TimeSpan.FromSeconds(1 / rate);
            this.offset = TimeSpan.FromTicks((long)(interval.Ticks * offset));
            this.width = width;
            this.shape = shape;
            due = NextDue(Clock.Elapsed, interval, this.offset);
        }

        // The copies of each frame, off the render thread; none when not enabled.
        public static IObservable<IplImage> Of<TFrame>(IObservable<TFrame> frames, Func<bool> enabled, Func<DisplayCopies> create, Func<DisplayCopies, TFrame, IplImage> next)
        {
            return Observable.Defer(() =>
            {
                // Still subscribed when off: the frames it is fed from are the window's corrections.
                if (!enabled()) return frames.IgnoreElements().Select(_ => default(IplImage));
                // Made on the first frame, not here: rig.yml's Rate and Width are mapped in after the workflow subscribes,
                // so at subscription they are still the include's own values (4 Dec 2026: every start stopped on Rate 0).
                DisplayCopies copies = null;
                var off = false;
                return frames.Select(frame =>
                    {
                        if (copies == null && !off)
                        {
                            if (enabled()) copies = create();
                            else off = true;
                        }
                        return copies == null ? null : next(copies, frame);
                    })
                    .Where(image => image != null)
                    .Finally(() => { if (copies != null) copies.Dispose(); })
                    .ObserveOn(Scheduler.Default);
            });
        }

        public Size CopySize { get { return sizes[sizes.Length - 1]; } }

        // A frame of the window: hands on the copy that has landed, if any, and queues the next if it is due.
        public IplImage Next(Shader shader)
        {
            try
            {
                var image = Collect();
                // A window with no area (minimised) has nothing to copy, and Steps would never end on a width of 0.
                int sourceWidth = shader.Window.Width, sourceHeight = shader.Window.Height;
                if (!disposed && sourceWidth >= 1 && sourceHeight >= 1 && Due())
                    shader.Update(() => Take(0, sourceWidth, sourceHeight));
                return image;
            }
            catch (Exception error) { Stop(error); return null; }
        }

        // A frame whose scene is already drawn in the texture, the same one every frame: as above, but the copy is taken at once.
        public IplImage Next(Texture texture)
        {
            try
            {
                var image = Collect();
                if (!disposed && Due())
                {
                    if (scene == 0) Wrap(texture.Id);
                    Take(scene, sceneWidth, sceneHeight);
                }
                return image;
            }
            catch (Exception error) { Stop(error); return null; }
        }

        // Whether a copy is due: none queued or in flight, and its time in this interval come.
        internal bool Due()
        {
            var now = Clock.Elapsed;
            if (queued || fence != IntPtr.Zero || now < due) return false;
            due = NextDue(now, interval, offset);
            queued = true;
            return true;
        }

        // The first time after now that is offset into an interval. A late copy leaves those after it where they were, so
        // two copies of one interval and different offsets stay apart after a stall too.
        internal static TimeSpan NextDue(TimeSpan now, TimeSpan interval, TimeSpan offset)
        {
            var intervals = (long)Math.Floor((now - offset).Ticks / (double)interval.Ticks) + 1;
            return offset + TimeSpan.FromTicks(intervals * interval.Ticks);
        }

        // A framebuffer on the texture, for Take to read, and the texture's size; the window's bindings are put back.
        void Wrap(int texture)
        {
            renderThread = Thread.CurrentThread;
            int read = GL.GetInteger(GetPName.ReadFramebufferBinding), bound = GL.GetInteger(GetPName.TextureBinding2D);
            try
            {
                GL.BindTexture(TextureTarget.Texture2D, texture);
                GL.GetTexLevelParameter(TextureTarget.Texture2D, 0, GetTextureParameter.TextureWidth, out sceneWidth);
                GL.GetTexLevelParameter(TextureTarget.Texture2D, 0, GetTextureParameter.TextureHeight, out sceneHeight);
                scene = GL.GenFramebuffer();
                GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, scene);
                GL.FramebufferTexture2D(FramebufferTarget.ReadFramebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, texture, 0);
                var status = GL.CheckFramebufferStatus(FramebufferTarget.ReadFramebuffer);
                if (status != FramebufferErrorCode.FramebufferComplete)
                    throw new InvalidOperationException("OpenGL refused a framebuffer on the " + pictured + "'s texture: " + status + ".");
            }
            finally
            {
                GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, read);
                GL.BindTexture(TextureTarget.Texture2D, bound);
            }
        }

        // Shrinks the source framebuffer (0, the window's) to the copy and starts reading it into the pixel buffer; the
        // window's bindings and scissor are put back whether or not it fails.
        internal void Take(int source, int sourceWidth, int sourceHeight)
        {
            queued = false;
            if (disposed) return;
            int read = GL.GetInteger(GetPName.ReadFramebufferBinding), draw = GL.GetInteger(GetPName.DrawFramebufferBinding);
            var scissor = GL.IsEnabled(EnableCap.ScissorTest);
            try
            {
                if (sizes == null) Create(sourceWidth, sourceHeight);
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
                fence = GL.FenceSync(SyncCondition.SyncGpuCommandsComplete, WaitSyncFlags.None);
            }
            catch (Exception error) { Stop(error); }
            finally
            {
                GL.BindBuffer(BufferTarget.PixelPackBuffer, 0);
                GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, read);
                GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, draw);
                if (scissor) GL.Enable(EnableCap.ScissorTest);
            }
        }

        // The copy, right way up, once its read has landed; null before, and after a failure (Stop).
        internal IplImage Collect()
        {
            if (fence == IntPtr.Zero) return null;
            try
            {
                var state = GL.ClientWaitSync(fence, ClientWaitSyncFlags.None, 0);
                if (state == WaitSyncStatus.TimeoutExpired) return null;
                if (state == WaitSyncStatus.WaitFailed) throw new InvalidOperationException("OpenGL could not say whether the copy had been read.");
                GL.DeleteSync(fence);
                fence = IntPtr.Zero;
                GL.BindBuffer(BufferTarget.PixelPackBuffer, pixels);
                try
                {
                    var data = GL.MapBufferRange(BufferTarget.PixelPackBuffer, IntPtr.Zero, bytes, BufferAccessMask.MapReadBit);
                    if (data == IntPtr.Zero) throw new InvalidOperationException("OpenGL could not map the copy's pixel buffer.");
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
            catch (Exception error) { Stop(error); return null; }
        }

        // A failure while copying, on the render thread: said once on stderr, the objects freed and no more copies this
        // run. The display goes on; only a bad Rate or Width (the constructor's, at the window's first frame) stops the workflow.
        void Stop(Exception error)
        {
            if (disposed) return;
            Console.Error.WriteLine(name + ": the live view's copy of the " + pictured + " failed and is off for the rest of the run; the display goes on: " + error.Message);
            Dispose();
        }

        // Each side halved while it stays at least the copy's, then the copy's own size if the last is not it (or there was
        // none). shape: the copy's width over its height, 0 for the source's. A side longer than the source's is the source's:
        // never enlarged.
        internal static Size[] Steps(int sourceWidth, int sourceHeight, int width, double shape = 0)
        {
            if (sourceWidth < 1 || sourceHeight < 1)  // the halving below never ends on a width of 0
                throw new ArgumentOutOfRangeException("sourceWidth", sourceWidth + " x " + sourceHeight, "The live view cannot copy a picture with no area.");
            width = Math.Min(width, sourceWidth);
            var height = (int)Math.Round(shape > 0 ? width / shape : (double)width * sourceHeight / sourceWidth);
            var target = new Size(width, Math.Min(Math.Max(1, height), sourceHeight));
            var steps = new List<Size>();
            var size = new Size(sourceWidth, sourceHeight);
            while (size.Width / 2 >= target.Width || size.Height / 2 >= target.Height)
            {
                size = new Size(size.Width / 2 >= target.Width ? size.Width / 2 : size.Width, size.Height / 2 >= target.Height ? size.Height / 2 : size.Height);
                steps.Add(size);
            }
            if (steps.Count == 0 || !size.Equals(target)) steps.Add(target);
            return steps.ToArray();
        }

        void Create(int sourceWidth, int sourceHeight)
        {
            renderThread = Thread.CurrentThread;
            sizes = Steps(sourceWidth, sourceHeight, width, shape);
            framebuffers = new int[sizes.Length];
            renderbuffers = new int[sizes.Length];
            GL.GenFramebuffers(sizes.Length, framebuffers);
            GL.GenRenderbuffers(sizes.Length, renderbuffers);
            for (var i = 0; i < sizes.Length; i++)
            {
                GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, renderbuffers[i]);
                GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer, RenderbufferStorage.Rgba8, sizes[i].Width, sizes[i].Height);
                GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, framebuffers[i]);
                GL.FramebufferRenderbuffer(FramebufferTarget.DrawFramebuffer, FramebufferAttachment.ColorAttachment0, RenderbufferTarget.Renderbuffer, renderbuffers[i]);
                var status = GL.CheckFramebufferStatus(FramebufferTarget.DrawFramebuffer);
                if (status != FramebufferErrorCode.FramebufferComplete)
                    throw new InvalidOperationException("OpenGL refused the copy's framebuffer " + sizes[i].Width + " x " + sizes[i].Height + ": " + status + ".");
            }
            GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, 0);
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
            renderThread = null;
            if (fence != IntPtr.Zero) GL.DeleteSync(fence);
            fence = IntPtr.Zero;
            if (framebuffers != null) GL.DeleteFramebuffers(framebuffers.Length, framebuffers);
            if (renderbuffers != null) GL.DeleteRenderbuffers(renderbuffers.Length, renderbuffers);
            if (pixels != 0) GL.DeleteBuffer(pixels);
            if (scene != 0) GL.DeleteFramebuffer(scene);
        }
    }
}
