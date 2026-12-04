using System;
using System.ComponentModel;
using System.Globalization;
using System.Reactive.Linq;
using Bonsai;

namespace OpenRigs.Zapit
{
    /// <summary>The Zapit camera view's white margin in force and its answer on the metric Zapit-Main.ViewWhiteMargin.</summary>
    public class ZapitViewWhiteMarginStep
    {
        /// <summary>Set, or Refused.</summary>
        public string Stage { get; set; } = "";

        /// <summary>#n and the margin set, or #n, why it was refused and the margin in force (; Now m).</summary>
        public string Detail { get; set; } = "";

        /// <summary>The margin in force after this step.</summary>
        public double Margin { get; set; }

        /// <summary>The step as the metric: the stage, a space, the detail.</summary>
        public override string ToString() => Stage + " " + Detail;
    }

    /// <summary>
    /// The Zapit camera view's white margin (rig.yml zapit.camera.viewWhiteMargin): the live view's white is rig.yml's
    /// recordingWhiteCounts times it (ZapitViewWhite), so above 1 dims the picture; the stills never take it. Starts at rig.yml's value (Set #0 m), then
    /// takes each Zapit-Main.ViewWhiteMargin request, "#n m", before and after Go: m a number above 0 and at most
    /// <see cref="Largest"/>, n a whole number from 1 (no valid number is #0).
    /// </summary>
    [Combinator]
    [Description("The Zapit view's white margin: rig.yml's (Set #0 m) at start, then each Zapit-Main.ViewWhiteMargin request (#n m, m above 0 and at most 100) as Set #n m, or Refused #n <why>; Now m.")]
    [WorkflowElementCategory(ElementCategory.Combinator)]
    public class ZapitViewWhiteMarginRequest
    {
        /// <summary>The largest margin taken, as rig.yml's.</summary>
        public const double Largest = 100;

        /// <summary>rig.yml's margin (<paramref name="starts"/>), then each request's, as steps carrying the margin in force.</summary>
        public IObservable<ZapitViewWhiteMarginStep> Process(IObservable<double> starts, IObservable<string> requests) => Observable.Defer(() =>
        {
            var gate = new object();
            var margin = double.NaN;
            return starts.Select(start => { lock (gate) return Answer(0, start, null, ref margin); })
                .Merge(requests.Select(request => { lock (gate) return Parse(request, ref margin); }));
        });

        /// <summary>One request ("#n m") as a step, <paramref name="margin"/> the one in force, changed when it is set.</summary>
        public static ZapitViewWhiteMarginStep Parse(string? request, ref double margin)
        {
            var parts = (request ?? "").Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var number = 0;
            if (parts.Length == 0 || !parts[0].StartsWith("#", StringComparison.Ordinal)
                || !int.TryParse(parts[0].Substring(1), NumberStyles.None, CultureInfo.InvariantCulture, out number) || number < 1)
                return Answer(0, 0, "no request number (#n, n from 1): " + (request ?? ""), ref margin);
            if (parts.Length != 2 || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var asked))
                return Answer(number, 0, "not one margin (#n m): " + request, ref margin);
            return Answer(number, asked, null, ref margin);
        }

        static ZapitViewWhiteMarginStep Answer(int number, double asked, string? refusal, ref double margin)
        {
            if (refusal == null && !(asked > 0 && asked <= Largest))
                refusal = "the margin must be above 0 and at most " + Largest.ToString(CultureInfo.InvariantCulture) + ", not " + asked.ToString(CultureInfo.InvariantCulture);
            if (refusal == null) margin = asked;
            var now = margin.ToString(CultureInfo.InvariantCulture);
            return refusal == null
                ? new ZapitViewWhiteMarginStep { Stage = "Set", Detail = "#" + number.ToString(CultureInfo.InvariantCulture) + " " + now, Margin = margin }
                : new ZapitViewWhiteMarginStep { Stage = "Refused", Detail = "#" + number.ToString(CultureInfo.InvariantCulture) + " " + refusal + "; Now " + now, Margin = margin };
        }
    }
}
