# LedArena

The LED arena is a strip of WS2812B LEDs under the floor's tiles, driven by an Arduino Mega over USB serial. The Arduino runs the LedArena sketch in Coen-Lab/hw-av-arena, `firmware/LedArena`; this page is the protocol between that sketch and the `LedArena` piece, which is the side kept here.

---

## Python schema

`LedArena` is defined in `coen_rigs.devices` (`led_arena`).

| Field | Type | Default | Description |
|-------|------|---------|-------------|
| `port_name` | `str` | - | The Arduino's serial port (e.g. `COM11`) |
| `usb_serial` | `str` or none | none | The Arduino's USB serial, which the lab's control app matches against the board its hardware scan finds on `portName`; this library does not read it |
| `baud_rate` | `int` | 115200 | The serial rate: the sketch's `BAUD_RATE` |
| `led_count` | `int` | - | The LEDs on the strip: the sketch's `NUM_LEDS`, which its ready line says |
| `camera` | `str` | - | The camera that sees the arena, a camera in `rig.yml` (`Camera-Overhead`) |
| `tracking`, `tile_mapping` | | - | How the task finds the mouse and each tile in the camera's image (read by the task, not the piece) |
| `tiles` | map of `LedTile` | empty | Each tile by name: `firstLed`, `ledCount`, `xCm`, `yCm`; no two tiles share an LED |
| `spout_tiles` | map of `str` | empty | The tile under each lick spout, by its reward valve's wiring name |

The floor's cm are as the overhead camera sees it: `xCm` grows to the right and `yCm` down the image, tile01 (`xCm` 5, `yCm` 5) at the top left, the tiles numbered left to right, row by row, the strip running back along every second row. The full `rig.yml` entry, with the 5 x 5 tiles, is in `src/coen_rigs/rigs/rig-template.yml`.

---

## Bonsai workflow

`LedArena` is a device piece (see [Building Blocks](../../articles/building-blocks.md)): `Name` (`LedArena-<Entry>`) picks its entry under `ledArena` in `rig.yml`, published as the `AsyncSubject` `<Name>`. It opens the Arduino (`LedArenaPort`), publishes each line the sketch sends on `<Name>.Data`, writes each `LedFrame` sent into `<Name>.Commands` (`LedArenaLink`), logs both under `<Name>\` once the experiment folder exists, and announces `<Name>` into `ReadyStages` at the ready line.

---

## Protocol

The piece speaks protocol 1 (`LedArenaLink.Protocol`). A change to the bytes either side sends, or to the lines the piece reads, is a new protocol number on both sides: the constant here and the sketch's ready line in hw-av-arena.

### The port and the ready line

115200 baud (`baudRate`), 8 data bits, no parity, 1 stop bit, lines ending in a newline. The piece opens the port with DTR raised, which resets the Mega, so its sketch boots, turns every LED off and sends one line:

```
ARDUINO :: Ready! 400 LEDs, protocol 1
```

The piece sends nothing before this line. It drops whatever the port received in the first 100 ms after opening (`SettleMs`), less than the board takes to reset and boot: at a cold start the board's power-up ready line may be held by its USB chip or the PC until the port opens, and is dropped, so the first ready line read is the reset's own. Later lines before it are passed on and logged. It stops the workflow at Start, naming the arena, when:
- the line's protocol is not the piece's, or the line names none (a sketch from before protocol numbers): the message gives both numbers and says to flash the LedArena sketch from Coen-Lab/hw-av-arena that speaks the piece's protocol;
- its LED count is not the entry's `ledCount`: flash the sketch with that `NUM_LEDS`, or set `ledCount` to the strip's.

The sketch sends its ready line only as it boots, so a second one means the Arduino restarted mid-session (a loose USB cable or a power dip) and every LED is off: the piece stops the workflow, naming the arena, and says to check the cable and power and start the session again.

### The packet the piece sends

Each frame is one bitmask packet, shown at once (`LedArenaPacket`):

| Byte | What |
|---|---|
| 0 | `0xFE`, a bitmask shown at once |
| 1 to (ledCount + 7) / 8 | the mask: LED i is bit i % 8 (bit 0 the lowest) of mask byte i / 8; a set bit lights the LED, a clear one turns it off |
| then 3 | red, green, blue, 0 to 255, for every lit LED |

At 400 LEDs a packet is 54 bytes, 4.7 ms at 115200 baud. The sketch also takes a staged bitmask (`0xFD`), full frames (`0xFF`, `0xFC`) and ASCII commands; the piece sends none of them.

### The acknowledgement it waits for

Once the sketch has shown a `0xFE` packet it sends:

```
ARDUINO :: MSG - Bitmask (immediate)
```

The piece writes its next packet only after this line, because `FastLED.show()` turns interrupts off (about 12 ms at 400 LEDs) and serial bytes arriving then are lost. Frames sent into `<Name>.Commands` meanwhile are held, and only the latest is written next. A packet not acknowledged within `ReplySeconds` (2 s) stops the workflow, naming the arena. The sketch answers a packet that stops arriving partway (no byte for 50 ms) with `ARDUINO :: ERR - Packet dropped, N of M bytes` and shows nothing; any line starting `ARDUINO :: ERR` is never taken as the acknowledgement, and stops the workflow at once, naming the arena and quoting the line. As the workflow ends, the piece waits for the frame being shown, then writes a packet with every LED off; after a stop too, as a best effort (a port that is gone or a board that does not answer is only logged).

### The sync pin

The sketch changes the level of its sync pin (pin 7) right after every `FastLED.show()`. It sets the pin low at boot and its boot blackout does not change it, so the line is low at the ready line and the first update after it is the first edge. Opening the port resets the Mega, which can drop a line the last session left high (and the pin floats until the sketch starts), so a board already recording may log edges before the ready line: ignore every sync edge before it. Wire it to a Harp Behavior board digital input and name that line in the board's `wiring`:

```yaml
behaviorBoard:
  main:
    wiring:
      DI3: { device: LedArenaSync }
```

The board logs each edge on the Harp clock with its other inputs, so each LED update has its Harp time. The `<Name>_Frames` log is stamped when the frame is written to the serial port and the light changes about 20 ms later, so take stimulus onset from the `LedArenaSync` input; at the start and end of a run sync edges and logged frames do not pair one to one. The rig model requires one `LedArenaSync` line, on a digital input, on a rig with `ledArena`, and refuses more than one.
