using Bonsai;
using Bonsai.Harp;
using Harp.StepperDriver;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reactive.Concurrency;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using System.Threading;

namespace CoenRigs.Devices
{
    /// <summary>The lick spout stage's two Harp StepperDriver boards, rig.yml's stepperDriver entries a and b; which axis each motor drives is their wiring (<see cref="LickSpoutWiring"/>).</summary>
    public enum LickSpoutDriver
    {
        /// <summary>StepperDriver-A, rig.yml's stepperDriver entry a.</summary>
        A,
        /// <summary>StepperDriver-B, rig.yml's stepperDriver entry b.</summary>
        B
    }

    /// <summary>The messages that set up and move the stage's drivers, by their wiring.</summary>
    public static class LickSpoutDrivers
    {
        /// <summary>
        /// The setup a driver needs once it is open: interlock open, its axes' motors, their encoders
        /// (Motor0-2 have one; Motor3 none) and their home switches enabled, 0.5 A, 1/8 steps, and each
        /// motor's limit cleared until it is homed (the driver keeps a limit while powered, and a limit
        /// from a run before would stop the homing).
        /// </summary>
        public static IList<HarpMessage> Setup(LickSpoutDriver driver, LickSpoutWiring wiring)
        {
            var motors = wiring.On(driver).Select(pair => pair.Value.Motor).OrderBy(m => m).ToList();
            var all = string.Join(", ", motors.Select(m => "{0}" + m));
            var encoders = string.Join(", ", motors.Where(m => m < 3).Select(m => "Encoder" + m));
            var messages = new List<HarpMessage>
            {
                Named("InterlockEnabled", "Open"),
                Named("EnableDriver", string.Format(all, "Motor"))
            };
            if (encoders.Length > 0)
            {
                messages.Add(Named("EnableEncoders", encoders));
                messages.Add(Named("ResetEncoders", encoders));
            }
            messages.AddRange(new[]
            {
                Named("EncoderMode", "Position"),
                Named("EncoderSamplingRate", "Rate100Hz"),
                Named("AccumulatedStepsSamplingRate", "Rate100Hz"),
                Named("EnableDigitalInputs", string.Format(all, "Input"))
            });
            foreach (var motor in motors)
            {
                messages.Add(Motor(motor, typeof(Motor0MaximumRunCurrent), 0.5f));
                messages.Add(Named("Motor" + motor + "MicrostepResolution", "Microstep8"));
                messages.Add(Motor(motor, typeof(Motor0StepInterval), 280));
                messages.Add(Named("Input" + motor + "OpMode", "StopMotor" + motor + "OnFalling"));
                messages.Add(Motor(motor, typeof(Motor0MaxPosition), 0));
            }
            return messages;
        }

        /// <summary>The absolute moves that take one driver's axes to <paramref name="target"/>.</summary>
        public static IList<HarpMessage> Move(LickSpoutDriver driver, LickSpoutWiring wiring, SpoutPositions target)
        {
            var steps = target.ToArray();
            return wiring.On(driver).Select(pair => Motor(pair.Value.Motor, typeof(Motor0MoveAbsolute), steps[pair.Key])).ToList();
        }

        /// <summary>The steps <paramref name="target"/> puts each of the driver's axes at, in wiring order.</summary>
        static IEnumerable<int> Steps(LickSpoutDriver driver, LickSpoutWiring wiring, SpoutPositions target)
        {
            var steps = target.ToArray();
            return wiring.On(driver).Select(pair => steps[pair.Key]);
        }

        /// <summary>The driver's motors that drive the stage's axes.</summary>
        public static StepperMotors Motors(LickSpoutDriver driver, LickSpoutWiring wiring)
        {
            return wiring.On(driver).Aggregate(default(StepperMotors), (all, pair) => all | (StepperMotors)(1 << pair.Value.Motor));
        }

        /// <summary>
        /// Each target's messages: the driver's motors powered, then, once the driver confirms, moved to the target, then,
        /// once a read of MotorStopped shows them all stopped, unpowered. A holding motor whines at about 24.6 kHz; an
        /// unpowered one holds its place. A driver refuses an absolute move of an unpowered motor and the workflow stops,
        /// and on 7 Dec 2026 a driver sometimes neither answered nor acted on an EnableDriver, so EnableDriver, each
        /// absolute move and DisableDriver are sent one after another, each again every <see cref="ConfirmedCommand.ConfirmInterval"/> until
        /// the driver replies; an unanswered move would leave a spout where it was, its next read showing it stopped. An
        /// EnableDriver or move with no reply within <see cref="ConfirmedCommand.ConfirmLimit"/> fails with a message naming the driver, the
        /// command and the state it leaves (the stop's retract does not run); an unanswered DisableDriver is given up after
        /// it, the motors counted as unpowered (the next target sends EnableDriver first), with a warning and a <see cref="LickSpoutDriverOutput.MotorsLeftPowered"/> event. The driver answers in command order and
        /// only a target whose moves it confirmed reads, so every reply after a confirmation is this target's or later: a
        /// reply to an earlier target's read, however late, cannot end a later move, and a late EnableDriver reply of a
        /// target dropped before its confirmation confirms the next, the driver powered by it.
        /// Reads go every 50 ms. A new target drops the old one's reads and unpowering, and while the motors are powered (an
        /// EnableDriver confirmed, no DisableDriver sent since) it sends no EnableDriver, only its moves: on 8 Dec 2026 a
        /// driver answered nothing from such a second EnableDriver on, sent as the retract came during the move in. After <see cref="MoveLimit"/> the
        /// motors are unpowered anyway, with a warning and a <see cref="LickSpoutDriverOutput.MoveNotStopped"/> event. A target that leaves this driver's motors where the last one put them sends
        /// nothing, so a trial that keeps the spouts in does not power them. With rig.yml's <c>keepPowered: true</c> on the
        /// driver's entry its motors are powered once, at the first move, and never read for stopping or unpowered.
        /// The events are listened to before anything is sent.
        /// </summary>
        public static IObservable<LickSpoutDriverOutput> MoveThenRelease(LickSpoutDriver driver, LickSpoutWiring wiring, IObservable<SpoutPositions> targets, IObservable<HarpMessage> events, IScheduler scheduler)
        {
            var motors = Motors(driver, wiring);
            var keepPowered = wiring.KeepPowered(driver);
            var enable = EnableDriver.FromPayload(MessageType.Write, motors);
            var disable = DisableDriver.FromPayload(MessageType.Write, motors);
            var name = "StepperDriver-" + driver;
            return Observable.Create<LickSpoutDriverOutput>(observer =>
            {
                var replies = new Subject<HarpMessage>();
                var listening = events.Subscribe(replies.OnNext, observer.OnError);
                var stopped = replies
                    .Where(message => message.Address == MotorStopped.Address && message.MessageType == MessageType.Read
                        && !message.Error && (MotorStopped.GetPayload(message).State & motors) == motors)
                    .Take(1);
                Func<SpoutPositions, IObservable<LickSpoutDriverOutput>> reads = target => Observable.Defer(() =>
                {
                    var limitPassed = false;
                    return Observable.Interval(PollInterval, scheduler)
                        .Select(_ => MotorStopped.FromPayload(MessageType.Read, default(MotorStoppedPayload)))
                        .TakeUntil(stopped)
                        .TakeUntil(Observable.Timer(MoveLimit, scheduler).Do(_ => limitPassed = true))
                        .Select(Send)
                        .Concat(Observable.Defer(() => limitPassed
                            ? Warn(LickSpoutDriverOutput.MoveNotStopped, name + " " + Positions(driver, wiring, target), string.Format(
                                "{0}'s motors did not read stopped within {1} s of the move to {2}, so the spouts may not be where the task put them; they are unpowered and the experiment goes on.",
                                name, MoveLimit.TotalSeconds, Positions(driver, wiring, target)))
                            : Observable.Empty<LickSpoutDriverOutput>()));
                });
                Func<string, Func<Exception>> unanswered = command => () => new TimeoutException(string.Format(
                    "{0} did not confirm {1} within {2} s, so the workflow stops without drawing the spouts back: they may be within the mouse's reach and the motors powered. Take the mouse out, then power-cycle {0} (a driver can stop answering while its events keep coming) and check its USB cable.",
                    name, command, ConfirmedCommand.ConfirmLimit.TotalSeconds));
                // A confirmed EnableDriver and no DisableDriver ended since, confirmed, given up or dropped by a new target: each
                // counts the motors unpowered, as a move to motors that did unpower is refused and stops the session (7 of 7 in
                // #46's data), while a second EnableDriver stalled a driver once in 544.
                var powered = false;
                var power = Observable.Defer(() => Volatile.Read(ref powered)
                    ? Observable.Empty<HarpMessage>()
                    : ConfirmedCommand.SendUntilAnswered(enable, replies, ConfirmedCommand.ConfirmLimit, scheduler, unanswered("EnableDriver")).Do(_ => { }, () => Volatile.Write(ref powered, true)));
                var unpower = Observable.Defer(() =>
                {
                    var givenUp = false;
                    return ConfirmedCommand.SendUntilAnswered(disable, replies, ConfirmedCommand.ConfirmLimit, scheduler, () => { givenUp = true; return null; })
                        .Finally(() => Volatile.Write(ref powered, false))
                        .Select(Send)
                        .Concat(Observable.Defer(() => givenUp
                            ? Warn(LickSpoutDriverOutput.MotorsLeftPowered, name, string.Format(
                                "{0} did not confirm DisableDriver within {1} s, so its spout motors may still be powered, whining at about 24.6 kHz into the microphone's recording until its next move; the experiment goes on.",
                                name, ConfirmedCommand.ConfirmLimit.TotalSeconds))
                            : Observable.Empty<LickSpoutDriverOutput>()));
                });
                var moving = targets.DistinctUntilChanged(target => string.Join(",", Steps(driver, wiring, target))).Select(target =>
                    power
                    .Concat(Move(driver, wiring, target).ToObservable(ImmediateScheduler.Instance)
                        .Select(move => ConfirmedCommand.SendUntilAnswered(move, replies, ConfirmedCommand.ConfirmLimit, scheduler, unanswered(string.Format("Motor{0}MoveAbsolute", move.Address - Motor0MoveAbsolute.Address))))
                        .Concat())
                    .Select(Send)
                    .Concat(keepPowered ? Observable.Empty<LickSpoutDriverOutput>() : reads(target).Concat(unpower)))
                    .Switch().Subscribe(observer);
                return new CompositeDisposable(moving, listening, replies);
            });
        }

        static LickSpoutDriverOutput Send(HarpMessage command)
        {
            return new LickSpoutDriverOutput { Command = command };
        }

        // A warning on stderr, as the package's others are written, and its event for the experiment's Events.
        static IObservable<LickSpoutDriverOutput> Warn(string eventName, string detail, string message)
        {
            return Observable.Defer(() =>
            {
                Console.Error.WriteLine("MoveLickSpoutDriver: warning: " + message);
                return Observable.Return(new LickSpoutDriverOutput { Event = eventName, Detail = detail });
            });
        }

        /// <summary>The driver's axes at <paramref name="target"/>, as baseTransverse=1200 radialLeft=300.</summary>
        static string Positions(LickSpoutDriver driver, LickSpoutWiring wiring, SpoutPositions target)
        {
            var steps = target.ToArray();
            return string.Join(" ", wiring.On(driver).Select(pair => SpoutPositions.AxisNames[pair.Key] + "=" + steps[pair.Key].ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }

        static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(50);

        /// <summary>The longest a move is waited for before its motors are unpowered: a full 15000-step travel takes about 5 s.</summary>
        public static readonly TimeSpan MoveLimit = TimeSpan.FromSeconds(30);

        /// <summary>Sets one motor's limit: the driver moves it no further than <paramref name="maxSteps"/> from home.</summary>
        public static HarpMessage SetMaxSteps(int motor, int maxSteps)
        {
            return Motor(motor, typeof(Motor0MaxPosition), maxSteps);
        }

        /// <summary>A relative move of one motor.</summary>
        public static HarpMessage MoveRelative(int motor, int steps)
        {
            return Motor(motor, typeof(Motor0MoveRelative), steps);
        }

        /// <summary>Sets one motor's step count to 0.</summary>
        public static HarpMessage SetZero(int motor)
        {
            return Motor(motor, typeof(Motor0AccumulatedSteps), 0);
        }

        /// <summary>Asks for one motor's step count.</summary>
        public static HarpMessage ReadSteps(int motor)
        {
            return Motor(motor, typeof(Motor0AccumulatedSteps), 0, MessageType.Read);
        }

        /// <summary>Asks for the home switches' state.</summary>
        public static HarpMessage ReadSwitches()
        {
            return DigitalInputState.FromPayload(MessageType.Read, default(DigitalInputStates));
        }

        /// <summary>Whether a switch-state message has motor <paramref name="motor"/>'s input high (away from its home switch).</summary>
        public static bool? AwayFromHome(HarpMessage message, int motor)
        {
            if (message.Address != DigitalInputState.Address || message.Error) return null;
            return ((int)DigitalInputState.GetPayload(message) & (1 << motor)) != 0;
        }

        // Each per-motor register is named Motor<n><Register> with a static FromPayload(MessageType, value).
        static HarpMessage Motor(int motor, Type motor0Register, object value, MessageType type = MessageType.Write)
        {
            var name = motor0Register.FullName.Replace("Motor0", "Motor" + motor);
            var register = motor0Register.Assembly.GetType(name, true);
            var fromPayload = register.GetMethods().Single(m => m.Name == "FromPayload" && m.GetParameters().Length == 2);
            var payload = Convert.ChangeType(value, fromPayload.GetParameters()[1].ParameterType, System.Globalization.CultureInfo.InvariantCulture);
            return (HarpMessage)fromPayload.Invoke(null, new[] { type, payload });
        }

        // A register whose payload is an enum, by the enum's text: "Motor0, Motor1" for flags.
        static HarpMessage Named(string registerName, string payload)
        {
            var register = typeof(DigitalInputState).Assembly.GetType("Harp.StepperDriver." + registerName, true);
            var fromPayload = register.GetMethods().Single(m => m.Name == "FromPayload" && m.GetParameters().Length == 2);
            var type = fromPayload.GetParameters()[1].ParameterType;
            return (HarpMessage)fromPayload.Invoke(null, new[] { MessageType.Write, Enum.Parse(type, payload) });
        }
    }

    /// <summary>
    /// Sets up one lick spout driver once it is open: outputs the setup messages for its commands and completes.
    /// </summary>
    [Combinator]
    [Description("Outputs one lick spout driver's setup messages for its commands when the first input arrives, then completes. Its motors are the ones RigFile's wiring gives the stage's axes.")]
    [WorkflowElementCategory(ElementCategory.Transform)]
    public class SetUpLickSpoutDriver
    {
        /// <summary>Gets or sets the driver.</summary>
        [Description("The driver to set up.")]
        public LickSpoutDriver Driver { get; set; }

        /// <summary>Gets or sets the path of rig.yml, whose stepperDriver wiring names each axis's motor.</summary>
        [Description("The path of rig.yml, whose stepperDriver wiring names each axis's motor.")]
        public string RigFile { get; set; }

        /// <summary>Outputs the setup when the first input arrives.</summary>
        public IObservable<HarpMessage> Process<TSource>(IObservable<TSource> source)
        {
            return source.Take(1).SelectMany(_ => LickSpoutDrivers.Setup(Driver, LickSpoutWiring.FromRigFile(RigFile)));
        }
    }

    /// <summary>One output of <see cref="MoveLickSpoutDriver"/>: a command for the driver, or an event for the experiment's Events.</summary>
    public class LickSpoutDriverOutput
    {
        /// <summary>The event of a DisableDriver the driver did not confirm: its motors may still be powered, whining. Detail the driver.</summary>
        public const string MotorsLeftPowered = "SpoutMotorsLeftPowered";

        /// <summary>The event of a move whose motors did not read stopped within <see cref="LickSpoutDrivers.MoveLimit"/>, then unpowered. Detail the driver and its axes' target steps.</summary>
        public const string MoveNotStopped = "SpoutMoveNotStopped";

        /// <summary>Gets or sets the command to send the driver, or null when the output is an event.</summary>
        public HarpMessage Command { get; set; }

        /// <summary>Gets or sets <see cref="MotorsLeftPowered"/> or <see cref="MoveNotStopped"/>, or null when the output is a command.</summary>
        public string Event { get; set; }

        /// <summary>Gets or sets the event's detail, or null when the output is a command.</summary>
        public string Detail { get; set; }
    }

    /// <summary>Turns each stage target into the absolute moves of one driver's motors, powering them only while they move.</summary>
    [Combinator]
    [Description("Turns each stage target into one driver's absolute moves, for the axes RigFile's wiring puts on it: powers the motors, moves them and, once the driver's events show them stopped, unpowers them, so they do not whine while holding. A new target before then drops the old one's unpowering. Each output is a Command for the driver, or an Event for the experiment's Events: SpoutMotorsLeftPowered when the driver does not confirm the unpowering, SpoutMoveNotStopped when the motors do not read stopped within 30 s, each with a warning.")]
    [WorkflowElementCategory(ElementCategory.Transform)]
    public class MoveLickSpoutDriver
    {
        /// <summary>Gets or sets the driver.</summary>
        [Description("The driver whose motors to move.")]
        public LickSpoutDriver Driver { get; set; }

        /// <summary>Gets or sets the path of rig.yml, whose stepperDriver wiring names each axis's motor.</summary>
        [Description("The path of rig.yml, whose stepperDriver wiring names each axis's motor.")]
        public string RigFile { get; set; }

        /// <summary>Outputs the messages for each target, and the events; the second input is the driver's events.</summary>
        public IObservable<LickSpoutDriverOutput> Process(IObservable<SpoutPositions> source, IObservable<HarpMessage> events)
        {
            return Observable.Defer(() =>
            {
                var wiring = LickSpoutWiring.FromRigFile(RigFile);
                return LickSpoutDrivers.MoveThenRelease(Driver, wiring, source, events, DefaultScheduler.Instance);
            });
        }
    }

    /// <summary>
    /// Homes the motors of a lick spout driver that RigFile's wiring gives the stage's axes, all at
    /// once. The input is the driver's events; the output is the commands to send it. For each motor
    /// it reads the home switch; if the motor is on it, steps away 1000 at a time until it is off;
    /// then drives towards it (the driver stops the motor as the switch closes), sets the step count
    /// to 0, where the wiring gives the motor a maxSteps sets the driver's limit for it, each sent
    /// again until the driver's reply echoes it (<see cref="ConfirmedCommand"/>), reads the count
    /// back, and unpowers it: a lost zero would send the first SpoutsIn past the mouse's position.
    /// Completes once every motor is homed; stops the workflow if one takes longer than
    /// <see cref="TimeoutSeconds"/>, its driver does not confirm, or its count does not read 0.
    /// </summary>
    [Combinator]
    [Description("Homes the driver's axis motors at once: the input is its events, the output the commands to send it. Each steps off its home switch if on it, drives back until the switch stops it, sets its step count to 0 and its limit to its wiring's maxSteps, if any, each sent again until the driver's reply echoes it, reads its count back, and is unpowered. Completes once all are homed; stops the workflow if one takes longer than TimeoutSeconds, its driver does not confirm within 5 s, or its count does not read 0.")]
    [WorkflowElementCategory(ElementCategory.Combinator)]
    public class HomeLickSpoutDriver
    {
        const int StepOff = 1000;
        const int DriveHome = -100000;
        static readonly TimeSpan StepOffInterval = TimeSpan.FromSeconds(0.3);
        static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(0.2);

        /// <summary>Gets or sets the driver.</summary>
        [Description("The driver whose axis motors to home.")]
        public LickSpoutDriver Driver { get; set; }

        /// <summary>Gets or sets the path of rig.yml, whose stepperDriver wiring names each axis's motor and its limit.</summary>
        [Description("The path of rig.yml, whose stepperDriver wiring names each axis's motor and its limit.")]
        public string RigFile { get; set; }

        /// <summary>Gets or sets how long homing may take, in seconds.</summary>
        [Description("How long homing may take, in seconds.")]
        public double TimeoutSeconds { get; set; } = 60;

        /// <summary>Homes the motors.</summary>
        public IObservable<HarpMessage> Process(IObservable<HarpMessage> source)
        {
            return Observable.Defer(() =>
            {
                var motors = LickSpoutWiring.FromRigFile(RigFile).On(Driver).Select(pair => pair.Value).ToList();
                var timeout = TimeSpan.FromSeconds(TimeoutSeconds);
                return source.Publish(events => motors.Select(m => Home(events, Driver, m.Motor, m.MaxSteps, timeout, DefaultScheduler.Instance)).Merge());
            });
        }

        /// <summary>Homes <paramref name="motor"/> from its driver's <paramref name="events"/>, then sets its limit if it has one, both confirmed by the driver, timed on <paramref name="scheduler"/>.</summary>
        public static IObservable<HarpMessage> Home(IObservable<HarpMessage> events, LickSpoutDriver driver, int motor, int? maxSteps, TimeSpan timeout, IScheduler scheduler)
        {
            var homing = events.Publish(shared =>
            {
                var away = shared.Select(message => LickSpoutDrivers.AwayFromHome(message, motor)).Where(state => state.HasValue).Select(state => state.Value);
                var stepOff = away.Take(1).SelectMany(isAway => isAway
                    ? Observable.Empty<HarpMessage>()
                    : Observable.Timer(TimeSpan.Zero, StepOffInterval, scheduler)
                        .Select(_ => LickSpoutDrivers.MoveRelative(motor, StepOff))
                        .TakeUntil(away.Where(isOff => isOff)));
                var unpower = DisableDriver.FromPayload(MessageType.Write, (StepperMotors)(1 << motor));
                Func<HarpMessage, IObservable<HarpMessage>> confirmed = command => ConfirmedCommand.SendUntilAnswered(
                    command, shared.Where(reply => ConfirmedCommand.Echoes(reply, command)), ConfirmedCommand.StartConfirmLimit, scheduler, () => Unconfirmed(driver, command));
                var readSteps = LickSpoutDrivers.ReadSteps(motor);
                var homed = confirmed(LickSpoutDrivers.SetZero(motor))
                    .Concat(maxSteps.HasValue ? confirmed(LickSpoutDrivers.SetMaxSteps(motor, maxSteps.Value)) : Observable.Empty<HarpMessage>())
                    .Concat(ConfirmedCommand.SendUntilAnswered(readSteps, shared.Do(reply => RequireZero(reply, readSteps, driver, motor)), ConfirmedCommand.StartConfirmLimit, scheduler, () => Unconfirmed(driver, readSteps)))
                    .Concat(Observable.Return(unpower));
                var driveHome = Observable.Merge(
                    Observable.Timer(SettleTime, scheduler).Select(_ => LickSpoutDrivers.MoveRelative(motor, DriveHome)),
                    away.Where(isOff => !isOff).Take(1).SelectMany(_ => homed));
                return Observable.Return(LickSpoutDrivers.ReadSwitches()).Concat(stepOff).Concat(driveHome);
            });
            return homing.Timeout(timeout, Observable.Defer(() => Observable.Throw<HarpMessage>(new TimeoutException(string.Format(
                "StepperDriver-{0} Motor{1} was not homed within {2} s: check its home switch and cable. The motor may still be powered.", driver, motor, timeout.TotalSeconds)))), scheduler);
        }

        static Exception Unconfirmed(LickSpoutDriver driver, HarpMessage command)
        {
            return new TimeoutException(string.Format(
                "StepperDriver-{0} did not confirm {1} ({2}) within {3} s of homing, so its spouts' zero and limit are not known and the workflow stops before they move in. Its motors may still be powered: power-cycle StepperDriver-{0} and check its USB cable.",
                driver, Harp.StepperDriver.Device.RegisterMap[command.Address].Name, command.MessageType, ConfirmedCommand.StartConfirmLimit.TotalSeconds));
        }

        static void RequireZero(HarpMessage reply, HarpMessage readSteps, LickSpoutDriver driver, int motor)
        {
            if (reply.Address != readSteps.Address || reply.MessageType != MessageType.Read || reply.Error) return;
            var steps = reply.GetPayloadInt32();
            if (steps != 0) throw new InvalidOperationException(string.Format(
                "StepperDriver-{0} Motor{1} reads {2} steps, not 0, once zeroed on its home switch, so its spout would stop in the wrong place and the workflow stops. Check that its home switch stops the motor, which may still be powered.", driver, motor, steps));
        }
    }
}
