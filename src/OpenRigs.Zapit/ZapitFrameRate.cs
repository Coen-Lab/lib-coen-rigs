using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Reactive.Linq;
using Bonsai;

namespace OpenRigs.Zapit
{
    /// <summary>
    /// The Zapit camera's frame rate, from its experiment .pfs: the camera is not triggered, so it runs at its own
    /// AcquisitionFrameRate, and the recording is written at that rate.
    /// </summary>
    [Combinator]
    [Description("The Zapit camera's frame rate in Hz, the AcquisitionFrameRate of its experiment .pfs. Input: the .pfs's path. Stops the workflow if the file has any trigger mode on, auto exposure, its frame rate off, or an exposure longer than one frame.")]
    [WorkflowElementCategory(ElementCategory.Transform)]
    public class ZapitFrameRate
    {
        /// <summary>Each .pfs's frame rate in Hz.</summary>
        public IObservable<double> Process(IObservable<string> source) => source.Select(path => Read(path, File.ReadAllText(path)));

        /// <summary>The frame rate in Hz of the .pfs <paramref name="text"/> (read from <paramref name="path"/>), or throws saying what to change.</summary>
        public static double Read(string path, string text)
        {
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var line in text.Split('\n'))
            {
                if (line.StartsWith("#", StringComparison.Ordinal)) continue;
                var parts = line.TrimEnd('\r').Split('\t');
                if (parts.Length == 2) values[parts[0]] = parts[1];
                else if (parts.Length == 3) values[parts[0] + " " + parts[1]] = parts[2];
            }

            string Fix(string what) => $"The Zapit camera's settings file {path} {what}. The camera is not triggered, so the recording takes its frame rate from this file: save the .pfs again from Pylon Viewer with this fixed.";
            foreach (var pair in values)
                if (pair.Key.StartsWith("TriggerMode", StringComparison.Ordinal) && pair.Value == "On")
                    throw new InvalidOperationException(Fix("has TriggerMode On (" + pair.Key + ")"));
            if (values.TryGetValue("ExposureAuto", out var auto) && auto != "Off")
                throw new InvalidOperationException(Fix("has ExposureAuto " + auto + ", which can lengthen the exposure past one frame"));
            if (!values.TryGetValue("AcquisitionFrameRateEnable", out var enabled) || enabled != "1")
                throw new InvalidOperationException(Fix("does not enable AcquisitionFrameRate"));
            if (!values.TryGetValue("AcquisitionFrameRate", out var rateText)
                || !double.TryParse(rateText, NumberStyles.Float, CultureInfo.InvariantCulture, out var rateHz) || !(rateHz > 0))
                throw new InvalidOperationException(Fix("has no AcquisitionFrameRate above 0"));
            if (values.TryGetValue("ExposureTime", out var exposureText)
                && double.TryParse(exposureText, NumberStyles.Float, CultureInfo.InvariantCulture, out var exposureUs) && exposureUs > 1e6 / rateHz)
                throw new InvalidOperationException(Fix(string.Format(CultureInfo.InvariantCulture,
                    "has an ExposureTime of {0} us, longer than one frame at its AcquisitionFrameRate of {1} Hz ({2:0} us), so the camera would run slower than the recording says",
                    exposureUs, rateHz, 1e6 / rateHz)));
            return rateHz;
        }
    }
}
