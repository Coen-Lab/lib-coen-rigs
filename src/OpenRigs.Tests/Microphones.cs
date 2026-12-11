using System;
using System.Reactive.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Bonsai;
using OpenRigs.Devices;

namespace OpenRigs.Tests
{
    /// <summary>The microphone on a desk: the pieces' rig with one, and buffers of a sine.</summary>
    public static class Microphones
    {
        const int Rate = 192000;
        const int BufferSamples = 19200;   // 100 ms

        // A buffer of a sine of amplitude (full scale 1) at hz, on where on(sample) says, else silent.
        public static MicrophoneBuffer Sine(double hz, double amplitude, Func<int, bool> on = null)
        {
            var samples = new short[BufferSamples];
            for (var i = 0; i < samples.Length; i++)
            {
                if (on == null || on(i)) samples[i] = (short)Math.Round(32767 * amplitude * Math.Sin(2 * Math.PI * hz * i / Rate));
            }
            var buffer = new MicrophoneBuffer(BufferSamples, Rate, 0, 0);
            Marshal.Copy(samples, 0, buffer.Data, samples.Length);
            return buffer;
        }

        // The rig with the template's microphone block uncommented, as a rig with a microphone has it.
        public static string WithMicrophone(string rig)
        {
            return Regex.Replace(rig, @"(?m)^# (microphone:|  ultraMic:|    deviceName:|    sampleRate:|    bufferLengthMs:)", "$1");
        }
    }

    /// <summary>The Harp clock on a desk: 12.5 s, and no tick after.</summary>
    public class StandInHarpTime : Source<double>
    {
        /// <summary>12.5 at once, never ending.</summary>
        public override IObservable<double> Generate() => Observable.Return(12.5).Concat(Observable.Never<double>());
    }

    /// <summary>A microphone on a desk: a 100 ms buffer at 192 kHz of a 30.5 kHz sine at half full scale, every 100 ms.</summary>
    public class StandInMicrophone : Source<MicrophoneBuffer>
    {
        /// <summary>The buffers.</summary>
        public override IObservable<MicrophoneBuffer> Generate()
        {
            return Observable.Interval(TimeSpan.FromMilliseconds(100)).Select(_ => Microphones.Sine(30500, 0.5));
        }
    }
}
