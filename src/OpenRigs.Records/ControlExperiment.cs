using System;
using System.Collections.Generic;
using OpenRigs.Control;

namespace OpenRigs.Records
{
    /// <summary>The running OpenRigs.Control experiment (ExperimentControl's ControlState.Current), as the manifest records it.</summary>
    class ControlExperiment
    {
        readonly ControlState state;

        internal ControlExperiment(ControlState state)
        {
            this.state = state;
        }

        /// <summary>The running ControlServer's experiment, or null when no ControlServer runs.</summary>
        public static ControlExperiment Current()
        {
            var state = ControlState.Current;
            return state != null ? new ControlExperiment(state) : null;
        }

        /// <summary>The subject ID ControlServer was given.</summary>
        public string SubjectId { get { return state.SubjectId; } }

        /// <summary>The session ID ControlServer was given.</summary>
        public string SessionId { get { return state.SessionId; } }

        /// <summary>The why of a controller's stop; null unless the controller stopped the experiment.</summary>
        public string StopReason { get { return state.StopReason; } }

        /// <summary>Whether the controller's stop was thrown into the workflow: at once, or after a piece's stop delay, an
        /// error during which ends the run on that error.</summary>
        public bool StopThrown { get { return state.StopThrown; } }

        /// <summary>When the workflow reported Finished; null if it never did.</summary>
        public DateTime? FinishedAt { get { return state.FinishedAt; } }

        /// <summary>Who the controller said launched the experiment, as (ID, name); null if it named
        /// nobody.</summary>
        public KeyValuePair<string, string>? LaunchedBy { get { return Named(state.LaunchedBy); } }

        /// <summary>Who the controller said sent Go, as (ID, name); null if it named nobody.</summary>
        public KeyValuePair<string, string>? GoBy { get { return Named(state.GoBy); } }

        /// <summary>Who the controller said sent the stop, as (ID, name); null if it named nobody.</summary>
        public KeyValuePair<string, string>? StoppedBy { get { return Named(state.StoppedBy); } }

        static KeyValuePair<string, string>? Named(Person person)
        {
            if (person == null) return null;
            return new KeyValuePair<string, string>(person.Id ?? "", person.Name ?? "");
        }

        /// <summary>Whether Go has been taken.</summary>
        public bool HasGo { get { return state.Go != null; } }

        /// <summary>The subject ID on the Go event, or ControlServer's before Go.</summary>
        public string GoSubjectId { get { return HasGo ? state.Go.SubjectId : SubjectId; } }

        /// <summary>The session ID on the Go event, or ControlServer's before Go.</summary>
        public string GoSessionId { get { return HasGo ? state.Go.SessionId : SessionId; } }

        /// <summary>When Go was taken, in UTC; null before Go.</summary>
        public DateTime? GoTime { get { return HasGo ? state.Go.Time : (DateTime?)null; } }
    }
}
