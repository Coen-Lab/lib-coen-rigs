using Bonsai;
using Bonsai.Harp;
using System;
using System.ComponentModel;
using System.Reactive.Linq;

namespace CoenRigs.Devices
{
    /// <summary>
    /// Passes a Harp device's messages on, and names the device in the error that ends them. The serial port's own error
    /// ("A device attached to the system is not functioning", when its cable is pulled) names no board, so a rig with several
    /// left the person to guess.
    /// </summary>
    [Combinator]
    [Description("Passes a Harp device's messages on; an error that ends them stops the workflow as before, its message starting with the device's name, and saying the device was lost mid-run when it had already sent a message.")]
    [WorkflowElementCategory(ElementCategory.Combinator)]
    public class HarpDeviceErrors
    {
        /// <summary>Gets or sets the device's name, for the message.</summary>
        [Description("The device's name, such as BehaviorBoard-Main, for the message.")]
        public string Name { get; set; }

        /// <summary>Each of <paramref name="source"/>; its error, with the device's name.</summary>
        public IObservable<HarpMessage> Process(IObservable<HarpMessage> source)
        {
            return Observable.Defer(() =>
            {
                var sent = false;
                return source.Do(_ => sent = true).Catch<HarpMessage, Exception>(error => Observable.Throw<HarpMessage>(new InvalidOperationException(
                    Name + (sent ? " was lost while the workflow ran (check its USB cable and power, then start again): " : ": ") + error.Message, error)));
            });
        }
    }
}
