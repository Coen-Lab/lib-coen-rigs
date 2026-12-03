using System;
using System.ComponentModel;
using System.Globalization;
using System.Reactive.Concurrency;
using System.Reactive.Linq;
using Bonsai;
using Bonsai.Harp;
using OpenCV.Net;

namespace OpenRigs.Devices
{
    /// <summary>
    /// A microphone buffer's spectrum for the live view: a column each 10 ms, 1 kHz bands from 0 to half the sample rate
    /// (96 at 192 kHz), each band's power in dBFS as a byte, dB = DbMin + DbStep * byte.
    /// </summary>
    public class SpectrumColumns
    {
        /// <summary>Each column's length, in seconds.</summary>
        public const double ColumnSeconds = 0.01;

        /// <summary>Each band's width, in Hz.</summary>
        public const int BandHz = 1000;

        /// <summary>The dBFS a byte of 0 stands for, and anything quieter.</summary>
        public const double DbMin = -128;

        /// <summary>The dB a step of the byte stands for.</summary>
        public const double DbStep = 0.5;

        /// <summary>Gets the Harp time, in seconds, of the first column's first sample; NaN before the Harp clock ticks.</summary>
        public double HarpTime { get; private set; }

        /// <summary>Gets the number of columns.</summary>
        public int Columns { get; private set; }

        /// <summary>Gets the number of bands in each column.</summary>
        public int Bands { get; private set; }

        /// <summary>Gets the bytes, Columns x Bands, a column after another, band 0 (0 to 1 kHz) first in each.</summary>
        public byte[] Values { get; private set; } = new byte[0];

        /// <summary>Gets the live view message header's fields for this spectrum, as JSON with no braces.</summary>
        public string HeaderFields
        {
            get
            {
                return string.Format(CultureInfo.InvariantCulture,
                    "\"kind\":\"spectrum\",\"harpTime\":{0},\"columnSeconds\":{1},\"bands\":{2},\"bandHz\":{3},\"dbMin\":{4},\"dbStep\":{5}",
                    double.IsNaN(HarpTime) || double.IsInfinity(HarpTime) ? "null" : HarpTime.ToString("R", CultureInfo.InvariantCulture),
                    ColumnSeconds, Bands, BandHz, DbMin, DbStep);
            }
        }

        /// <summary>A power in dBFS as a byte: (dB - DbMin) / DbStep, rounded, 0 to 255; silence (no power) is 0.</summary>
        public static byte Quantise(double db)
        {
            if (double.IsNaN(db)) return 0;
            var step = Math.Round((db - DbMin) / DbStep, MidpointRounding.AwayFromZero);
            return (byte)Math.Max(0, Math.Min(255, step));
        }

        /// <summary>
        /// The spectrum of <paramref name="buffer"/>, whose last sample reached the workflow at Harp time
        /// <paramref name="arrivedSeconds"/>. Each column is ColumnSeconds of samples under a Hann window; a band's power is
        /// the mean square its bins hold (Parseval), so a full-scale sine reads 0 dBFS in its band. Samples past the last
        /// whole column are left out.
        /// </summary>
        public static SpectrumColumns From(MicrophoneBuffer buffer, double arrivedSeconds)
        {
            var rate = buffer.SampleRate;
            var length = (int)Math.Round(rate * ColumnSeconds);
            var columns = length > 1 ? buffer.Cols / length : 0;
            var bands = rate / 2 / BandHz;
            var spectrum = new SpectrumColumns
            {
                HarpTime = arrivedSeconds - (double)buffer.Cols / rate,
                Columns = columns,
                Bands = bands,
                Values = new byte[columns * bands],
            };
            if (columns == 0 || bands == 0) return spectrum;

            var window = new float[length];
            double windowSquares = 0;
            for (var i = 0; i < length; i++)
            {
                window[i] = (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / length));  // periodic Hann
                windowSquares += window[i] * window[i];
            }
            var samples = new short[columns * length];
            System.Runtime.InteropServices.Marshal.Copy(buffer.Data, samples, 0, samples.Length);
            using (var input = new Mat(columns, length, Depth.F32, 1))
            using (var output = new Mat(columns, length, Depth.F32, 1))
            {
                var values = new float[columns * length];
                for (var i = 0; i < values.Length; i++) values[i] = samples[i] / 32768f * window[i % length];
                System.Runtime.InteropServices.Marshal.Copy(values, 0, input.Data, values.Length);
                CV.DFT(input, output, DiscreteTransformFlags.Forward | DiscreteTransformFlags.Rows, 0);
                System.Runtime.InteropServices.Marshal.Copy(output.Data, values, 0, values.Length);

                // Each row packed as OpenCV's CCS: Re0, Re1, Im1, Re2, Im2, ..., the last bin (Nyquist) left out.
                var power = new double[bands];
                for (var c = 0; c < columns; c++)
                {
                    Array.Clear(power, 0, bands);
                    var row = c * length;
                    for (var k = 0; k < (length + 1) / 2; k++)
                    {
                        var band = (int)((long)k * rate / length / BandHz);
                        if (band >= bands) break;
                        power[band] += k == 0
                            ? values[row] * (double)values[row]
                            : 2 * (values[row + 2 * k - 1] * (double)values[row + 2 * k - 1] + values[row + 2 * k] * (double)values[row + 2 * k]);
                    }
                    for (var b = 0; b < bands; b++)
                    {
                        // Mean square over length * windowSquares; 0 dBFS is a full-scale sine's, 0.5.
                        spectrum.Values[c * bands + b] = Quantise(10 * Math.Log10(power[b] / (length * windowSquares) / 0.5));
                    }
                }
            }
            return spectrum;
        }
    }

    /// <summary>
    /// Each microphone buffer's spectrum for the live view (SpectrumColumns), worked out on a thread of its own, so the
    /// buffers' recording never waits on it.
    /// </summary>
    [Combinator]
    [WorkflowElementCategory(ElementCategory.Transform)]
    [Description("Each microphone buffer's spectrum for the live view: a column each 10 ms, 1 kHz bands up to half the sample rate, each band's power in dBFS as a byte (dB = -128 + 0.5 x byte). Worked out on a thread of its own, so recording never waits on it.")]
    public class MicrophoneSpectrum
    {
        /// <summary>The spectrum of each buffer, stamped with the Harp time it reached the workflow.</summary>
        /// <param name="source">The buffers, each with the Harp time its last sample reached the workflow.</param>
        /// <returns>Each buffer's spectrum, on a thread of this node's own.</returns>
        public IObservable<SpectrumColumns> Process(IObservable<Timestamped<MicrophoneBuffer>> source)
        {
            return Observable.Using(
                () => new EventLoopScheduler(start => new System.Threading.Thread(start) { IsBackground = true, Name = "MicrophoneSpectrum" }),
                thread => source.ObserveOn(thread).Select(buffer => SpectrumColumns.From(buffer.Value, buffer.Seconds)));
        }
    }
}
