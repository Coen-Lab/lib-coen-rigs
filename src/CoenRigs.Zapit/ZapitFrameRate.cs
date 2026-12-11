using Bonsai;
using CoenRigs.Core;
using CoenRigs.Devices;
using CoenRigs.Devices.Rigs;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Reactive.Linq;

namespace CoenRigs.Zapit
{
    /// <summary>
    /// The Zapit camera's (Camera-Zapit's) frame rate, which its recording is written at. Its experiment .pfs says how it
    /// runs: with a TriggerMode On it is triggered by the board line whose CameraTrigger targets name Camera-Zapit, at that
    /// trigger's frequency; with every TriggerMode Off it runs at the .pfs's AcquisitionFrameRate, and no line may name it.
    /// </summary>
    [Combinator]
    [Description("The Zapit camera's frame rate in Hz: the board trigger's frequency if its experiment .pfs has a TriggerMode On (exactly one enabled CameraTrigger line must name Camera-Zapit), else the .pfs's AcquisitionFrameRate (no line may name it). Input: the .pfs's path and the board. Stops the workflow on auto exposure or an exposure longer than a frame.")]
    [WorkflowElementCategory(ElementCategory.Transform)]
    public class ZapitFrameRate
    {
        /// <summary>The camera's name in the board's wiring.</summary>
        public const string Camera = "Camera-Zapit";

        /// <summary>The time a triggered camera needs between an exposure's end and the next trigger, as <see cref="CameraTrigger"/>'s default.</summary>
        public const double MarginMicroseconds = 1000;

        /// <summary>Each .pfs and board's frame rate in Hz.</summary>
        public IObservable<double> Process(IObservable<Tuple<string, NamedDevice<BehaviorBoard>>> source) =>
            source.Select(pair => Read(pair.Item1, File.ReadAllText(pair.Item1), pair.Item2));

        /// <summary>The frame rate in Hz for the .pfs <paramref name="text"/> (read from <paramref name="path"/>) on
        /// <paramref name="board"/>, or throws saying what to change.</summary>
        public static double Read(string path, string text, NamedDevice<BehaviorBoard> board)
        {
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var line in text.Split('\n'))
            {
                if (line.StartsWith("#", StringComparison.Ordinal)) continue;
                var parts = line.TrimEnd('\r').Split('\t');
                if (parts.Length == 2) values[parts[0]] = parts[1];
                else if (parts.Length == 3) values[parts[0] + " " + parts[1]] = parts[2];
            }

            string Fix(string what) => $"The Zapit camera's settings file {path} {what}: save the .pfs again from Pylon Viewer with this fixed.";
            if (values.TryGetValue("ExposureAuto", out var auto) && auto != "Off")
                throw new InvalidOperationException(Fix("has ExposureAuto " + auto + ", which can lengthen the exposure past one frame"));
            if (!values.TryGetValue("ExposureTime", out var exposureText)
                || !double.TryParse(exposureText, NumberStyles.Float, CultureInfo.InvariantCulture, out var exposureUs))
                throw new InvalidOperationException(Fix("has no ExposureTime, so its exposure cannot be checked against a frame"));

            string triggerMode = null;
            foreach (var pair in values)
                if (pair.Key.StartsWith("TriggerMode", StringComparison.Ordinal) && pair.Value == "On") triggerMode = pair.Key;
            double hz;
            if (triggerMode != null)
            {
                var sourceKey = "TriggerSource" + triggerMode.Substring("TriggerMode".Length);
                if (!values.TryGetValue(sourceKey, out var source) || !source.StartsWith("Line", StringComparison.Ordinal))
                    throw new InvalidOperationException(Fix("has " + triggerMode + " On but its TriggerSource is " + (source ?? "not given") +
                        ", not a Line, so the board's pulses never reach the camera"));
                if (values.TryGetValue("TriggerMode {TriggerSelector=FrameBurstStart}", out var burstMode) && burstMode == "On"
                    && values.TryGetValue("AcquisitionBurstFrameCount", out var burst) && burst != "1")
                    throw new InvalidOperationException(Fix("has FrameBurstStart On with an AcquisitionBurstFrameCount of " + burst +
                        ", so the camera takes that many frames a pulse and the recording's rate would be wrong (set it to 1)"));
                CameraTrigger.Line(Camera, board, out hz);
                if (!(hz > 0)) throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture,
                    "{0}'s trigger frequency for {1} in rig.yml is {2} Hz; it must be above 0.", board.Name, Camera, hz));
                if (exposureUs + MarginMicroseconds > 1e6 / hz) throw new InvalidOperationException(Fix(string.Format(CultureInfo.InvariantCulture,
                    "has an ExposureTime of {0} us, longer than {1:0} us, the most that fits one period of its {2} Hz board trigger less {3} us for the camera, so the camera would skip triggers",
                    exposureUs, 1e6 / hz - MarginMicroseconds, hz, MarginMicroseconds)));
                if (values.TryGetValue("AcquisitionFrameRateEnable", out var capped) && capped == "1"
                    && values.TryGetValue("AcquisitionFrameRate", out var capText)
                    && double.TryParse(capText, NumberStyles.Float, CultureInfo.InvariantCulture, out var capHz) && capHz < hz)
                    throw new InvalidOperationException(Fix(string.Format(CultureInfo.InvariantCulture,
                        "has TriggerMode On but caps the camera at an AcquisitionFrameRate of {0} Hz, below its {1} Hz board trigger, so the camera would skip triggers (set AcquisitionFrameRateEnable 0)",
                        capHz, hz)));
                return hz;
            }
            var lines = CameraTrigger.LinesNaming(Camera, board);
            if (lines.Length > 0)
                throw new InvalidOperationException(string.Format(
                    "{0}'s wiring in rig.yml names {1} as a CameraTrigger target ({2}), but {1}'s settings file {3} has every TriggerMode Off, so the camera runs on its own clock: " +
                    "take {1} out of those targets, or set TriggerMode On in the .pfs.", board.Name, Camera, string.Join(", ", lines), path));
            if (!values.TryGetValue("AcquisitionFrameRateEnable", out var enabled) || enabled != "1")
                throw new InvalidOperationException(Fix("has every TriggerMode Off but does not enable AcquisitionFrameRate, so the camera's frame rate is unknown"));
            if (!values.TryGetValue("AcquisitionFrameRate", out var rateText)
                || !double.TryParse(rateText, NumberStyles.Float, CultureInfo.InvariantCulture, out hz) || !(hz > 0))
                throw new InvalidOperationException(Fix("has no AcquisitionFrameRate above 0"));
            if (exposureUs > 1e6 / hz)
                throw new InvalidOperationException(Fix(string.Format(CultureInfo.InvariantCulture,
                    "has an ExposureTime of {0} us, longer than one frame at its AcquisitionFrameRate of {1} Hz ({2:0} us), so the camera would run slower than the recording says",
                    exposureUs, hz, 1e6 / hz)));
            return hz;
        }
    }
}
