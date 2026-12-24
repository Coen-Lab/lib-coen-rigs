using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive.Linq;
using Bonsai;
using CoenRigs.Control;

namespace CoenRigs.Tests
{
    /// <summary>
    /// ControlServer's events in a test workflow, without a controller: each of Events (separated by ';') as a ControlEvent,
    /// 0.1 s apart from DueSeconds, then completes. "Go" (subject test, session 001), "Set Name=Value", "Stopping reason",
    /// else a command, its name then its arguments.
    /// </summary>
    [Combinator]
    [WorkflowElementCategory(ElementCategory.Source)]
    public class StandInControlEvents
    {
        /// <summary>The events, separated by ';'.</summary>
        public string Events { get; set; }

        /// <summary>When the first event comes, in seconds from subscription.</summary>
        public double DueSeconds { get; set; }

        /// <summary>The events, in order.</summary>
        public IObservable<ControlEvent> Process()
        {
            var events = (Events ?? "").Split(';').Select(e => e.Trim()).Where(e => e.Length > 0).Select(Parse).ToList();
            return Observable.Timer(TimeSpan.FromSeconds(DueSeconds), TimeSpan.FromSeconds(0.1)).Take(events.Count).Select(i => events[(int)i]);
        }

        /// <summary>One event from its text.</summary>
        public static ControlEvent Parse(string text)
        {
            var words = text.Split(new[] { ' ' }, 2);
            var rest = words.Length > 1 ? words[1] : "";
            // As ControlServer sends each: Go named go with no arguments, Stopping named stop with the reason.
            var e = new ControlEvent { Kind = ControlEventKind.Command, Name = words[0], Arguments = rest, SubjectId = "test", SessionId = "001",
                Parameters = new Dictionary<string, string> { { "TrainingStage", "2" } }, Time = DateTime.UtcNow };
            if (words[0] == "Go") { e.Kind = ControlEventKind.Go; e.Name = "go"; e.Arguments = ""; }
            else if (words[0] == "Stopping") { e.Kind = ControlEventKind.Stopping; e.Name = "stop"; }
            else if (words[0] == "Set") { e.Kind = ControlEventKind.Set; e.Name = rest.Split('=')[0]; e.Arguments = rest.Substring(e.Name.Length).TrimStart('='); }
            return e;
        }
    }
}
