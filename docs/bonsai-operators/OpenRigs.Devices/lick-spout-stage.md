# Lick Spout Stage

The lick spout stage positions a pair of lick spouts in front of the animal on five stepper axes, driven by two Harp StepperDriver boards: board `a` drives the base transverse, left radial and right radial axes, board `b` the left and right elevations. `LickSpoutStage` is its device piece (see [Building Blocks](../../articles/building-blocks.md)).

---

## rig.yml

```yaml
stepperDriver:
  a: { portName: COM3, usbSerial: CHANGE-ME }
  b: { portName: COM4, usbSerial: CHANGE-ME }
lickSpoutDefaultPosition: { baseTransverse: 0, radialLeft: 0, radialRight: 0, elevationLeft: 0, elevationRight: 0 }
```

The rig's spout positions are one list, `LickSpoutPositions.csv` beside `rig.yml`: a header, `mouse,baseTransverse,radialLeft,radialRight,elevationLeft,elevationRight`, then one row per mouse. `SaveSpoutPositions` saves the mouse's row: the rig's controller sends it before every Go (20 Nov 2026), and the operator can send it at any time, such as after a move during the run. It writes a temporary file that then takes the list's place, so the other rows are kept and the list is never half written; a mouse without a row gets `lickSpoutDefaultPosition`. The positions the stage starts from and each save are rows of the experiment's events (`SpoutPositionsLoaded`, `SpoutPositionsDefault`, `SpoutPositionsSaved`; `Detail` the mouse and each axis's steps), and the manifest records the starting five numbers (`spout_positions`).

---

## Bonsai workflow

:::workflow
![LickSpoutStage](~/assets/workflows/devices/LickSpoutStage.svg){data-bonsai="~/src/OpenRigs.Devices/LickSpoutStage.bonsai"}
:::

Opens `StepperDriver-A` and `StepperDriver-B` behind their `.Data` and `.Commands` subjects and logs both once the experiment folder exists and the Harp clock is set. Each axis is on the motor `rig.yml`'s `stepperDriver` `wiring` names (`BaseTransverse`, `Radial` and `Elevation` with their `side`, each homed on the input of the same number, such as `Input1: { device: RadialHome, side: left }`); a motor wired to anything else is left alone, free for another device. Sets both drivers up and homes the five axis motors together, each within 60 s, then gives each motor its wiring's `maxSteps`, if any, as the driver's limit: the driver moves it no further from home, and the stage holds every target and saved position to it too; a motor wired with `reversed: true` has its axis's two nudges swapped, for a motor and home switch mounted at the other end; once done it publishes `LickSpoutStage.Homed`, announces `SpoutsHomed` into `ReadyStages` and moves the spouts in. It then moves for the controller's spout commands (`SpoutsHome`, `SpoutsIn`, `SpoutsOut`, `SpoutsDefault` (the in position reset to `lickSpoutDefaultPosition`, kept for the mouse only by `SaveSpoutPositions`), `SaveSpoutPositions`, `LeftUp`, `LeftDown`, `RightUp`, `RightDown`, `LeftIn`, `LeftOut`, `RightIn`, `RightOut`, `BaseLeft`, `BaseRight`, each declared by the piece itself, `DeclareControls`, never by the workflow), a nudge by the experiment parameter `SpoutStepSize`, which the piece declares too and the stage takes live as the controller sets it (150 steps until then, shown on the controller one second after Start), and for `LickSpoutCommand` values a task sends to `LickSpoutStage.Commands`. Each target is published on `LickSpoutStage.Target`. Stops the workflow at Start, naming the entries `rig.yml` has, if it lacks `a` or `b`, and naming what is wrong if their wiring does not give each axis one motor with its home switch.

## At the stop

The piece declares a 2 s stop delay (`DeclareControls` `StopDelaySeconds`), so the controller's stop sends its `Stopping` event and ends the workflow 2 s later. `OnStopping` is kept in `LickSpoutStage.Stopping`, an `AsyncSubject`, and reaches the stage once it has homed, through `LickSpoutStage.StopOnceHomed`, its own branch, which takes `Homed` before the commands do: a stop during homing finds the spouts home and drops the `SpoutsIn` homing sends. The stage draws both spouts back and down from their in positions, unless they are home, and drops every command and move after it. A retract is 1500 steps on separate motors in parallel, about 0.4 s.

## Moves

A task moves the spouts by numbers: it sends a `SpoutMove` (`Axis`, a `SpoutAxis`; `Steps`, signed; or `Position`, an `int?`) to `LickSpoutStage.Moves`, a `BehaviorSubject`. `+` is the way `BaseLeft`, `LeftIn`, `RightIn`, `LeftUp` and `RightUp` move, flipped like them on a motor wired `reversed: true`, so `+` on `BaseTransverse` is toward the mouse's left on every rig whose `rig.yml` says `reversed` correctly. The move shifts the mouse's in position on that axis, held to its `maxSteps`, and the stage moves at once to the current placement's target (at home it moves only the in position). Each is a `SpoutPositionsMoved` row of the experiment's events, `Detail` the mouse, the move and the new in position (`M1 baseTransverse+50 baseTransverse=60 radialLeft=2000 ...`). Like a nudge, it is kept for the mouse only by `SaveSpoutPositions`. With `Position` set, the axis's in position becomes exactly that raw motor step count from home, not flipped by `reversed` (`Detail` shows `baseTransverse=60`); `Steps` must then be 0. Setting both, or neither, stops the workflow with a message. A named nudge is the same move by `SpoutStepSize` and logs nothing.

## Motor power

The motors are powered only while they move. A StepperDriver holding a motor in QuietMode whines at about 24.6 kHz, loud in the UltraMic's recordings (-32 to -41 dBFS on two rigs, 3 Dec 2026), and an unpowered motor held its place: 0 to 3 encoder counts over 45 min, and within 2 counts over 60 power, move and unpower cycles. Each motor is unpowered once homed. For each target, `MoveLickSpoutDriver` powers the driver's motors (`EnableDriver`), moves them once the driver replies, reads `MotorStopped` every 50 ms, and unpowers them (`DisableDriver`) once a reply shows them all stopped. A driver refuses an absolute move of an unpowered motor, which stops the workflow, and on 7 Dec 2026 a driver three times neither answered nor acted on an `EnableDriver` (BLUE-OPTO-2). So `EnableDriver`, each absolute move and `DisableDriver` go one after another, each sent again every 25 ms until the driver replies (above the 16 ms USB latency timer of the rigs' FTDI ports, which can hold a reply that long): an unanswered move would leave its spout where it was, the next read showing it stopped. With no reply to `EnableDriver` or a move within 2 s the workflow stops with a message naming the driver and command; an unanswered `DisableDriver` is given up after 2 s, the motors left powered. The driver answers in command order and only a target whose moves it confirmed reads, so a late reply to an earlier target's read cannot end the move. Unpowering on a timer instead would cut moves short, because a move ramps up from a 2000 us step interval: 300 steps take about 380 ms. A new target before then drops the old one's unpowering, and a move that never shows stopped is unpowered after 30 s. A target that comes while the motors are powered (an `EnableDriver` confirmed, no `DisableDriver` sent since), such as the retract during a move in, sends only its moves: on 8 Dec 2026 a driver answered nothing from such a second `EnableDriver` on, on one rig. A target that leaves a driver's motors where they are sends that driver nothing, so a trial that keeps the spouts in powers nothing. The retract at the stop, powering through unpowering, took 0.77 s on one rig (5 Dec 2026), inside the 2 s stop delay, so the stage is unpowered when the workflow ends. If the ports close first, the motors stay powered, as they did before.

The setup, homing, moves and positions list are C# in OpenRigs.Devices (`LickSpoutWiring`, `SetUpLickSpoutDriver`, `HomeLickSpoutDriver`, `MoveLickSpoutDriver`, `ToLickSpoutCommand`, `SpoutPositions`, `LickSpoutStage`, `SpoutMove`), each with tests.
