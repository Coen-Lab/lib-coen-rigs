using System;
using System.ComponentModel;
using System.Reactive.Linq;
using Bonsai;

namespace OpenRigs.Zapit
{
    /// <summary>
    /// The Zapit camera's error as its message, for a workflow that shows the camera alone (ZapitCameraView) and must go on
    /// when it fails: the camera held by another program, its .pfs missing or refused, or its frame rate wrong for rig.yml.
    /// Nothing while the camera runs; at its error, the message, once, also written on stderr, and the sequence ends. A task
    /// never uses it: there a failed camera stops the experiment.
    /// </summary>
    [Combinator]
    [WorkflowElementCategory(ElementCategory.Combinator)]
    [Description("The Zapit camera's error as its message, once (also on stderr), the workflow going on: nothing while the camera runs. For a workflow that shows the camera alone (ZapitCameraView); a task's camera error stops it.")]
    public class ZapitCameraErrors
    {
        /// <summary>Nothing for each of <paramref name="source"/>; its error's message, then the end.</summary>
        public IObservable<string> Process<TSource>(IObservable<TSource> source) =>
            source.IgnoreElements().Select(_ => "").Catch<string, Exception>(error =>
            {
                Console.Error.WriteLine("ZapitCameraErrors: the Zapit camera stopped; the workflow goes on: " + error.Message);
                return Observable.Return(error.Message);
            });
    }
}
