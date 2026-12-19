# LedArena

The LED arena is a strip of WS2812B LEDs under the floor's tiles, driven by an Arduino Mega over USB serial. The Arduino runs the LedArena sketch in Coen-Lab/hw-av-arena, `firmware/LedArena`; this page is the protocol between that sketch and the `LedArena` piece, which is the side kept here.

---

## Python schema

`LedArena` is defined in `coen_rigs.devices` (`led_arena`). The fit of the overhead camera's tile centres to the tiles' `xCm` and `yCm`, judging each tile's place by the others (`fit_places`, numpy only), is `coen_rigs.devices.led_arena_fit`: the one fit the rig app's LED map and the rig preflight's tile check are to use, each moving to it with the release that carries it.

| Field | Type | Default | Description |
|-------|------|---------|-------------|
| `port_name` | `str` | - | The Arduino's serial port (e.g. `COM11`) |
| `usb_serial` | `str` or none | none | The Arduino's USB serial, which the lab's control app matches against the board its hardware scan finds on `portName`; this library does not read it |
| `baud_rate` | `int` | 115200 | The serial rate: the sketch's `BAUD_RATE` |
| `led_count` | `int` | - | The LEDs on the strip: the sketch's `NUM_LEDS`, which its ready line says |
| `brightness` | `int`, 1 to 255 | - | The LEDs' brightness on FastLED's 0 to 255 scale, which scales every colour sent (10, the rig template's, is about 4%). The piece sends it to the sketch at its ready line; 0 is refused, as every LED would stay dark |
| `camera` | `str` | - | The camera that sees the arena, a camera in `rig.yml` (`Camera-Overhead`) |
| `tracking`, `tile_mapping` | | - | How the task finds the mouse and each tile in the camera's image (read by the task, not the piece) |
| `tiles` | map of `LedTile` | empty | Each tile by name: `firstLed`, `ledCount`, `xCm`, `yCm`; no two tiles share an LED |
| `spout_tiles` | map of `str` | empty | The tile under each lick spout, by its reward valve's wiring name |

The floor's cm are as the overhead camera sees it: `xCm` grows to the right and `yCm` down the image, tile01 (`xCm` 5, `yCm` 5) at the top left, the tiles numbered left to right, row by row, the strip running back along every second row. The full `rig.yml` entry, with the 5 x 5 tiles, is in `src/coen_rigs/rigs/rig-template.yml`.

---

## Bonsai workflow

`LedArena` is a device piece (see [Building Blocks](../../articles/building-blocks.md)): `Name` (`LedArena-<Entry>`) picks its entry under `ledArena` in `rig.yml`, published as the `AsyncSubject` `<Name>`. It opens the Arduino (`LedArenaPort`), publishes each line the sketch sends on `<Name>.Data` but its answers to keep-alives, writes each `LedFrame` sent into `<Name>.Commands` (`LedArenaLink`), logs both under `<Name>\` once the experiment folder exists, and announces `<Name>` into `ReadyStages` at the ready line.

| Log | Column | Type | What |
|---|---|---|---|
| `<Name>_Frames` | `harpTime` | double | The Harp time the frame was written to the serial port (not when the light changed: see the sync pin), or, for a frame replaced, the time a newer frame replaced it |
| | `frameNumber` | int64 | The frame's number: every frame written to the board since the port opened, counted from 1, including frames written before the experiment folder existed; frame n causes the sketch's n-th sync line toggle, and the sketch echoes it (its low 16 bits) once shown. 0 for a frame replaced (below): never written, never shown, no toggle |
| | `ledsOn` | string | The mask as sent (for a frame replaced, as it would have been), in hex, LED 0 in the first byte's lowest bit |
| | `red`, `green`, `blue` | byte | The colour as sent, 0 to 255; the strip shows it scaled by `brightness` |
| | `brightness` | byte | The brightness in force as the frame was sent, 1 to 255: `rig.yml`'s until a frame changes it (below); for a frame replaced, the brightness it asked for, else the one in force |
| `<Name>_Lines` | `harpTime` | double | The Harp time the line was read |
| | `text` | string | The line the sketch sent; every line but its answers to keep-alives (`ARDUINO :: MSG - Alive`) |

The logged colour is the colour sent. The sketch scales every colour by `brightness` (`FastLED.setBrightness`) before showing it, and FastLED dims the whole frame if its current estimate passes the sketch's `MAX_MILLIAMPS` (hw-av-arena's README gives the brightness values where that begins). The starting brightness is in `rig.yml`, so in every session's `Settings_Rig`; each frame's row has the brightness it was shown at, and each confirmation is in `<Name>_Lines`.

A workflow changes the brightness mid-run by sending a frame built with `WithBrightness`: `LedFrame.FromTiles(arena, "tile01", 255, 255, 255).WithBrightness(40)`. When its brightness (1 to 255) differs from the one in force, the piece sends the brightness packet first, waits for its confirmation as for any packet, then writes the frame; the new brightness stays in force for every later frame until a frame changes it again. A frame's `Brightness` 0, the default of `FromTiles`, `ForSpout` and `Off`, keeps the brightness in force. A frame sent while the brightness is in flight replaces the held one, as ever, and is checked against the brightness then in force. Read luminance from a measurement on the rig, not from these columns.

---

## Protocol

The piece speaks protocol 2 (`LedArenaLink.Protocol`). A change to the bytes either side sends, or to the lines the piece reads, is a new protocol number on both sides: the constant here and the sketch's ready line in hw-av-arena.

### The port and the ready line

115200 baud (`baudRate`), 8 data bits, no parity, 1 stop bit, lines ending in a newline. The piece opens the port with DTR raised, which resets the Mega, so its sketch boots, turns every LED off, sets brightness 0 and sends one line:

```
ARDUINO :: Ready! 400 LEDs, protocol 2
```

The piece sends nothing before this line. It drops whatever the port received in the first 100 ms after opening (`SettleMs`), less than the board takes to reset and boot: at a cold start the board's power-up ready line may be held by its USB chip or the PC until the port opens, and is dropped, so the first ready line read is the reset's own. Later lines before it are passed on and logged. It stops the workflow at Start, naming the arena, when:
- the line's protocol is not the piece's, or the line names none: the message gives both numbers and says to flash the LedArena sketch from Coen-Lab/hw-av-arena that speaks the piece's protocol;
- its LED count is not the entry's `ledCount`: flash the sketch with that `NUM_LEDS`, or set `ledCount` to the strip's.

Before the port opens it stops the workflow when `brightness` is outside 1 to 255 (a `rig.yml` without it reads as 0 here). The sketch sends its ready line only as it boots, so a second one means the Arduino restarted mid-session (a loose USB cable or a power dip) and every LED is off: the piece stops the workflow, naming the arena, and says to check the cable and power and start the session again.

### The packets the piece sends

Every packet is a header byte, its body, then a CRC-16 over every byte before it, header included, high byte first (`LedArenaPacket`). The CRC is CRC-16/XMODEM: polynomial 0x1021, initial value 0, no reflection, no final XOR (the CRC of the ASCII bytes `123456789` is 0x31C3). A CRC-8 cannot catch every 2-bit error in a 58-byte packet; this one catches every error of up to 3 bits and every burst of up to 16.

| Packet | Byte | What |
|---|---|---|
| Bitmask, shown at once | 0 | `0xFE` |
| | 1, 2 | the frame number's low 16 bits, high byte first |
| | 3 to 2 + (ledCount + 7) / 8 | the mask: LED i is bit i % 8 (bit 0 the lowest) of mask byte i / 8; a set bit lights the LED, a clear one turns it off |
| | then 3 | red, green, blue, 0 to 255, for every lit LED |
| | last 2 | the CRC |
| Brightness | 0 | `0xFB` |
| | 1 | `brightness` |
| | 2, 3 | the CRC (brightness 10: `FB 0A 6E 71`) |
| Keep-alive | 0 | `0xFA` |
| | 1, 2 | the CRC: the packet is always `FA 4E 55` |

At 400 LEDs a bitmask packet is 58 bytes, 5.0 ms at 115200 baud. The sketch also takes a full frame (`0xFF`, the frame number, red, green, blue for each LED, the CRC); the piece does not send it.

### The answers it waits for

The sketch answers every packet with one line, and the piece writes nothing more until that line comes, because `FastLED.show()` turns interrupts off (about 12 ms at 400 LEDs) and serial bytes arriving then are lost. The brightness, the frames and the keep-alives share this one-packet-in-flight rule and one lock.

| Packet | Answer |
|---|---|
| Bitmask, frame n | `ARDUINO :: MSG - Bitmask shown, frame N`, N being n's low 16 bits (n % 65536) |
| Brightness b | `ARDUINO :: MSG - Brightness B`, B being b |
| Keep-alive | `ARDUINO :: MSG - Alive` (not passed on or logged) |

Each answer must be exactly the one its packet asks for. The piece stops the workflow, naming the arena, on:
- an answer naming another frame number, or a frame answer with no packet waiting for it (a frame lost, shown twice or its answer repeated): the message names both numbers;
- a brightness answer with another value than the one sent;
- any other `ARDUINO :: MSG - ` line it did not ask for;
- any line starting `ARDUINO :: ERR`, quoted: the sketch showed and set nothing for that packet (`Bad checksum on a 0xFE packet, nothing shown`, `Packet dropped, N of M bytes` when a packet stops arriving for 50 ms, `Stray byte 0xNN outside a packet, ...` when a byte starts no packet);
- the blackout line (below);
- a packet unanswered within `ReplySeconds` (2 s);
- no ready line within `ReadySeconds` (10 s) of the port opening (a portName that is another device, a board with no sketch): the message names the port and the last line received.

At the ready line the piece sends the brightness and holds every frame until the sketch confirms it; a frame at another brightness sends its brightness first, under the same rule (above). Frames sent into `<Name>.Commands` while a packet is in flight are held, and only the latest is written next; each one it replaced gets a `<Name>_Frames` row with `frameNumber` 0. As the workflow ends, the piece waits for the packet in flight to be answered, then writes a bitmask packet with every LED off; after a stop too, as a best effort (a port that is gone or a board that does not answer is only logged).

### Keep-alive and blackout

While any LED is lit, the sketch turns every LED off when no valid packet has come for 2 s (its `SILENCE_MS`), and says `ARDUINO :: MSG - Blackout, no packet for 2000 ms`. So a tile lit when Bonsai is killed goes dark 2 s later. The piece sends a keep-alive whenever it has written nothing for `LedArenaLink.KeepAliveMs` (500 ms) and no packet is in flight. Its reader thread sends it, waking at least every 200 ms (the port's read timeout), not a thread-pool timer, which a busy workflow can hold up for seconds: so a packet goes at least every 0.7 s while whatever subscribes to its events returns promptly, and the PC (or a subscriber) has to stall for over 1.3 s to darken a live arena. A frame sent while a keep-alive is in flight waits for its answer, a USB round trip of a few ms. A keep-alive changes no LED, does not toggle the sync line and has no frame number.

The piece is never silent for 2 s while it runs, so a blackout line means the link stalled: the piece stops the workflow, saying so.

### The sync pin

The sketch changes the level of its sync pin (pin 7) right after every `FastLED.show()`: each frame shown and each blackout, never the brightness or a keep-alive. It sets the pin low at boot and its boot blackout does not change it, so the line is low at the ready line and the first update after it is the first edge. Opening the port resets the Mega, which can drop a line the last session left high (and the pin floats until the sketch starts), so a board already recording may log edges before the ready line: ignore every sync edge before it. Wire it to a Harp Behavior board digital input and name that line in the board's `wiring`:

```yaml
behaviorBoard:
  main:
    wiring:
      DI3: { device: LedArenaSync }
```

The board logs each edge on the Harp clock with its other inputs, so each LED update has its Harp time. The `<Name>_Frames` log is stamped when the frame is written to the serial port and the light changes about 20 ms later, so take stimulus onset from the `LedArenaSync` input.

Pair a `<Name>_Frames` row with its edge by `frameNumber`, not by order, and leave out the rows with `frameNumber` 0 (frames replaced, below), which have no edge. Frame n is the sketch's n-th toggle after the ready line, so it leaves the line high when n is odd and low when n is even, which also tells a toggle's number from the board's log alone once one is known. Every toggle is accounted for:
- Frames written before the experiment folder existed (the tile mapping, a frame at Ready) have no row: the first row's `frameNumber` above 0, less 1, is how many there were. The board's log also starts at the folder, so its first edge may be the toggle of a frame written just before it; the line's level after that edge says which.
- The all-off packet written as the workflow ends is the last toggle and has no row: its number is one more than the last frame written. A frame written in the moment the workflow stops may also have no row; it is numbered between the last row and the all-off.
- A frame the sketch drops or refuses (`ARDUINO :: ERR`) has a number and a row but shows nothing and toggles nothing, so from it on the numbers run one ahead of the toggles: with N the last number written, the final all-off is toggle N, not N + 1. The ERR line stops the workflow, so this happens only in a run's last packets.
- A blackout toggles with no number. It never comes while the piece runs normally: after Bonsai is killed it is the last toggle, and when the link stalls the piece stops on its line and its all-off follows it, so from the blackout on the toggles run one ahead of the numbers. Either way it is only ever among a run's last toggles.

A frame sent into `<Name>.Commands` while the sketch is busy (a packet in flight, or before the sketch has confirmed the starting brightness) and replaced by a later one before it could be written is never shown. Once the experiment folder exists it has a row, stamped when it was replaced, with `frameNumber` 0, its mask and colour, and the brightness it asked for, else the one in force, so a task's own record of the frames it sent can be checked against what was shown. A frame still held as the workflow ends is dropped with no row. The rig model requires one `LedArenaSync` line, on a digital input, on a rig with `ledArena`, and refuses more than one.
