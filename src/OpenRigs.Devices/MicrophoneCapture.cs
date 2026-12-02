using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Reactive.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Bonsai;
using OpenCV.Net;
using PortAudioNet;
using PortAudioNet.Wasapi;

namespace OpenRigs.Devices
{
    /// <summary>
    /// Records a microphone through WASAPI in exclusive mode (PortAudio), as 16-bit mono buffers of BufferLength ms, the
    /// same Mat (1 row, a column a sample) Bonsai.Audio's AudioCapture gives. Exclusive mode takes the device's own samples
    /// at SampleRate: Windows' shared capture path, which AudioCapture's OpenAL uses, can hand programs 48 kHz whatever the
    /// device's Default Format, so an ultrasonic microphone recorded through it has nothing above 24 kHz (a lab rig,
    /// 2 Dec 2026). The device must open at SampleRate, 1 channel, or the workflow stops at Start saying why, as it does
    /// when another program has the microphone. A microphone that stops sending mid-run is reported on stderr and the run
    /// goes on.
    /// </summary>
    [Description("Records a microphone through WASAPI exclusive mode as 16-bit mono buffers, as AudioCapture's, at the device's own SampleRate. Stops the workflow at Start, saying why, if the device cannot be opened at SampleRate.")]
    [WorkflowElementCategory(ElementCategory.Source)]
    public class MicrophoneCapture : Source<Mat>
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
        public override IObservable<Mat> Generate()
        {
            return Observable.Create<Mat>(observer =>
            {
                var frames = (int)Math.Round(SampleRate * BufferLength / 1000.0);
                if (frames < 1) throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, "MicrophoneCapture's BufferLength {0} ms is less than one sample at {1} Hz.", BufferLength, SampleRate));
                return new CaptureStream(DeviceName, SampleRate, frames, Exclusive, observer);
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

        // One open stream: PortAudio's callback copies each block of samples into a queue, and a thread of its own fills
        // the buffers and sends them, so what the workflow does with a buffer never holds up the device.
        sealed unsafe class CaptureStream : IDisposable
        {
            const double SilentWarningSeconds = 2;
            const uint DeviceInUse = 0x8889000A;  // AUDCLNT_E_DEVICE_IN_USE: another program has the device in exclusive mode
            readonly IObserver<Mat> observer;
            readonly string deviceName;
            readonly int sampleRate;
            readonly int frames;
            readonly BlockingCollection<short[]> blocks = new BlockingCollection<short[]>();
            readonly PortAudio.PaStreamCallback callback;
            readonly CancellationTokenSource cancel = new CancellationTokenSource();
            readonly Thread thread;
            readonly long maxQueuedSamples;
            PaStream* stream;
            bool initialized;
            long queuedSamples;
            long overflows;
            long droppedSamples;

            public CaptureStream(string deviceName, int sampleRate, int frames, bool exclusive, IObserver<Mat> observer)
            {
                this.observer = observer;
                this.deviceName = deviceName;
                this.sampleRate = sampleRate;
                this.frames = frames;
                maxQueuedSamples = 30L * sampleRate;
                callback = OnBlock;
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
                thread = new Thread(SendBuffers) { IsBackground = true, Name = "MicrophoneCapture " + deviceName };
                thread.Start();
            }

            void Open(bool exclusive)
            {
                var devices = ListWasapiCaptureDevices();
                var device = devices[FindDevice(devices.Select(d => d.Value).ToList(), deviceName)];
                var mode = exclusive ? "WASAPI exclusive mode" : "WASAPI shared raw mode";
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
                    if (exclusive && host != null && (uint)host->errorCode == DeviceInUse)
                    {
                        throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture,
                            "The microphone '{0}' is in use: another program has it open (a recorder, a call, another Bonsai, a preflight), and in WASAPI exclusive mode only one program can. Close it and Start again.",
                            device.Value));
                    }
                    throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture,
                        "The microphone '{0}' would not open in {1} at {2} Hz, 1 channel, 16 bit: {3}. {4}",
                        device.Value, mode, sampleRate, Describe(error),
                        exclusive ? "Another program may have it open (a recorder, a call, another Bonsai): close it and Start again."
                                  : "Windows' Default Format for it must be " + sampleRate + " Hz."));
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
                if ((statusFlags & PaStreamCallbackFlags.InputOverflow) != 0) Interlocked.Increment(ref overflows);
                if (input == null || frameCount == 0) return PaStreamCallbackResult.Continue;
                if (Interlocked.Read(ref queuedSamples) + frameCount > maxQueuedSamples)
                {
                    Interlocked.Add(ref droppedSamples, frameCount);
                    return PaStreamCallbackResult.Continue;
                }
                var block = new short[frameCount];
                Marshal.Copy((IntPtr)input, block, 0, (int)frameCount);
                Interlocked.Add(ref queuedSamples, frameCount);
                blocks.Add(block);
                return PaStreamCallbackResult.Continue;
            }

            void SendBuffers()
            {
                var token = cancel.Token;
                Mat? buffer = null;
                var filled = 0;
                var silentSince = DateTime.UtcNow;
                var warnedSilent = false;
                long reportedOverflows = 0, reportedDropped = 0;
                try
                {
                    while (!token.IsCancellationRequested)
                    {
                        if (!blocks.TryTake(out var block, 500, token))
                        {
                            if (!warnedSilent && (DateTime.UtcNow - silentSince).TotalSeconds >= SilentWarningSeconds)
                            {
                                Console.Error.WriteLine(string.Format(CultureInfo.InvariantCulture,
                                    "MicrophoneCapture: '{0}' has sent nothing for {1} s (unplugged?). The run goes on without it.", deviceName, SilentWarningSeconds));
                                warnedSilent = true;
                            }
                            continue;
                        }
                        silentSince = DateTime.UtcNow;
                        warnedSilent = false;
                        Interlocked.Add(ref queuedSamples, -block.Length);
                        var offset = 0;
                        while (offset < block.Length)
                        {
                            buffer ??= new Mat(1, frames, Depth.S16, 1);
                            var count = Math.Min(block.Length - offset, frames - filled);
                            Marshal.Copy(block, offset, buffer.Data + filled * sizeof(short), count);
                            offset += count;
                            filled += count;
                            if (filled == frames)
                            {
                                observer.OnNext(buffer);
                                buffer = null;
                                filled = 0;
                            }
                        }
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
                }
                catch (OperationCanceledException) { }
                catch (Exception error) { observer.OnError(error); }
            }

            void Close()
            {
                if (stream != null)
                {
                    PortAudio.AbortStream(stream);
                    PortAudio.CloseStream(stream);
                    stream = null;
                }
                if (initialized)
                {
                    PortAudio.Terminate();
                    initialized = false;
                }
            }

            public void Dispose()
            {
                Close();
                cancel.Cancel();
                if (thread != null && thread != Thread.CurrentThread) thread.Join();
                GC.KeepAlive(callback);
            }
        }
    }
}
