using Bonsai.Harp;
using System;
using System.Linq;
using System.Reactive.Concurrency;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Reactive.Subjects;

namespace CoenRigs.Devices
{
    /// <summary>A command for a Harp device sent again until the device replies, as a write can be lost. Only for a command that does no harm sent twice.</summary>
    public static class ConfirmedCommand
    {
        /// <summary>How long a command waits for the device's reply before it is sent again: above the 16 ms USB latency
        /// timer of the rigs' FTDI ports, so a reply that is only held there does not get its command sent twice.</summary>
        public static readonly TimeSpan ConfirmInterval = TimeSpan.FromMilliseconds(25);

        /// <summary>The longest a command waits for the device's reply: a reply normally takes a few ms.</summary>
        public static readonly TimeSpan ConfirmLimit = TimeSpan.FromSeconds(2);

        /// <summary>The longest a command waits as the rig starts, when heartbeats have come up to 1.3 s late: the gap <see cref="HarpDeviceSilence"/> allows by default.</summary>
        public static readonly TimeSpan StartConfirmLimit = TimeSpan.FromSeconds(5);

        /// <summary>
        /// Sends <paramref name="command"/>, again every <see cref="ConfirmInterval"/>, until a reply to it comes, then
        /// completes. With no reply within <paramref name="limit"/>, replies that end included, it fails with
        /// <paramref name="unanswered"/>'s exception, or, if it gives null, completes. The replies are listened to before
        /// the command is sent.
        /// </summary>
        public static IObservable<HarpMessage> SendUntilAnswered(HarpMessage command, IObservable<HarpMessage> replies, TimeSpan limit, IScheduler scheduler, Func<Exception> unanswered)
        {
            return Observable.Create<HarpMessage>(observer =>
            {
                var answered = new AsyncSubject<HarpMessage>();
                var listening = replies
                    .Concat(Observable.Never<HarpMessage>())
                    .Where(message => message.Address == command.Address && message.MessageType == command.MessageType && !message.Error)
                    .Take(1)
                    .Timeout(limit, Observable.Defer(() =>
                    {
                        var error = unanswered();
                        return error == null ? Observable.Empty<HarpMessage>() : Observable.Throw<HarpMessage>(error);
                    }), scheduler)
                    .Subscribe(answered);
                var sending = Observable.Return(command)
                    .Concat(Observable.Interval(ConfirmInterval, scheduler).Select(_ => command))
                    .TakeUntil(answered.Materialize())
                    .Concat(answered.IgnoreElements())
                    .Subscribe(observer);
                return new CompositeDisposable(listening, sending);
            });
        }

        /// <summary>Whether <paramref name="reply"/> carries the value <paramref name="write"/> wrote: a Harp device replies to a write with its register's content.</summary>
        public static bool Echoes(HarpMessage reply, HarpMessage write)
        {
            return reply.Address == write.Address && reply.GetPayload().SequenceEqual(write.GetPayload());
        }
    }
}
