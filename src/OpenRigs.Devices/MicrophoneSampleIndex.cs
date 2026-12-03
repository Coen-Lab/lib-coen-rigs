using System;
using System.ComponentModel;
using System.Reactive.Linq;
using Bonsai;
using Bonsai.Harp;

namespace OpenRigs.Devices
{
    /// <summary>
    /// Each logged microphone buffer's place in the recording, all three counted from the first buffer this sees (the
    /// first logged), so the first row is 0, 0, 0: FirstSampleIndex, the samples logged before it; DroppedSamples and
    /// OverflowEvents, the buffer's losses (MicrophoneBuffer) less the first buffer's. A buffer's first sample is
    /// FirstSampleIndex + DroppedSamples samples after the first logged sample, unless OverflowEvents has risen.
    /// </summary>
    [Combinator]
    [WorkflowElementCategory(ElementCategory.Transform)]
    [Description("Each logged microphone buffer's first sample index and losses, all counted from the first buffer logged.")]
    public class MicrophoneSampleIndex
    {
        /// <summary>The position of each buffer, counted afresh for each subscription.</summary>
        public IObservable<MicrophoneSamplePosition> Process(IObservable<Timestamped<MicrophoneBuffer>> source)
        {
            return Observable.Defer(() =>
            {
                long index = 0, droppedAtFirst = 0, overflowsAtFirst = 0;
                var first = true;
                return source.Select(buffer =>
                {
                    if (first)
                    {
                        droppedAtFirst = buffer.Value.DroppedSamples;
                        overflowsAtFirst = buffer.Value.OverflowEvents;
                        first = false;
                    }
                    var position = new MicrophoneSamplePosition(buffer, index, buffer.Value.DroppedSamples - droppedAtFirst, buffer.Value.OverflowEvents - overflowsAtFirst);
                    index += buffer.Value.Cols;
                    return position;
                });
            });
        }
    }

    /// <summary>A logged microphone buffer and its place in the recording, counted from the first buffer logged.</summary>
    public class MicrophoneSamplePosition
    {
        /// <summary>Makes a buffer's position.</summary>
        public MicrophoneSamplePosition(Timestamped<MicrophoneBuffer> value, long firstSampleIndex, long droppedSamples, long overflowEvents)
        {
            Value = value;
            FirstSampleIndex = firstSampleIndex;
            DroppedSamples = droppedSamples;
            OverflowEvents = overflowEvents;
        }

        /// <summary>The buffer, stamped with the Harp time it arrived.</summary>
        public Timestamped<MicrophoneBuffer> Value { get; }

        /// <summary>The samples logged before this buffer.</summary>
        public long FirstSampleIndex { get; }

        /// <summary>Samples MicrophoneCapture dropped since the first logged buffer, before this one: exact.</summary>
        public long DroppedSamples { get; }

        /// <summary>The device's overflow flags since the first logged buffer, before this one: each an unknown number of samples.</summary>
        public long OverflowEvents { get; }
    }
}
