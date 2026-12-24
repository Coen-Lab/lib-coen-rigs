using System;
using System.ComponentModel;
using System.Globalization;
using System.Reactive.Linq;
using Bonsai;
using CoenRigs.Logging;
using CoenRigs.Zapit;

namespace CoenRigs.Opto
{
    /// <summary>
    /// Each ZapitDaq event as its WorkflowData_Events row (TaskLogsZapitDaq): Event Zapit, Detail the event's fields, Value the
    /// trial. Numbers are written in the invariant culture: an expression's ToString used the PC's, so a comma-decimal culture
    /// wrote "powerMw 1,5", which EventRow then turned into "1;5".
    /// </summary>
    [Combinator]
    [WorkflowElementCategory(ElementCategory.Transform)]
    [Description("Each ZapitDaq event as an Events row: Event Zapit, Detail its kind, trial, condition, laser, power asked and capped, arm time, samples, streaming, underflows and detail, Value the trial; numbers with a point whatever the PC's culture.")]
    public class ZapitEventRow
    {
        /// <summary>Makes each event's row.</summary>
        /// <param name="source">ZapitDaq's events (Zapit.Events).</param>
        /// <returns>One row for each event.</returns>
        public IObservable<EventRow> Process(IObservable<ZapitDaqEvent> source)
        {
            return source.Select(Of);
        }

        /// <summary>One event's row.</summary>
        public static EventRow Of(ZapitDaqEvent e)
        {
            return new EventRow("Zapit", string.Format(CultureInfo.InvariantCulture,
                "{0} trial {1} condition {2} laserOn {3} powerMw {4} cappedPowerMw {5} powerCapped {6} armSeconds {7} samples {8}/{9} streamed {10} minSamplesAhead {11} earlyStopAt {12} rampFrom {13} underflows {14} detail {15}",
                e.Kind, e.Trial, e.Condition, e.LaserOn, e.PowerMw, e.CappedPowerMw, e.PowerCapped, e.ArmSeconds, e.SamplesGenerated, e.Samples,
                e.Streamed, e.MinSamplesAhead, e.EarlyStopAt, e.RampFrom, e.Underflows, e.Detail), e.Trial);
        }
    }
}
