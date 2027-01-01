using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reactive.Concurrency;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using Bonsai.Harp;
using Harp.StepperDriver;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CoenRigs.Devices.Tests
{
    [TestClass]
    public class LickSpoutStageTests
    {
        static string TempFolder()
        {
            var folder = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
            Directory.CreateDirectory(folder);
            return folder;
        }

        // The rig template's wiring, with {0} added to the left radial motor's line.
        const string Wiring = "stepperDriver:\n" +
            "  a:\n    wiring:\n" +
            "      Motor0: { device: BaseTransverse }\n      Motor1: { device: Radial, side: left{0} }\n      Motor2: { device: Radial, side: right }\n" +
            "      Input0: { device: BaseTransverseHome }\n      Input1: { device: RadialHome, side: left }\n      Input2: { device: RadialHome, side: right }\n" +
            "  b:\n    wiring:\n" +
            "      Motor0: { device: Elevation, side: left }\n      Motor1: { device: Elevation, side: right }\n" +
            "      Input0: { device: ElevationHome, side: left }\n      Input1: { device: ElevationHome, side: right }\n";

        static string RigFile(string folder, string wiring = null)
        {
            var path = Path.Combine(folder, "rig.yml");
            File.WriteAllText(path,
                "rootPath: x\nlickSpoutDefaultPosition:\n  baseTransverse: 10\n  radialLeft: 2000\n  radialRight: 2100\n  elevationLeft: 3000\n  elevationRight: 3100\n" +
                (wiring ?? Wiring.Replace("{0}", "")));
            return path;
        }

        const string Header = "mouse,baseTransverse,radialLeft,radialRight,elevationLeft,elevationRight";

        [TestMethod]
        public void MouseWithNoRowStartsFromRigYmlAndSavesItsOwnRow()
        {
            var folder = TempFolder();
            var list = Path.Combine(folder, "LickSpoutPositions.csv");
            var state = LickSpoutStage.Start(RigFile(folder), list, "M1");
            Assert.AreEqual("10,2000,2100,3000,3100", state.In.ToString());
            Assert.AreEqual(LickSpoutStep.FromDefault, state.StartedFrom);

            Assert.IsNull(state.Step(LickSpoutCommand.LeftUp, 150, 1500), "nudges do not move a stage at home");
            var saved = state.Step(LickSpoutCommand.SaveSpoutPositions, 150, 1500);
            Assert.AreEqual(LickSpoutStep.Saved, saved.Event);
            Assert.AreEqual("M1 baseTransverse=10 radialLeft=2000 radialRight=2100 elevationLeft=3150 elevationRight=3100", saved.Detail);
            Assert.IsNull(saved.Target);
            CollectionAssert.AreEqual(new[] { Header, "M1,10,2000,2100,3150,3100" }, File.ReadAllLines(list));
            var again = LickSpoutStage.Start(RigFile(folder), list, "M1");
            Assert.AreEqual("10,2000,2100,3150,3100", again.In.ToString(), "the row wins over rig.yml");
            Assert.AreEqual(LickSpoutStep.FromList, again.StartedFrom);
        }

        [TestMethod]
        public void SavingReplacesOnlyTheMousesRow()
        {
            var folder = TempFolder();
            var list = Path.Combine(folder, "LickSpoutPositions.csv");
            File.WriteAllText(list, Header + "\nM2,1,2,3,4,5\nM1,9,9,9,9,9\n");
            var state = LickSpoutStage.Start(RigFile(folder), list, "M1");
            Assert.AreEqual("9,9,9,9,9", state.In.ToString());
            state.Apply(LickSpoutCommand.BaseLeft, 1, 1500);
            state.Step(LickSpoutCommand.SaveSpoutPositions, 1, 1500);
            CollectionAssert.AreEqual(new[] { Header, "M1,10,9,9,9,9", "M2,1,2,3,4,5" }, File.ReadAllLines(list));
            Assert.IsFalse(File.Exists(list + ".tmp"), "the temporary file took the list's place");
            LickSpoutStage.Start(RigFile(folder), list, "M3").Step(LickSpoutCommand.SaveSpoutPositions, 1, 1500);
            Assert.AreEqual(4, File.ReadAllLines(list).Length, "a new mouse adds its row");
        }

        [TestMethod]
        public void NoMouseNeitherReadsNorSaves()
        {
            var folder = TempFolder();
            var list = Path.Combine(folder, "LickSpoutPositions.csv");
            File.WriteAllText(list, Header + "\n" + LickSpoutStage.NoMouse + ",1,2,3,4,5\n");
            var state = LickSpoutStage.Start(RigFile(folder), list, LickSpoutStage.NoMouse);
            Assert.AreEqual("10,2000,2100,3000,3100", state.In.ToString());
            Assert.IsNull(state.Step(LickSpoutCommand.SaveSpoutPositions, 150, 1500));
            Assert.AreEqual(2, File.ReadAllLines(list).Length);
        }

        [TestMethod]
        public void PlacementsRetractTheOtherSpout()
        {
            var state = LickSpoutStage.Start(RigFile(TempFolder()), Path.Combine(TempFolder(), "none.csv"), "M1");
            Assert.AreEqual("0,0,0,0,0", state.Apply(LickSpoutCommand.SpoutsHome, 150, 1500).ToString());
            Assert.AreEqual("10,2000,2100,3000,3100", state.Apply(LickSpoutCommand.SpoutsIn, 150, 1500).ToString());
            Assert.AreEqual("10,500,600,1500,1600", state.Apply(LickSpoutCommand.SpoutsOut, 150, 1500).ToString());
            Assert.AreEqual("10,2000,600,3000,1600", state.Apply(LickSpoutCommand.LeftOnly, 150, 1500).ToString());
            Assert.AreEqual("10,500,2100,1500,3100", state.Apply(LickSpoutCommand.RightOnly, 150, 1500).ToString());
        }

        [TestMethod]
        public void OnlyPlacementsHoldThroughInAndOutNudges()
        {
            var state = LickSpoutStage.Start(RigFile(TempFolder()), Path.Combine(TempFolder(), "none.csv"), "M1");
            state.Apply(LickSpoutCommand.LeftOnly, 150, 1500);
            Assert.AreEqual("10,2010,600,3000,1600", state.Apply(LickSpoutCommand.LeftIn, 10, 1500).ToString(), "left in: towards the mouse, the right stays out");
            Assert.AreEqual("10,2010,590,3000,1600", state.Apply(LickSpoutCommand.RightOut, 10, 1500).ToString(), "right out: away from the mouse, still retracted");
            state.Apply(LickSpoutCommand.RightOnly, 150, 1500);
            Assert.AreEqual(LickSpoutCommand.RightOnly, state.Placement);
            Assert.AreEqual("10,510,2090,1500,3100", state.Apply(LickSpoutCommand.RightIn, 0, 1500).ToString());
        }

        [TestMethod]
        public void SpoutsDefaultResetsTheMousesPositionsToRigYmls()
        {
            var folder = TempFolder();
            var list = Path.Combine(folder, "LickSpoutPositions.csv");
            File.WriteAllText(list, Header + "\nM1,10,2000,2100,3150,3100\n");
            var state = LickSpoutStage.Start(RigFile(folder), list, "M1");
            Assert.AreEqual("10,2000,2100,3150,3100", state.Apply(LickSpoutCommand.SpoutsIn, 150, 1500).ToString(), "in: the mouse's own");
            Assert.AreEqual("10,2000,2100,3000,3100", state.Apply(LickSpoutCommand.SpoutsDefault, 150, 1500).ToString(), "default: rig.yml's");
            Assert.AreEqual(LickSpoutCommand.SpoutsIn, state.Placement);
            Assert.AreEqual("M1,10,2000,2100,3150,3100", File.ReadAllLines(list)[1], "the row kept until saved");
            state.Step(LickSpoutCommand.SaveSpoutPositions, 150, 1500);
            Assert.AreEqual("M1,10,2000,2100,3000,3100", File.ReadAllLines(list)[1]);
        }

        [TestMethod]
        public void NudgesMoveTheCurrentPlacement()
        {
            var state = LickSpoutStage.Start(RigFile(TempFolder()), Path.Combine(TempFolder(), "none.csv"), "M1");
            state.Apply(LickSpoutCommand.SpoutsIn, 150, 1500);
            var moves = new[]
            {
                LickSpoutCommand.BaseLeft, LickSpoutCommand.LeftIn, LickSpoutCommand.RightOut,
                LickSpoutCommand.LeftDown, LickSpoutCommand.RightUp
            }.Select(command => state.Apply(command, 10, 1500).ToString()).ToArray();
            CollectionAssert.AreEqual(new[]
            {
                "20,2000,2100,3000,3100", "20,2010,2100,3000,3100", "20,2010,2090,3000,3100",
                "20,2010,2090,2990,3100", "20,2010,2090,2990,3110"
            }, moves);
        }

        [TestMethod]
        public void OperatorStartsWithItsPositionsReadsStepSizeAtEachNudgeAndOutputsSaves()
        {
            var folder = TempFolder();
            var stage = new LickSpoutStage { RigFile = RigFile(folder), PositionsFile = Path.Combine(folder, "LickSpoutPositions.csv"), SubjectId = "M2", StepSize = 5 };
            var steps = stage.Process(new[] { LickSpoutCommand.SpoutsIn, LickSpoutCommand.SaveSpoutPositions, LickSpoutCommand.BaseRight }.ToObservable())
                .Select(t => t.Target != null ? t.Target.ToString() : t.Event).ToList().Wait();
            CollectionAssert.AreEqual(new[] { LickSpoutStep.FromDefault, "10,2000,2100,3000,3100", LickSpoutStep.Saved, "5,2000,2100,3000,3100" }, steps.ToArray());
        }

        [TestMethod]
        public void NoMovesBehavesAsOneInput()
        {
            var folder = TempFolder();
            var commands = new[] { LickSpoutCommand.SpoutsIn, LickSpoutCommand.LeftUp, LickSpoutCommand.SpoutsOut, LickSpoutCommand.BaseRight };
            Func<IObservable<LickSpoutStep>, string[]> run = steps => steps.Select(t => t.Target != null ? t.Target.ToString() : t.Event).ToList().Wait().ToArray();
            var stage = new LickSpoutStage { RigFile = RigFile(folder), PositionsFile = Path.Combine(folder, "none.csv"), SubjectId = "M1", StepSize = 5 };
            CollectionAssert.AreEqual(run(stage.Process(commands.ToObservable())), run(stage.Process(commands.ToObservable(), Observable.Empty<SpoutMove>())));
        }

        [TestMethod]
        public void MovesRetargetThePlacementAndAreLoggedButSavedOnlyBySave()
        {
            var folder = TempFolder();
            var list = Path.Combine(folder, "LickSpoutPositions.csv");
            var stage = new LickSpoutStage { RigFile = RigFile(folder, Wiring.Replace("{0}", ", reversed: true, maxSteps: 2100")), PositionsFile = list, SubjectId = "M1", StepSize = 5 };
            var commands = new Subject<LickSpoutCommand>();
            var moves = new Subject<SpoutMove>();
            var steps = new List<LickSpoutStep>();
            stage.Process(commands, moves).Subscribe(steps.Add);

            moves.OnNext(new SpoutMove { Axis = SpoutAxis.BaseTransverse, Steps = 50 });
            Assert.IsNull(steps.Last().Target, "at home the in position moves, the stage does not");
            Assert.AreEqual("M1 baseTransverse+50 baseTransverse=60 radialLeft=2000 radialRight=2100 elevationLeft=3000 elevationRight=3100", steps.Last().Detail);
            commands.OnNext(LickSpoutCommand.SpoutsOut);
            moves.OnNext(new SpoutMove { Axis = SpoutAxis.BaseTransverse, Steps = -30 });
            Assert.AreEqual(LickSpoutStep.Moved, steps.Last().Event);
            Assert.AreEqual("30,500,600,1500,1600", steps.Last().Target.ToString(), "the current placement, out, re-targeted at once");
            moves.OnNext(new SpoutMove { Axis = SpoutAxis.RadialLeft, Steps = -200 });
            Assert.AreEqual(2100, steps.Last().Positions.RadialLeft, "a reversed axis takes the move the other way, held to its maxSteps");
            Assert.AreEqual("M1 radialLeft-200 baseTransverse=30 radialLeft=2100 radialRight=2100 elevationLeft=3000 elevationRight=3100", steps.Last().Detail);
            commands.OnNext(LickSpoutCommand.LeftUp);
            Assert.IsNull(steps.Last().Event, "a nudge logs nothing");
            Assert.IsFalse(File.Exists(list), "a move is not saved");
            commands.OnNext(LickSpoutCommand.SaveSpoutPositions);
            CollectionAssert.AreEqual(new[] { Header, "M1,30,2100,2100,3005,3100" }, File.ReadAllLines(list));
        }

        [TestMethod]
        public void TheStopDrawsTheSpoutsOutAndDropsEverythingAfterIt()
        {
            var folder = TempFolder();
            var stage = new LickSpoutStage { RigFile = RigFile(folder), PositionsFile = Path.Combine(folder, "none.csv"), SubjectId = "M1" };
            var commands = new Subject<LickSpoutCommand>();
            var moves = new Subject<SpoutMove>();
            var stopping = new Subject<string>();
            var steps = new List<LickSpoutStep>();
            stage.Process(commands, moves, stopping).Subscribe(steps.Add);

            commands.OnNext(LickSpoutCommand.LeftOnly);
            stopping.OnNext("Stopping");
            Assert.AreEqual("10,500,600,1500,1600", steps.Last().Target.ToString(), "both out, from the in positions");
            var count = steps.Count;
            commands.OnNext(LickSpoutCommand.SpoutsIn);
            moves.OnNext(new SpoutMove { Axis = SpoutAxis.BaseTransverse, Steps = 50 });
            stopping.OnNext("Stopping");
            Assert.AreEqual(count, steps.Count, "a command, a move and a second stop after it give nothing");
        }

        [TestMethod]
        public void TheStopAtHomeGivesNothing()
        {
            var folder = TempFolder();
            var stage = new LickSpoutStage { RigFile = RigFile(folder), PositionsFile = Path.Combine(folder, "none.csv"), SubjectId = "M1" };
            var commands = new Subject<LickSpoutCommand>();
            var stopping = new Subject<bool>();
            var steps = new List<LickSpoutStep>();
            stage.Process(commands, Observable.Never<SpoutMove>(), stopping).Subscribe(steps.Add);
            commands.OnNext(LickSpoutCommand.SpoutsIn);
            commands.OnNext(LickSpoutCommand.SpoutsHome);
            var count = steps.Count;
            stopping.OnNext(true);
            commands.OnNext(LickSpoutCommand.SpoutsIn);
            Assert.AreEqual(count, steps.Count, "home is already clear, and nothing moves after the stop");
        }

        // As the piece wires it: the stop is kept (an AsyncSubject), and its gate on Homed is a branch of its own
        // (LickSpoutStage.StopOnceHomed), subscribed before the stage's, so at Homed the stop comes before the SpoutsIn
        // homing sends: it finds the spouts home and drops the SpoutsIn (TheStopAtHomeGivesNothing).
        [TestMethod]
        public void AStopDuringHomingKeepsTheSpoutsHome()
        {
            var folder = TempFolder();
            var stage = new LickSpoutStage { RigFile = RigFile(folder), PositionsFile = Path.Combine(folder, "none.csv"), SubjectId = "M1" };
            var homed = new Subject<bool>();
            var stop = new AsyncSubject<string>();
            stop.OnNext("Stopping");
            stop.OnCompleted();
            var stopOnceHomed = new AsyncSubject<string>();
            homed.Take(1).SelectMany(_ => stop).Subscribe(stopOnceHomed);
            var commands = homed.Take(1).SelectMany(_ => Observable.Return(LickSpoutCommand.SpoutsIn));
            var steps = new List<LickSpoutStep>();
            stage.Process(commands, Observable.Never<SpoutMove>(), stopOnceHomed).Subscribe(steps.Add);
            Assert.AreEqual(1, steps.Count, "nothing but the positions it started from before homing");
            homed.OnNext(true);
            Assert.AreEqual(1, steps.Count, "the spouts stay home: no SpoutsIn, no retract");
        }

        [TestMethod]
        public void AbsoluteMovesSetThePositionIgnoreReversedAndAreLimited()
        {
            var folder = TempFolder();
            var stage = new LickSpoutStage { RigFile = RigFile(folder, Wiring.Replace("{0}", ", reversed: true, maxSteps: 2100")), PositionsFile = Path.Combine(folder, "none.csv"), SubjectId = "M1" };
            var moves = new Subject<SpoutMove>();
            var steps = new List<LickSpoutStep>();
            stage.Process(Observable.Empty<LickSpoutCommand>(), moves).Subscribe(steps.Add);

            moves.OnNext(new SpoutMove { Axis = SpoutAxis.RadialLeft, Position = 500 });
            Assert.AreEqual(500, steps.Last().Positions.RadialLeft, "the raw step count, not flipped on a reversed axis");
            Assert.AreEqual("M1 radialLeft=500 baseTransverse=10 radialLeft=500 radialRight=2100 elevationLeft=3000 elevationRight=3100", steps.Last().Detail);
            moves.OnNext(new SpoutMove { Axis = SpoutAxis.RadialLeft, Position = 5000 });
            Assert.AreEqual(2100, steps.Last().Positions.RadialLeft, "held to the axis limit");
        }

        [DataTestMethod]
        [DataRow(5, 7)]
        [DataRow(0, null)]
        public void MovesSettingBothOrNeitherStepsNorPositionFail(int steps, int? position)
        {
            var folder = TempFolder();
            var stage = new LickSpoutStage { RigFile = RigFile(folder), PositionsFile = Path.Combine(folder, "none.csv"), SubjectId = "M1" };
            var moves = new Subject<SpoutMove>();
            Exception error = null;
            stage.Process(Observable.Empty<LickSpoutCommand>(), moves).Subscribe(_ => { }, e => error = e);
            moves.OnNext(new SpoutMove { Axis = SpoutAxis.BaseTransverse, Steps = steps, Position = position });
            Assert.IsInstanceOfType(error, typeof(InvalidOperationException));
            StringAssert.Contains(error.Message, "baseTransverse");
        }

        [DataTestMethod]
        [DataRow("1,2,3,4,5\n")]
        [DataRow(Header + "\nM1,1,2,3,4\n")]
        [DataRow(Header + "\nM1,1,2,3,4,x\n")]
        [DataRow(Header + "\nM1,1,2,3,4,5\nM1,6,7,8,9,10\n")]
        public void MalformedPositionsListIsRefused(string text)
        {
            var file = Path.Combine(TempFolder(), "LickSpoutPositions.csv");
            File.WriteAllText(file, text);
            var ex = Assert.ThrowsException<InvalidDataException>(() => LickSpoutStage.Start(null, file, "M1"));
            StringAssert.Contains(ex.Message, "spout positions list");
        }

        [TestMethod]
        public void RigYmlWithoutDefaultsIsRefused()
        {
            var folder = TempFolder();
            var rig = Path.Combine(folder, "rig.yml");
            File.WriteAllText(rig, "lickSpoutDefaultPosition:\n  baseTransverse: 1\n");
            var ex = Assert.ThrowsException<InvalidDataException>(() => LickSpoutStage.Start(rig, Path.Combine(folder, "none.csv"), "M1"));
            StringAssert.Contains(ex.Message, "lickSpoutDefaultPosition.radialLeft must be a whole number");
        }

        [TestMethod]
        public void SetupAndMovesAddressEachDriversMotors()
        {
            var wiring = LickSpoutWiring.FromRigFile(RigFile(TempFolder()));
            var setupA = LickSpoutDrivers.Setup(LickSpoutDriver.A, wiring);
            var setupB = LickSpoutDrivers.Setup(LickSpoutDriver.B, wiring);
            Assert.AreEqual(8 + 5 * 3, setupA.Count);
            Assert.AreEqual(8 + 5 * 2, setupB.Count);
            Assert.AreEqual(StepperMotors.Motor0 | StepperMotors.Motor1, EnableDriver.GetPayload(setupB[1]));
            Assert.AreEqual(0.5f, Motor2MaximumRunCurrent.GetPayload(setupA.Single(m => m.Address == Motor2MaximumRunCurrent.Address)));
            Assert.AreEqual(280, (int)Motor1StepInterval.GetPayload(setupB.Single(m => m.Address == Motor1StepInterval.Address)));
            Assert.AreEqual("StopMotor1OnFalling", Input1OpMode.GetPayload(setupB.Single(m => m.Address == Input1OpMode.Address)).ToString());
            Assert.AreEqual(0, Motor2MaxPosition.GetPayload(setupA.Single(m => m.Address == Motor2MaxPosition.Address)), "a limit from a run before is cleared until homing");

            var target = SpoutPositions.FromArray(new[] { 1, 2, 3, 4, 5 });
            var a = LickSpoutDrivers.Move(LickSpoutDriver.A, wiring, target);
            var b = LickSpoutDrivers.Move(LickSpoutDriver.B, wiring, target);
            CollectionAssert.AreEqual(new[] { 1, 2, 3 }, new[] { Motor0MoveAbsolute.GetPayload(a[0]), Motor1MoveAbsolute.GetPayload(a[1]), Motor2MoveAbsolute.GetPayload(a[2]) });
            CollectionAssert.AreEqual(new[] { 4, 5 }, new[] { Motor0MoveAbsolute.GetPayload(b[0]), Motor1MoveAbsolute.GetPayload(b[1]) });
        }

        [TestMethod]
        public void AnAxisMovedToASpareMotorIsDrivenThereAndTheOldMotorIsLeftAlone()
        {
            var moved = Wiring.Replace("{0}", "")
                .Replace("Motor1: { device: Radial, side: left }", "Motor1: { device: Shutter }\n      Motor3: { device: Radial, side: left }")
                .Replace("Input1: { device: RadialHome, side: left }", "Input3: { device: RadialHome, side: left }");
            var wiring = LickSpoutWiring.FromRigFile(RigFile(TempFolder(), moved));
            Assert.AreEqual(3, wiring.Axes[1].Motor);
            var setupA = LickSpoutDrivers.Setup(LickSpoutDriver.A, wiring);
            Assert.AreEqual(StepperMotors.Motor0 | StepperMotors.Motor2 | StepperMotors.Motor3, EnableDriver.GetPayload(setupA[1]));
            Assert.AreEqual(QuadratureEncoders.Encoder0 | QuadratureEncoders.Encoder2, EnableEncoders.GetPayload(setupA[2]), "Motor3 has no encoder");
            Assert.IsFalse(setupA.Any(m => m.Address == Motor1MaximumRunCurrent.Address), "the shutter's motor is not the stage's");
            var a = LickSpoutDrivers.Move(LickSpoutDriver.A, wiring, SpoutPositions.FromArray(new[] { 1, 2, 3, 4, 5 }));
            Assert.AreEqual(2, Motor3MoveAbsolute.GetPayload(a.Single(m => m.Address == Motor3MoveAbsolute.Address)));
            Assert.IsFalse(a.Any(m => m.Address == Motor1MoveAbsolute.Address));
        }

        [DataTestMethod]
        [DataRow("Motor2: { device: Radial, side: right }", "Motor2: { device: Radial, side: left }", "both drive the radialLeft axis")]
        [DataRow("Motor2: { device: Radial, side: right }", "Motor2: { device: Shutter }", "no stepperDriver motor is wired to radialRight ({ device: Radial, side: right })")]
        [DataRow("Input2: { device: RadialHome, side: right }", "Input2: { device: RadialHome, side: left }", "stepperDriver.a.wiring.Motor2 drives the radialRight axis, so its home switch must be Input2: { device: RadialHome, side: right }")]
        [DataRow("side: right }\n      Input0", "side: right, maxSteps: 0 }\n      Input0", "stepperDriver.a.wiring.Motor2.maxSteps must be a whole number of steps, 1 or more")]
        public void WiringThatDoesNotGiveEachAxisOneMotorIsRefused(string line, string wrong, string message)
        {
            var text = Wiring.Replace("{0}", "");
            Assert.IsTrue(text.Contains(line), line);
            var rig = RigFile(TempFolder(), text.Replace(line, wrong));
            var ex = Assert.ThrowsException<InvalidDataException>(() => LickSpoutWiring.FromRigFile(rig));
            StringAssert.Contains(ex.Message, message);
        }

        [TestMethod]
        public void NoWiringIsRefusedNamingTheEntry()
        {
            var ex = Assert.ThrowsException<InvalidDataException>(() => LickSpoutWiring.FromRigFile(RigFile(TempFolder(), "stepperDriver:\n  a: {}\n")));
            StringAssert.Contains(ex.Message, "stepperDriver.a has no wiring");
        }

        [TestMethod]
        public void PositionsAreHeldToTheAxisLimit()
        {
            var folder = TempFolder();
            var list = Path.Combine(folder, "LickSpoutPositions.csv");
            File.WriteAllText(list, Header + "\nM1,10,9500,2100,3000,3100\n");
            var state = LickSpoutStage.Start(RigFile(folder, Wiring.Replace("{0}", ", maxSteps: 9000")), list, "M1");
            Assert.AreEqual("10,9000,2100,3000,3100", state.In.ToString(), "a saved position past the limit starts at it");
            state.Apply(LickSpoutCommand.SpoutsIn, 150, 1500);
            Assert.AreEqual(9000, state.Apply(LickSpoutCommand.LeftIn, 150, 1500).RadialLeft, "a nudge stops at the limit");
            Assert.AreEqual(8850, state.Apply(LickSpoutCommand.LeftOut, 150, 1500).RadialLeft);
            Assert.AreEqual(9100, state.Apply(LickSpoutCommand.RightIn, 7000, 1500).RadialRight, "an axis with no maxSteps has no limit");
        }

        [TestMethod]
        public void AReversedAxisNudgesTheOtherWay()
        {
            var folder = TempFolder();
            var state = LickSpoutStage.Start(RigFile(folder, Wiring.Replace("{0}", ", reversed: true")), Path.Combine(folder, "LickSpoutPositions.csv"), "M1");
            state.Apply(LickSpoutCommand.SpoutsIn, 150, 1500);
            Assert.AreEqual(1850, state.Apply(LickSpoutCommand.LeftIn, 150, 1500).RadialLeft, "In takes steps off a reversed axis");
            Assert.AreEqual(2000, state.Apply(LickSpoutCommand.LeftOut, 150, 1500).RadialLeft);
            Assert.AreEqual(2250, state.Apply(LickSpoutCommand.RightIn, 150, 1500).RadialRight, "the others are as wired");
            var wrong = RigFile(TempFolder(), Wiring.Replace("{0}", ", reversed: y"));
            StringAssert.Contains(Assert.ThrowsException<InvalidDataException>(() => LickSpoutWiring.FromRigFile(wrong)).Message, "Motor1.reversed must be true or false");
        }

        static HarpMessage Switches(params int[] away)
        {
            return DigitalInputState.FromPayload(MessageType.Event, (DigitalInputStates)away.Sum(m => 1 << m));
        }

        // What a homing sends from the home switch on, each command answered as the driver does (a reply carries its
        // register's content) unless answer gives null, a command lost.
        sealed class Homer
        {
            public readonly HistoricalScheduler Scheduler = new HistoricalScheduler();
            public readonly List<HarpMessage> Sent = new List<HarpMessage>();
            public bool Completed;
            public Exception Error;

            public Homer(int? maxSteps, Func<HarpMessage, HarpMessage> answer)
            {
                var events = new Subject<HarpMessage>();
                HomeLickSpoutDriver.Home(events, LickSpoutDriver.A, 1, maxSteps, TimeSpan.FromSeconds(60), Scheduler).Subscribe(Sent.Add, e => Error = e, () => Completed = true);
                events.OnNext(Switches(1));
                Scheduler.AdvanceBy(TimeSpan.FromSeconds(1));
                Sent.Clear();
                events.OnNext(Switches());
                for (var i = 0; i < 1000 && !Completed && Error == null; i++)
                {
                    var sent = Sent.Count;
                    var reply = answer(Sent[sent - 1]);
                    if (reply != null) events.OnNext(reply);
                    if (Sent.Count == sent && !Completed && Error == null) Scheduler.AdvanceBy(ConfirmedCommand.ConfirmInterval);
                }
            }

            public int[] Addresses { get { return Sent.Select(m => m.Address).ToArray(); } }
        }

        [TestMethod]
        public void HomingSendsEachConfirmedCommandOnceAndReadsTheZeroBackBeforeUnpowering()
        {
            var homer = new Homer(9000, command => command);
            CollectionAssert.AreEqual(new[] { Motor1AccumulatedSteps.Address, Motor1MaxPosition.Address, Motor1AccumulatedSteps.Address, DisableDriver.Address }, homer.Addresses);
            CollectionAssert.AreEqual(new[] { MessageType.Write, MessageType.Write, MessageType.Read, MessageType.Write }, homer.Sent.Select(m => m.MessageType).ToArray());
            Assert.AreEqual(9000, Motor1MaxPosition.GetPayload(homer.Sent[1]));
            Assert.IsTrue(homer.Completed);
        }

        [DataTestMethod]
        [DataRow("Motor1AccumulatedSteps", MessageType.Write)]
        [DataRow("Motor1MaxPosition", MessageType.Write)]
        [DataRow("Motor1AccumulatedSteps", MessageType.Read)]
        public void AHomingCommandLostOnceIsSentAgainAndLostEveryTimeStops(string register, MessageType type)
        {
            Func<HarpMessage, bool> isIt = m => Harp.StepperDriver.Device.RegisterMap[m.Address].Name == register && m.MessageType == type;
            var lost = false;
            var once = new Homer(9000, command => { if (isIt(command) && !lost) { lost = true; return null; } return command; });
            Assert.AreEqual(2, once.Sent.Count(isIt), "sent again");
            Assert.AreEqual(5, once.Sent.Count, "and nothing else is");
            Assert.IsTrue(once.Completed);

            var never = new Homer(9000, command => isIt(command) ? null : command);
            Assert.IsInstanceOfType(never.Error, typeof(TimeoutException));
            StringAssert.Contains(never.Error.Message, "StepperDriver-A did not confirm " + register + " (" + type + ") within 5 s");
            StringAssert.Contains(never.Error.Message, "motors may still be powered");
            Assert.IsTrue(isIt(never.Sent.Last()), "nothing follows it");
            Assert.IsFalse(never.Completed);
        }

        [TestMethod]
        public void AReplyWithAnotherLimitIsNoConfirmation()
        {
            var homer = new Homer(9000, command => command.Address == Motor1MaxPosition.Address ? Motor1MaxPosition.FromPayload(MessageType.Write, 0) : command);
            StringAssert.Contains(homer.Error.Message, "did not confirm Motor1MaxPosition");
        }

        [TestMethod]
        public void ACountThatDoesNotReadZeroStops()
        {
            var homer = new Homer(null, command => command.MessageType == MessageType.Read ? Motor1AccumulatedSteps.FromPayload(MessageType.Read, -412) : command);
            StringAssert.Contains(homer.Error.Message, "StepperDriver-A Motor1 reads -412 steps, not 0");
            Assert.IsFalse(homer.Completed);
        }

        [TestMethod]
        public void HomingStepsOffTheSwitchThenDrivesBackAndZeroes()
        {
            var scheduler = new HistoricalScheduler();
            var events = new Subject<HarpMessage>();
            var sent = new List<HarpMessage>();
            var completed = false;
            HomeLickSpoutDriver.Home(events, LickSpoutDriver.A, 1, null, TimeSpan.FromSeconds(60), scheduler)
                .Subscribe(sent.Add, () => completed = true);

            Assert.AreEqual(DigitalInputState.Address, sent.Single().Address, "first it reads the switches");
            events.OnNext(Switches());                       // Motor1 on its switch
            scheduler.AdvanceBy(TimeSpan.FromSeconds(0.65)); // three steps off
            Assert.AreEqual(3, sent.Skip(1).Count(m => m.Address == Motor1MoveRelative.Address && Motor1MoveRelative.GetPayload(m) == 1000));
            events.OnNext(Switches(1));                      // off it
            scheduler.AdvanceBy(TimeSpan.FromSeconds(1));
            Assert.AreEqual(-100000, Motor1MoveRelative.GetPayload(sent.Last()));
            Assert.IsFalse(completed);
            events.OnNext(Switches(0, 1));                   // another motor's switch: not ours
            events.OnNext(Switches(0));                      // the driver stopped it on its switch
            Assert.AreEqual(0, Motor1AccumulatedSteps.GetPayload(sent.Last()));
            Assert.IsFalse(completed, "not homed until the driver confirms the zero");
            events.OnNext(sent.Last());
            Assert.AreEqual(MessageType.Read, sent.Last().MessageType, "no limit to set, so the count is read back");
            events.OnNext(sent.Last());
            Assert.AreEqual(StepperMotors.Motor1, DisableDriver.GetPayload(sent.Last()), "a homed motor is unpowered");
            Assert.IsTrue(completed);
        }

        [TestMethod]
        public void HomingAMotorAlreadyOffItsSwitchDrivesStraightBack()
        {
            var scheduler = new HistoricalScheduler();
            var events = new Subject<HarpMessage>();
            var sent = new List<HarpMessage>();
            HomeLickSpoutDriver.Home(events, LickSpoutDriver.B, 0, null, TimeSpan.FromSeconds(60), scheduler).Subscribe(sent.Add);
            events.OnNext(Switches(0));
            scheduler.AdvanceBy(TimeSpan.FromSeconds(1));
            Assert.AreEqual(2, sent.Count);
            Assert.AreEqual(-100000, Motor0MoveRelative.GetPayload(sent[1]));
        }

        [TestMethod]
        public void HomingSetsTheLimitOnlyOnceTheMotorIsZeroed()
        {
            var scheduler = new HistoricalScheduler();
            var events = new Subject<HarpMessage>();
            var sent = new List<HarpMessage>();
            var completed = false;
            HomeLickSpoutDriver.Home(events, LickSpoutDriver.A, 1, 9000, TimeSpan.FromSeconds(60), scheduler).Subscribe(sent.Add, () => completed = true);
            events.OnNext(Switches(1));
            scheduler.AdvanceBy(TimeSpan.FromSeconds(1));
            Assert.IsFalse(sent.Any(m => m.Address == Motor1MaxPosition.Address), "no limit while it drives home");
            events.OnNext(Switches());
            Assert.AreEqual(Motor1AccumulatedSteps.Address, sent.Last().Address);
            Assert.IsFalse(sent.Any(m => m.Address == Motor1MaxPosition.Address), "no limit until the driver confirms the zero");
            events.OnNext(sent.Last());
            Assert.AreEqual(9000, Motor1MaxPosition.GetPayload(sent.Last()));
            Assert.IsFalse(completed);
        }

        static HarpMessage Stopped(StepperMotors state)
        {
            return MotorStopped.FromPayload(MessageType.Read, new MotorStoppedPayload(state, default(StepperMotors)));
        }

        static HarpMessage Powered(StepperMotors motors)
        {
            return EnableDriver.FromPayload(MessageType.Write, motors);
        }

        static HarpMessage Unpowered(StepperMotors motors)
        {
            return DisableDriver.FromPayload(MessageType.Write, motors);
        }

        const StepperMotors DriverA = StepperMotors.Motor0 | StepperMotors.Motor1 | StepperMotors.Motor2;

        // A driver's moves as sent, with the scheduler and its events in the test's hands.
        sealed class Mover
        {
            public readonly HistoricalScheduler Scheduler = new HistoricalScheduler();
            public readonly Subject<SpoutPositions> Targets = new Subject<SpoutPositions>();
            public readonly Subject<HarpMessage> Events = new Subject<HarpMessage>();
            public readonly List<HarpMessage> Sent = new List<HarpMessage>();
            public readonly List<string> Rows = new List<string>();   // Event,Detail for the experiment's Events
            public bool Completed;
            public Exception Error;

            public Mover(LickSpoutDriver driver, string rigFile)
            {
                LickSpoutDrivers.MoveThenRelease(driver, LickSpoutWiring.FromRigFile(rigFile), Targets, Events, Scheduler)
                    .Subscribe(output =>
                    {
                        if (output.Command != null) Sent.Add(output.Command);
                        else Rows.Add(output.Event + "," + output.Detail);
                    }, e => Error = e, () => Completed = true);
            }

            public int Count(int address, MessageType type) { return Sent.Count(m => m.Address == address && m.MessageType == type); }

            // The driver's reply to each absolute move as it goes out: the next is sent only once the last is answered.
            public void AnswerMoves()
            {
                var answered = 0;
                while (Sent.Count > answered && IsMove(Sent.Last()))
                {
                    answered = Sent.Count;
                    Events.OnNext(Sent.Last());
                }
            }
        }

        static bool IsMove(HarpMessage message)
        {
            return message.MessageType == MessageType.Write && message.Address >= Motor0MoveAbsolute.Address && message.Address <= Motor0MoveAbsolute.Address + 3;
        }

        static SpoutPositions Target(int a, int b) { return SpoutPositions.FromArray(new[] { a, a, a, b, b }); }

        [TestMethod]
        public void AMoveIsPoweredMovedOnceConfirmedThenUnpoweredOnceAReadShowsEveryMotorStopped()
        {
            var rig = RigFile(TempFolder());
            Assert.AreEqual(DriverA, LickSpoutDrivers.Motors(LickSpoutDriver.A, LickSpoutWiring.FromRigFile(rig)));
            var mover = new Mover(LickSpoutDriver.A, rig);
            mover.Events.OnNext(Powered(DriverA));               // Setup's reply, before any target: not this move's
            mover.Targets.OnNext(SpoutPositions.FromArray(new[] { 1, 2, 3, 4, 5 }));

            CollectionAssert.AreEqual(new[] { EnableDriver.Address }, mover.Sent.Select(m => m.Address).ToArray(), "nothing moves before the driver confirms");
            Assert.AreEqual(DriverA, EnableDriver.GetPayload(mover.Sent[0]));
            mover.Events.OnNext(Stopped(DriverA));               // a reply from before this move: not counted
            mover.Events.OnNext(Powered(DriverA));               // this move's EnableDriver reply
            CollectionAssert.AreEqual(new[] { EnableDriver.Address, Motor0MoveAbsolute.Address }, mover.Sent.Select(m => m.Address).ToArray(), "each move waits for the last one's reply");
            mover.AnswerMoves();
            CollectionAssert.AreEqual(new[] { EnableDriver.Address, Motor0MoveAbsolute.Address, Motor1MoveAbsolute.Address, Motor2MoveAbsolute.Address }, mover.Sent.Select(m => m.Address).ToArray());
            mover.Scheduler.AdvanceBy(TimeSpan.FromMilliseconds(120));
            Assert.AreEqual(2, mover.Count(MotorStopped.Address, MessageType.Read), "it reads MotorStopped every 50 ms");
            Assert.AreEqual(1, mover.Count(EnableDriver.Address, MessageType.Write), "a confirmed EnableDriver is not sent again");
            mover.Events.OnNext(Stopped(StepperMotors.Motor0 | StepperMotors.Motor3)); // two of its motors still moving
            Assert.AreEqual(0, mover.Count(DisableDriver.Address, MessageType.Write));
            mover.Events.OnNext(Stopped(DriverA));
            Assert.AreEqual(DriverA, DisableDriver.GetPayload(mover.Sent.Last()));
            mover.Events.OnNext(Unpowered(DriverA));
            mover.Scheduler.AdvanceBy(TimeSpan.FromSeconds(1));
            Assert.AreEqual(1, mover.Count(DisableDriver.Address, MessageType.Write), "no reads or unpowering after it");
            Assert.AreEqual(2, mover.Count(MotorStopped.Address, MessageType.Read));
            Assert.AreEqual(0, mover.Rows.Count, "a move that stops and is unpowered writes no event");
            mover.Targets.OnCompleted();
            Assert.IsTrue(mover.Completed);
        }

        [TestMethod]
        public void AnUnansweredEnableDriverOrMoveIsSentAgainAndNothingFollowsUntilItIsAnswered()
        {
            var mover = new Mover(LickSpoutDriver.A, RigFile(TempFolder()));
            mover.Targets.OnNext(Target(1, 0));
            mover.Scheduler.AdvanceBy(TimeSpan.FromTicks(ConfirmedCommand.ConfirmInterval.Ticks * 5 / 2));   // the driver neither answers nor powers the motors
            Assert.AreEqual(3, mover.Count(EnableDriver.Address, MessageType.Write), "sent again every ConfirmInterval");
            Assert.AreEqual(3, mover.Sent.Count, "no move goes to an unpowered driver");
            mover.Events.OnNext(Powered(DriverA));
            mover.Scheduler.AdvanceBy(TimeSpan.FromTicks(ConfirmedCommand.ConfirmInterval.Ticks * 5 / 2));   // the driver drops Motor0's move
            Assert.AreEqual(3, mover.Count(EnableDriver.Address, MessageType.Write), "not sent again once answered");
            Assert.AreEqual(3, mover.Count(Motor0MoveAbsolute.Address, MessageType.Write), "a move is sent again every ConfirmInterval");
            Assert.AreEqual(0, mover.Count(Motor1MoveAbsolute.Address, MessageType.Write) + mover.Count(MotorStopped.Address, MessageType.Read), "no other move or read until it is answered");
            mover.AnswerMoves();
            Assert.AreEqual(Motor2MoveAbsolute.Address, mover.Sent.Last().Address);
            Assert.IsNull(mover.Error);
            mover.Scheduler.AdvanceBy(TimeSpan.FromMilliseconds(60));
            mover.Events.OnNext(Stopped(DriverA));
            mover.Events.OnNext(Unpowered(DriverA));

            mover.Targets.OnNext(Target(2, 0));
            mover.Scheduler.AdvanceBy(ConfirmedCommand.ConfirmLimit);   // a driver that never answers
            Assert.AreEqual("StepperDriver-A did not confirm EnableDriver within 2 s, so the workflow stops without drawing the spouts back: they may be within the mouse's reach and the motors powered. Take the mouse out, then power-cycle StepperDriver-A (a driver can stop answering while its events keep coming) and check its USB cable.",
                mover.Error.Message, "the state it leaves and the step that failed");
            Assert.AreEqual(3, mover.Count(Motor0MoveAbsolute.Address, MessageType.Write), "the unconfirmed target never moved");

            var dropped = new Mover(LickSpoutDriver.A, RigFile(TempFolder()));
            dropped.Targets.OnNext(Target(1, 0));
            dropped.Events.OnNext(Powered(DriverA));
            dropped.Scheduler.AdvanceBy(ConfirmedCommand.ConfirmLimit);  // Motor0's move never answered
            StringAssert.Contains(dropped.Error.Message, "StepperDriver-A did not confirm Motor0MoveAbsolute within 2 s");
        }

        [TestMethod]
        public void AnUnansweredDisableDriverIsSentAgainThenGivenUp()
        {
            var mover = new Mover(LickSpoutDriver.A, RigFile(TempFolder()));
            mover.Targets.OnNext(Target(1, 0));
            mover.Events.OnNext(Powered(DriverA));
            mover.AnswerMoves();
            mover.Scheduler.AdvanceBy(TimeSpan.FromMilliseconds(60));
            mover.Events.OnNext(Stopped(DriverA));
            mover.Scheduler.AdvanceBy(TimeSpan.FromTicks(ConfirmedCommand.ConfirmInterval.Ticks * 5 / 2));
            Assert.AreEqual(3, mover.Count(DisableDriver.Address, MessageType.Write), "sent again every ConfirmInterval");
            Assert.AreEqual(0, mover.Rows.Count, "nothing said while it is still sent");
            mover.Scheduler.AdvanceBy(ConfirmedCommand.ConfirmLimit);
            var given = mover.Count(DisableDriver.Address, MessageType.Write);
            mover.Scheduler.AdvanceBy(TimeSpan.FromSeconds(5));
            Assert.AreEqual(given, mover.Count(DisableDriver.Address, MessageType.Write), "given up after the limit");
            Assert.IsNull(mover.Error, "motors left powered do not stop the workflow");
            CollectionAssert.AreEqual(new[] { "SpoutMotorsLeftPowered,StepperDriver-A" }, mover.Rows, "an Events row says the motors may be powered");
            var sent = mover.Sent.Count;
            mover.Targets.OnNext(Target(2, 0));
            Assert.AreEqual(EnableDriver.Address, mover.Sent[sent].Address, "counted as unpowered: EnableDriver first");
            Assert.AreEqual(sent + 1, mover.Sent.Count, "no move before it is confirmed");

            var dropped = new Mover(LickSpoutDriver.A, RigFile(TempFolder()));
            dropped.Targets.OnNext(Target(1, 0));
            dropped.Events.OnNext(Powered(DriverA));
            dropped.AnswerMoves();
            dropped.Scheduler.AdvanceBy(TimeSpan.FromMilliseconds(60));
            dropped.Events.OnNext(Stopped(DriverA));
            Assert.AreEqual(DisableDriver.Address, dropped.Sent.Last().Address);
            dropped.Targets.OnNext(Target(2, 0));                       // before the DisableDriver is answered: the driver may act on it
            Assert.AreEqual(EnableDriver.Address, dropped.Sent.Last().Address, "a dropped DisableDriver counts as unpowered");
            Assert.AreEqual(0, dropped.Rows.Count);
        }

        [TestMethod]
        public void ALateReplyToTheLastTargetsReadCannotEndTheNextMove()
        {
            const StepperMotors driverB = StepperMotors.Motor0 | StepperMotors.Motor1;
            var mover = new Mover(LickSpoutDriver.B, RigFile(TempFolder()));
            mover.Targets.OnNext(Target(0, 5));
            mover.Events.OnNext(Powered(driverB));                     // the first target's EnableDriver reply
            mover.AnswerMoves();
            mover.Scheduler.AdvanceBy(TimeSpan.FromMilliseconds(60)); // its first read goes out, no reply yet
            mover.Targets.OnNext(Target(0, 40));                       // a nudge before the driver answers it
            mover.Events.OnNext(Stopped(driverB));                     // the reply to the first target's read
            Assert.AreEqual(0, mover.Count(DisableDriver.Address, MessageType.Write), "the second move is not cut short");

            Assert.AreEqual(1, mover.Count(EnableDriver.Address, MessageType.Write), "the motors are still powered");
            mover.AnswerMoves();
            CollectionAssert.AreEqual(new[] { 40, 40 }, new[] { Motor0MoveAbsolute.GetPayload(mover.Sent[mover.Sent.Count - 2]), Motor1MoveAbsolute.GetPayload(mover.Sent.Last()) });
            mover.Scheduler.AdvanceBy(TimeSpan.FromMilliseconds(60));
            mover.Events.OnNext(Stopped(driverB));
            Assert.AreEqual(driverB, DisableDriver.GetPayload(mover.Sent.Last()));
            mover.Events.OnNext(Unpowered(driverB));
            mover.Scheduler.AdvanceBy(LickSpoutDrivers.MoveLimit);
            Assert.AreEqual(1, mover.Count(DisableDriver.Address, MessageType.Write), "the first target's unpowering never comes");
        }

        [TestMethod]
        public void ATargetWhileTheMotorsArePoweredSendsOnlyItsMoves()
        {
            var mover = new Mover(LickSpoutDriver.A, RigFile(TempFolder()));
            mover.Targets.OnNext(Target(1, 0));
            mover.Targets.OnNext(Target(2, 0));                        // before the first EnableDriver is answered
            Assert.AreEqual(2, mover.Count(EnableDriver.Address, MessageType.Write), "unconfirmed power is sent again");
            mover.Events.OnNext(Powered(DriverA));
            mover.AnswerMoves();
            mover.Scheduler.AdvanceBy(TimeSpan.FromMilliseconds(60));  // moving in, reads going out
            var sent = mover.Sent.Count;
            mover.Targets.OnNext(Target(3, 0));                        // the retract during the move in
            Assert.AreEqual(Motor0MoveAbsolute.Address, mover.Sent[sent].Address, "straight to its moves");
            mover.AnswerMoves();
            Assert.AreEqual(2, mover.Count(EnableDriver.Address, MessageType.Write));
            mover.Scheduler.AdvanceBy(TimeSpan.FromMilliseconds(60));
            mover.Events.OnNext(Stopped(DriverA));
            Assert.AreEqual(DisableDriver.Address, mover.Sent.Last().Address);
            mover.Events.OnNext(Unpowered(DriverA));
            mover.Targets.OnNext(Target(4, 0));
            Assert.AreEqual(EnableDriver.Address, mover.Sent.Last().Address, "powered again after the DisableDriver");
            Assert.IsNull(mover.Error);
        }

        [TestMethod]
        public void KeepPoweredPowersOnceAndNeverUnpowers()
        {
            var rig = RigFile(TempFolder(), Wiring.Replace("{0}", "").Replace("  a:\n", "  a:\n    keepPowered: true\n"));
            Assert.IsTrue(LickSpoutWiring.FromRigFile(rig).KeepPowered(LickSpoutDriver.A));
            Assert.IsFalse(LickSpoutWiring.FromRigFile(rig).KeepPowered(LickSpoutDriver.B));
            var mover = new Mover(LickSpoutDriver.A, rig);
            mover.Targets.OnNext(Target(1, 0));
            mover.Events.OnNext(Powered(DriverA));
            mover.AnswerMoves();
            mover.Targets.OnNext(Target(2, 0));
            mover.AnswerMoves();
            mover.Scheduler.AdvanceBy(LickSpoutDrivers.MoveLimit + TimeSpan.FromSeconds(1));
            Assert.AreEqual(1, mover.Count(EnableDriver.Address, MessageType.Write));
            Assert.AreEqual(2, mover.Count(Motor0MoveAbsolute.Address, MessageType.Write));
            Assert.AreEqual(0, mover.Count(MotorStopped.Address, MessageType.Read) + mover.Count(DisableDriver.Address, MessageType.Write), "no reads, never unpowered");
            Assert.IsNull(mover.Error);

            // As the rig check (PyYAML's safe_load against the schema's boolean): an unquoted YAML 1.1 boolean, or null for left out.
            foreach (var text in new[] { "yes", "On", "TRUE" })
            {
                Assert.IsTrue(LickSpoutWiring.FromRigFile(RigFile(TempFolder(), Wiring.Replace("{0}", "").Replace("  b:\n", "  b:\n    keepPowered: " + text + "\n"))).KeepPowered(LickSpoutDriver.B), text);
            }
            foreach (var text in new[] { "no", "OFF", "", "~" })
            {
                Assert.IsFalse(LickSpoutWiring.FromRigFile(RigFile(TempFolder(), Wiring.Replace("{0}", "").Replace("  b:\n", "  b:\n    keepPowered: " + text + "\n"))).KeepPowered(LickSpoutDriver.B), text);
            }
            foreach (var text in new[] { "yes please", "y", "yEs", "\"true\"", "1" })
            {
                var wrong = Wiring.Replace("{0}", "").Replace("  b:\n", "  b:\n    keepPowered: " + text + "\n");
                StringAssert.Contains(Assert.ThrowsException<InvalidDataException>(() => LickSpoutWiring.FromRigFile(RigFile(TempFolder(), wrong))).Message,
                    "stepperDriver.b.keepPowered must be true or false");
            }
        }

        [TestMethod]
        public void ATargetThatLeavesTheDriversMotorsWhereTheyAreSendsNothing()
        {
            var mover = new Mover(LickSpoutDriver.A, RigFile(TempFolder()));
            mover.Targets.OnNext(Target(1, 5));
            mover.Events.OnNext(Powered(DriverA));
            mover.AnswerMoves();
            var sent = mover.Sent.Count;
            mover.Targets.OnNext(Target(1, 7));                        // only driver B's axes change
            Assert.AreEqual(sent, mover.Sent.Count, "driver A is neither powered nor moved");
            mover.Scheduler.AdvanceBy(TimeSpan.FromMilliseconds(60));
            mover.Events.OnNext(Stopped(DriverA));
            Assert.AreEqual(DriverA, DisableDriver.GetPayload(mover.Sent.Last()), "the first move is still unpowered");
            mover.Events.OnNext(Unpowered(DriverA));
            mover.Targets.OnNext(Target(2, 7));
            Assert.AreEqual(EnableDriver.Address, mover.Sent.Last().Address, "a changed target moves again");
        }

        [TestMethod]
        public void AMoveThatNeverStopsIsUnpoweredAfterTheLimitFromItsOwnTarget()
        {
            var mover = new Mover(LickSpoutDriver.A, RigFile(TempFolder()));
            mover.Targets.OnNext(Target(1, 0));
            mover.Events.OnNext(Powered(DriverA));
            mover.AnswerMoves();
            mover.Scheduler.AdvanceBy(LickSpoutDrivers.MoveLimit - TimeSpan.FromSeconds(1));
            mover.Targets.OnNext(Target(2, 0));
            mover.AnswerMoves();
            mover.Scheduler.AdvanceBy(TimeSpan.FromSeconds(2));
            Assert.AreEqual(0, mover.Count(DisableDriver.Address, MessageType.Write), "the first target's limit is dropped with it");
            Assert.AreEqual(0, mover.Rows.Count, "and says nothing");
            mover.Scheduler.AdvanceBy(LickSpoutDrivers.MoveLimit - TimeSpan.FromSeconds(2));
            Assert.AreEqual(DriverA, DisableDriver.GetPayload(mover.Sent.Last()));
            Assert.AreEqual(1, mover.Count(DisableDriver.Address, MessageType.Write));
            CollectionAssert.AreEqual(new[] { "SpoutMoveNotStopped,StepperDriver-A baseTransverse=2 radialLeft=2 radialRight=2" }, mover.Rows, "an Events row names the move that did not stop");
            mover.Events.OnNext(Unpowered(DriverA));
            mover.Scheduler.AdvanceBy(ConfirmedCommand.ConfirmLimit);
            Assert.AreEqual(1, mover.Rows.Count, "its DisableDriver answered");
        }

        [TestMethod]
        public void TheOperatorUnpowersAfterAMove()
        {
            var events = new Subject<HarpMessage>();
            var targets = new Subject<SpoutPositions>();
            var read = new System.Threading.ManualResetEventSlim();
            var unpowered = new System.Threading.ManualResetEventSlim();
            var disable = default(HarpMessage);
            var moves = new List<HarpMessage>();
            new MoveLickSpoutDriver { Driver = LickSpoutDriver.B, RigFile = RigFile(TempFolder()) }.Process(targets, events).Where(output => output.Command != null).Select(output => output.Command).Subscribe(m =>
            {
                if (IsMove(m)) lock (moves) moves.Add(m);
                if (m.Address == MotorStopped.Address) read.Set();
                if (m.Address == DisableDriver.Address) { disable = m; unpowered.Set(); }
            });
            targets.OnNext(Target(0, 7));
            events.OnNext(Powered(StepperMotors.Motor0 | StepperMotors.Motor1));
            for (var answered = 0; answered < 2; answered++)
            {
                HarpMessage move;
                lock (moves) move = moves[answered];
                events.OnNext(move);
            }
            Assert.IsTrue(read.Wait(TimeSpan.FromSeconds(5)), "a MotorStopped read goes out on the default scheduler");
            events.OnNext(Stopped(StepperMotors.Motor0 | StepperMotors.Motor1));
            Assert.IsTrue(unpowered.Wait(TimeSpan.FromSeconds(5)));
            Assert.AreEqual(StepperMotors.Motor0 | StepperMotors.Motor1, DisableDriver.GetPayload(disable));
        }

        [TestMethod]
        public void HomingThatNeverEndsNamesTheMotor()
        {
            var scheduler = new HistoricalScheduler();
            Exception error = null;
            HomeLickSpoutDriver.Home(new Subject<HarpMessage>(), LickSpoutDriver.B, 1, null, TimeSpan.FromSeconds(60), scheduler)
                .Subscribe(_ => { }, e => error = e);
            scheduler.AdvanceBy(TimeSpan.FromSeconds(61));
            Assert.IsInstanceOfType(error, typeof(TimeoutException));
            StringAssert.Contains(error.Message, "StepperDriver-B Motor1 was not homed within 60 s");
        }
    }
}
