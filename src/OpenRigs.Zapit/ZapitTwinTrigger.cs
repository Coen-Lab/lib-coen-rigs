using Bonsai;
using System;
using System.ComponentModel;
using System.Reactive.Linq;

namespace OpenRigs.Zapit
{
    /// <summary>ZapitDaq's Trigger with each trigger the loop raises: the simulated twin's edge (it has no line); the NI DAQ starts on the line and ignores it.</summary>
    [Combinator]
    [Description("A ZapitDaq Trigger for each input (the loop's Trigger events): the simulated twin's trigger edge, as the line's on a rig, where the NI DAQ ignores it.")]
    [WorkflowElementCategory(ElementCategory.Transform)]
    public class ZapitTwinTrigger
    {
        /// <summary>Each input's Trigger.</summary>
        public IObservable<ZapitDaqCommand> Process<TSource>(IObservable<TSource> source)
        {
            return source.Select(_ => new ZapitDaqCommand { Kind = ZapitDaqCommandKind.Trigger });
        }
    }
}
