using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Reactive;
using System.Reactive.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Bonsai;
using OpenCV.Net;
using PortAudioNet;
using PortAudioNet.Wasapi;

namespace CoenRigs.Devices
{
    /// <summary>
    /// A microphone buffer: 1 row of 16-bit samples, a column a sample (so LogAudio writes it as any Mat), with its sample
    /// rate and the microphone's losses since Start before its first sample.
    /// </summary>
    public class MicrophoneBuffer : Mat
    {
        /// <summary>Makes an empty buffer of <paramref name="frames"/> samples.</summary>
        public MicrophoneBuffer(int frames, int sampleRate, long droppedSamples, long overflowEvents) : base(1, frames, Depth.S16, 1)
        {
            SampleRate = sampleRate;
            DroppedSamples = droppedSamples;
            OverflowEvents = overflowEvents;
        }

        /// <summary>The samples a second, in Hz, the device was opened at.</summary>
        public int SampleRate { get; }

        /// <summary>
        /// Samples MicrophoneCapture dropped since Start, before this buffer's first sample, because the workflow fell
        /// 30 s behind: an exact count, so the first sample's position in what the device recorded is its index in the
        /// WAV plus this.
        /// </summary>
        public long DroppedSamples { get; }

        /// <summary>
        /// The device's overflows since Start, before this buffer's first sample: PortAudio's InputOverflow flags, each
        /// an unknown number of samples lost before they reached MicrophoneCapture. Not a sample count: after a rise,
        /// this and every later buffer's position may be off by an unknown amount.
        /// </summary>
        public long OverflowEvents { get; }
    }

    /// <summary>Fills buffers of a fixed length from blocks of samples as they come, each with its block's losses.</summary>
    public class MicrophoneBuffers
    {
        readonly int frames;
        readonly int sampleRate;
        MicrophoneBuffer? buffer;
        int filled;

        /// <summary>Buffers of <paramref name="frames"/> samples at <paramref name="sampleRate"/> Hz.</summary>
        public MicrophoneBuffers(int frames, int sampleRate)
        {
            this.frames = frames;
            this.sampleRate = sampleRate;
        }

        /// <summary>
        /// Adds a block of samples, with the losses before its first sample, and returns each buffer it fills. A buffer
        /// takes the losses of the block its first sample came from.
        /// </summary>
        public IEnumerable<MicrophoneBuffer> Add(short[] samples, long droppedBefore, long overflowsBefore)
        {
            var full = new List<MicrophoneBuffer>();
            var offset = 0;
            while (offset < samples.Length)
            {
                buffer ??= new MicrophoneBuffer(frames, sampleRate, droppedBefore, overflowsBefore);
                var count = Math.Min(samples.Length - offset, frames - filled);
                Marshal.Copy(samples, offset, buffer.Data + filled * sizeof(short), count);
                offset += count;
                filled += count;
                if (filled == frames)
                {
                    full.Add(buffer);
                    buffer = null;
                    filled = 0;
                }
            }
            return full;
        }

        /// <summary>
        /// Returns the buffer being filled, cut to the samples it holds, with its first block's losses, or null when none
        /// is part-filled. The next sample added starts a new buffer.
        /// </summary>
        public MicrophoneBuffer? Flush()
        {
            if (buffer == null) return null;
            var last = new MicrophoneBuffer(filled, sampleRate, buffer.DroppedSamples, buffer.OverflowEvents);
            var samples = new short[filled];
            Marshal.Copy(buffer.Data, samples, 0, filled);
            Marshal.Copy(samples, 0, last.Data, filled);
            buffer.Dispose();
            buffer = null;
            filled = 0;
            return last;
        }
    }

    // The capture's own thread: fills the buffers from the device's blocks and sends them, so what the workflow does with
    // a buffer never holds up the device. At Finish (the controller's stop) it stops the device, then sends every block
    // the device captured and the last buffer, shorter, before the workflow ends; then it sends nothing more. At Cancel
    // (the workflow ending) it sends nothing more: Rx has already let go of the buffers' subscribers by then.
    sealed class MicrophoneSender
    {
        internal double SilentWarningSeconds = 2;
        readonly BlockingCollection<Block> blocks = new BlockingCollection<Block>();
        readonly CancellationTokenSource cancel = new CancellationTokenSource();
        readonly CancellationTokenSource finish = new CancellationTokenSource();
        readonly IObserver<MicrophoneBuffer> observer;
        readonly MicrophoneBuffers buffers;
        readonly string deviceName;
        readonly long maxQueuedSamples;
        readonly Action stopDevice;
        readonly Thread thread;
        long queuedSamples;
        long overflows;
        long droppedSamples;
        long reportedOverflows;
        long reportedDropped;

        internal MicrophoneSender(string deviceName, int sampleRate, int frames, IObserver<MicrophoneBuffer> observer, Action stopDevice)
        {
            this.deviceName = deviceName;
            this.observer = observer;
            this.stopDevice = stopDevice;
            buffers = new MicrophoneBuffers(frames, sampleRate);
            maxQueuedSamples = 30L * sampleRate;
            thread = new Thread(Run) { IsBackground = true, Name = "MicrophoneCapture " + deviceName };
        }

        internal void Start() { thread.Start(); }

        /// <summary>A block from the device, on its thread: queued, or dropped and counted while 30 s of samples wait.</summary>
        internal void Add(short[] samples, bool overflow)
        {
            if (overflow) Interlocked.Increment(ref overflows);
            if (samples.Length == 0) return;
            if (Interlocked.Read(ref queuedSamples) + samples.Length > maxQueuedSamples)
            {
                Interlocked.Add(ref droppedSamples, samples.Length);
                return;
            }
            Interlocked.Add(ref queuedSamples, samples.Length);
            blocks.Add(new Block(samples, Interlocked.Read(ref droppedSamples), Interlocked.Read(ref overflows)));
        }

        /// <summary>The controller's stop: the device stops and every sample it captured is sent.</summary>
        internal void Finish() { finish.Cancel(); }

        /// <summary>The workflow ends: nothing more is sent. Waits for the thread unless called from it.</summary>
        internal void Cancel()
        {
            cancel.Cancel();
            if (thread.IsAlive && thread != Thread.CurrentThread) thread.Join();
        }

        void Run()
        {
            var silentSince = DateTime.UtcNow;
            var warnedSilent = false;
            try
            {
                using (var either = CancellationTokenSource.CreateLinkedTokenSource(cancel.Token, finish.Token))
                {
                    while (true)
                    {
                        Block block;
                        try
                        {
                            if (!blocks.TryTake(out block, 500, either.Token))
                            {
                                if (!warnedSilent && (DateTime.UtcNow - silentSince).TotalSeconds >= SilentWarningSeconds)
                                {
                                    Console.Error.WriteLine(string.Format(CultureInfo.InvariantCulture,
                                        "MicrophoneCapture: '{0}' has sent nothing for {1} s (unplugged?). The run goes on without it.", deviceName, SilentWarningSeconds));
                                    warnedSilent = true;
                                }
                                continue;
                            }
                        }
                        catch (OperationCanceledException) { break; }
                        silentSince = DateTime.UtcNow;
                        warnedSilent = false;
                        Send(block);
                    }
                }
                if (cancel.IsCancellationRequested) return;
                // The device first, so no block comes after the last one taken here.
                stopDevice();
                while (!cancel.IsCancellationRequested && blocks.TryTake(out var rest)) Send(rest);
                var last = buffers.Flush();
                if (last != null && !cancel.IsCancellationRequested) observer.OnNext(last);
            }
            catch (Exception error) { observer.OnError(error); }
        }

        void Send(Block block)
        {
            Interlocked.Add(ref queuedSamples, -block.Samples.Length);
            foreach (var buffer in buffers.Add(block.Samples, block.DroppedBefore, block.OverflowsBefore)) observer.OnNext(buffer);
            var o = Interlocked.Read(ref overflows);
            var d = Interlocked.Read(ref droppedSamples);
            if (o != reportedOverflows || d != reportedDropped)
            {
                Console.Error.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "MicrophoneCapture: '{0}' lost samples: {1} device overflows and {2} samples dropped behind a slow workflow, so far.", deviceName, o, d));
                reportedOverflows = o;
                reportedDropped = d;
            }
        }

        readonly struct Block
        {
            public Block(short[] samples, long droppedBefore, long overflowsBefore)
            {
                Samples = samples;
                DroppedBefore = droppedBefore;
                OverflowsBefore = overflowsBefore;
            }

            public short[] Samples { get; }
            public long DroppedBefore { get; }
            public long OverflowsBefore { get; }
        }
    }

    /// <summary>
    /// Records a microphone through WASAPI in exclusive mode (PortAudio), as 16-bit mono buffers of BufferLength ms, the
    /// same Mat (1 row, a column a sample) Bonsai.Audio's AudioCapture gives. Exclusive mode takes the device's own samples
    /// at SampleRate: Windows' shared capture path, which AudioCapture's OpenAL uses, can hand programs 48 kHz whatever the
    /// device's Default Format, so an ultrasonic microphone recorded through it has nothing above 24 kHz (a lab rig,
    /// 2 Dec 2026). The device must open at SampleRate, or the workflow stops at Start saying why, as it does when another
    /// program has the microphone; the stream is asked for 1 channel, and the device's own channel count is reported on
    /// stderr, not checked. A microphone that stops sending mid-run is reported on stderr and the run
    /// goes on. Each buffer carries the losses since Start (MicrophoneBuffer: DroppedSamples, OverflowEvents). Given an
    /// input (the controller's stop, OnStopping), it stops the device at the input's first value and sends every sample
    /// captured to then, the last buffer shorter, while the workflow still runs; samples still in hand when the workflow
    /// ends some other way (an error) are lost, as nothing downstream takes a buffer by then.
    /// </summary>
    [Description("Records a microphone through WASAPI exclusive mode as 16-bit mono buffers, as AudioCapture's, at the device's own SampleRate. Stops the workflow at Start, saying why, if the device cannot be opened at SampleRate. Given an input (the controller's stop), stops the device at its first value and sends every sample captured to then, the last buffer shorter.")]
    [WorkflowElementCategory(ElementCategory.Source)]
    public class MicrophoneCapture : Source<MicrophoneBuffer>
    {
        /// <summary>Gets or sets the device's name as WASAPI lists it, or that name cut to its first 31 characters, as OpenAL lists it.</summary>
        [Description("The device's name as Windows lists it, such as Microphone (UltraMic 192K 16 bit r4), or its first 31 characters, as OpenAL lists it.")]
        public string DeviceName { get; set; } = string.Empty;

        /// <summary>Gets or sets the sample rate, in Hz, the device must open at.</summary>
        [Description("Samples a second, in Hz: the device must open at this rate, or the workflow stops at Start.")]
        public int SampleRate { get; set; } = 192000;

        /// <summary>Gets or sets each buffer's length, in milliseconds.</summary>
        [Description("Each buffer's length, in milliseconds.")]
        public double BufferLength { get; set; } = 100;

        /// <summary>
        /// Gets or sets whether the device is opened in exclusive mode (the default). False opens it shared, in raw mode
        /// (no Windows effects), which works only while Windows' Default Format for it is SampleRate.
        /// </summary>
        [Description("True (the default): exclusive mode, the device's own samples. False: shared raw mode, which needs Windows' Default Format for the device at SampleRate.")]
        public bool Exclusive { get; set; } = true;

        /// <summary>Opens the device at subscription and sends a buffer each BufferLength ms until unsubscribed.</summary>
        public override IObservable<MicrophoneBuffer> Generate()
        {
            return Capture(null);
        }

        /// <summary>
        /// Opens the device at subscription and sends a buffer each BufferLength ms until <paramref name="stop"/>'s first
        /// value: then stops the device and sends every sample captured, the last buffer shorter, and nothing more.
        /// </summary>
        public IObservable<MicrophoneBuffer> Generate<TStop>(IObservable<TStop> stop)
        {
            return Capture(stop.Select(_ => Unit.Default));
        }

        IObservable<MicrophoneBuffer> Capture(IObservable<Unit>? stop)
        {
            return Observable.Create<MicrophoneBuffer>(observer =>
            {
                var frames = (int)Math.Round(SampleRate * BufferLength / 1000.0);
                if (frames < 1) throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, "MicrophoneCapture's BufferLength {0} ms is less than one sample at {1} Hz.", BufferLength, SampleRate));
                return new CaptureStream(DeviceName, SampleRate, frames, Exclusive, observer, stop);
            });
        }

        /// <summary>
        /// The index in <paramref name="names"/> of the device named <paramref name="deviceName"/>: the name itself, or
        /// failing that the one name whose first 31 characters it is. Throws, listing the names, for none or several.
        /// </summary>
        public static int FindDevice(IList<string> names, string deviceName)
        {
            var exact = Enumerable.Range(0, names.Count).Where(i => names[i] == deviceName).ToList();
            if (exact.Count == 1) return exact[0];
            var cut = Enumerable.Range(0, names.Count).Where(i => RequireMicrophone.OpenALName(names[i]) == deviceName).ToList();
            if (exact.Count == 0 && cut.Count == 1) return cut[0];
            var listed = names.Count == 0 ? "WASAPI lists no capture device." : "WASAPI lists: " + string.Join(", ", names.Select(n => "'" + n + "'")) + ".";
            if (exact.Count + cut.Count == 0)
                throw new InvalidOperationException(string.Format("No capture device on this PC has the name '{0}'. {1} Plug the microphone in, or set deviceName to its name as listed here.", deviceName, listed));
            throw new InvalidOperationException(string.Format("More than one capture device on this PC has the name '{0}'. {1} Set deviceName to one of them in full.", deviceName, listed));
        }

        /// <summary>The names of this PC's WASAPI capture devices, loopbacks left out, with their PortAudio device indices.</summary>
        public static unsafe List<KeyValuePair<int, string>> WasapiCaptureDevices()
        {
            Check(PortAudio.Initialize(), "PortAudio would not start");
            try { return ListWasapiCaptureDevices(); }
            finally { PortAudio.Terminate(); }
        }

        // Needs PortAudio initialized.
        static unsafe List<KeyValuePair<int, string>> ListWasapiCaptureDevices()
        {
            var devices = new List<KeyValuePair<int, string>>();
            var hostApi = PortAudio.HostApiTypeIdToHostApiIndex(PaHostApiTypeId.WASAPI);
            if (hostApi < 0) return devices;
            var count = PortAudio.GetDeviceCount();
            for (int i = 0; i < count; i++)
            {
                var info = PortAudio.GetDeviceInfo(i);
                if (info == null || info->hostApi != hostApi || info->maxInputChannels < 1 || PortAudioWasapi.IsLoopback(i) == 1) continue;
                devices.Add(new KeyValuePair<int, string>(i, PortAudio.PtrToString(info->name)));
            }
            return devices;
        }

        static unsafe void Check(PaError error, string what)
        {
            if (error >= PaError.NoError) return;
            throw new InvalidOperationException(what + ": " + Describe(error));
        }

        static unsafe string Describe(PaError error)
        {
            var text = PortAudio.PtrToString(PortAudio.GetErrorText(error));
            if (error == PaError.UnanticipatedHostError)
            {
                var host = PortAudio.GetLastHostErrorInfo();
                if (host != null) text += string.Format(CultureInfo.InvariantCulture, " (WASAPI 0x{0:X8}: {1})", host->errorCode, PortAudio.PtrToString(host->errorText));
            }
            return text;
        }

        const uint DeviceInUse = 0x8889000A;  // AUDCLNT_E_DEVICE_IN_USE: another program has the device in exclusive mode

        static string ModeName(bool exclusive) => exclusive ? "WASAPI exclusive mode" : "WASAPI shared raw mode";

        // Why the device would not open, from WASAPI's own error code (0 for none) and PortAudio's words.
        internal static InvalidOperationException OpenRefusal(string device, bool exclusive, int sampleRate, uint wasapiCode, string said)
        {
            if (exclusive && wasapiCode == DeviceInUse)
            {
                return new InvalidOperationException(string.Format(CultureInfo.InvariantCulture,
                    "The microphone '{0}' is in use: another program has it open (a recorder, a call, another Bonsai, a preflight), and in WASAPI exclusive mode only one program can. Close it and Start again.",
                    device));
            }
            return new InvalidOperationException(string.Format(CultureInfo.InvariantCulture,
                "The microphone '{0}' would not open in {1} at {2} Hz, 1 channel, 16 bit: {3}. {4}",
                device, ModeName(exclusive), sampleRate, said,
                exclusive ? "Another program may have it open (a recorder, a call, another Bonsai): close it and Start again."
                          : "Windows' Default Format for it must be " + sampleRate + " Hz."));
        }

        // One open stream: PortAudio's callback copies each block of samples into the sender's queue (MicrophoneSender).
        sealed unsafe class CaptureStream : IDisposable
        {
            readonly string deviceName;
            readonly int sampleRate;
            readonly int frames;
            readonly PortAudio.PaStreamCallback callback;
            readonly MicrophoneSender sender;
            readonly IDisposable? stopping;
            readonly object streamGate = new object();
            PaStream* stream;
            bool initialized;
            bool stopped;

            public CaptureStream(string deviceName, int sampleRate, int frames, bool exclusive, IObserver<MicrophoneBuffer> observer, IObservable<Unit>? stop)
            {
                this.deviceName = deviceName;
                this.sampleRate = sampleRate;
                this.frames = frames;
                callback = OnBlock;
                sender = new MicrophoneSender(deviceName, sampleRate, frames, observer, StopDevice);
                try
                {
                    Check(PortAudio.Initialize(), "PortAudio would not start");
                    initialized = true;
                    Open(exclusive);
                }
                catch
                {
                    Close();
                    throw;
                }
                sender.Start();
                // Its errors and end are the workflow's own end, which reaches this piece as its disposal.
                stopping = stop?.Take(1).Subscribe(_ => sender.Finish(), _ => { }, () => { });
            }

            void Open(bool exclusive)
            {
                var devices = ListWasapiCaptureDevices();
                var device = devices[FindDevice(devices.Select(d => d.Value).ToList(), deviceName)];
                var mode = ModeName(exclusive);
                var wasapi = new PaWasapiStreamInfo
                {
                    size = (uint)sizeof(PaWasapiStreamInfo),
                    hostApiType = PaHostApiTypeId.WASAPI,
                    version = 1,
                    flags = exclusive ? (uint)PaWasapiFlags.WinWasapiExclusive : 0,
                    streamOption = exclusive ? PaWasapiStreamOption.eStreamOptionNone : PaWasapiStreamOption.eStreamOptionRaw,
                };
                var input = new PaStreamParameters
                {
                    device = device.Key,
                    channelCount = 1,
                    sampleFormat = PaSampleFormat.Int16,
                    suggestedLatency = PortAudio.GetDeviceInfo(device.Key)->defaultHighInputLatency,
                    hostApiSpecificStreamInfo = &wasapi,
                };
                PaStream* opened;
                var error = PortAudio.OpenStream(&opened, &input, null, sampleRate, PortAudio.FramesPerBufferUnspecified, PaStreamFlags.NoFlag,
                    (delegate* unmanaged[Cdecl]<void*, void*, uint, PaStreamCallbackTimeInfo*, PaStreamCallbackFlags, void*, PaStreamCallbackResult>)
                        Marshal.GetFunctionPointerForDelegate(callback), null);
                if (error < PaError.NoError)
                {
                    var host = error == PaError.UnanticipatedHostError ? PortAudio.GetLastHostErrorInfo() : null;
                    throw OpenRefusal(device.Value, exclusive, sampleRate, host == null ? 0 : (uint)host->errorCode, Describe(error));
                }
                stream = opened;

                // What the device opened at, not what was asked: Windows must not have converted it.
                var info = PortAudio.GetStreamInfo(stream);
                var format = stackalloc byte[64];
                var size = PortAudioWasapi.GetDeviceCurrentFormat(stream, format, 64, 0);
                var deviceRate = size >= 16 ? *(int*)(format + 4) : 0;
                var deviceChannels = size >= 16 ? *(short*)(format + 2) : 0;
                if (info == null || Math.Abs(info->sampleRate - sampleRate) > 0.5 || deviceRate != sampleRate)
                {
                    throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture,
                        "The microphone '{0}' opened in {1} at {2} Hz ({3} channel at the device), not the {4} Hz asked for.",
                        device.Value, mode, deviceRate, deviceChannels, sampleRate));
                }
                Check(PortAudio.StartStream(stream), "The microphone '" + device.Value + "' would not start");
                Console.Error.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "MicrophoneCapture: '{0}' open in {1} at {2} Hz, {3} channel at the device, {4} samples a buffer.",
                    device.Value, mode, deviceRate, deviceChannels, frames));
            }

            // PortAudio's thread: copy and go.
            PaStreamCallbackResult OnBlock(void* input, void* output, uint frameCount, PaStreamCallbackTimeInfo* timeInfo, PaStreamCallbackFlags statusFlags, void* userData)
            {
                var overflow = (statusFlags & PaStreamCallbackFlags.InputOverflow) != 0;
                var samples = new short[input == null ? 0 : frameCount];
                if (samples.Length > 0) Marshal.Copy((IntPtr)input, samples, 0, samples.Length);
                sender.Add(samples, overflow);
                return PaStreamCallbackResult.Continue;
            }

            // The sender's thread, at the controller's stop: StopStream, not AbortStream, so the device hands over what it
            // holds; no callback comes once it returns.
            void StopDevice()
            {
                lock (streamGate)
                {
                    if (stream == null || stopped) return;
                    var error = PortAudio.StopStream(stream);
                    stopped = true;
                    if (error < PaError.NoError)
                        Console.Error.WriteLine("MicrophoneCapture: '" + deviceName + "' would not stop cleanly at the stop: " + Describe(error));
                }
            }

            void Close()
            {
                lock (streamGate)
                {
                    if (stream != null)
                    {
                        if (!stopped) PortAudio.AbortStream(stream);
                        PortAudio.CloseStream(stream);
                        stream = null;
                    }
                    if (initialized)
                    {
                        PortAudio.Terminate();
                        initialized = false;
                    }
                }
            }

            public void Dispose()
            {
                stopping?.Dispose();
                sender.Cancel();
                Close();
                GC.KeepAlive(callback);
            }
        }
    }
}
