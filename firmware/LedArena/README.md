# LedArena firmware

The sketch for the LED arena's Arduino Mega: 400 WS2812B LEDs under the arena's floor tiles, driven from CoenRigs.Devices' `LedArena` piece over USB serial. It is the arena prototype's `AVA_Controller.ino`, written by Hamid Türker, with three changes: `NUM_LEDS` is 400, a sync pin changes level after every update, and the ready line says the LED count.

## Pins

| Pin | What |
|---|---|
| 6 (`LED_PIN`) | the LED strip's data line |
| 7 (`SYNC_PIN`) | the sync line: low at boot, toggled right after every `FastLED.show()`. Wire it to a Harp Behavior board digital input and name that line `LedArenaSync` in rig.yml's `wiring` (such as `DI3: { device: LedArenaSync }`), so the board logs each LED update on the Harp clock |

## Protocol

115200 baud, 8N1. The board resets when the piece opens the port (DTR), clears the strip and sends one line: `ARDUINO :: Ready! 400 LEDs`. The piece waits for it before it sends anything, and stops the workflow if the count is not rig.yml's `ledCount`.

Binary messages start with a header byte:

| Header | Mode | Bytes after the header | Shown |
|---|---|---|---|
| `0xFE` | bitmask | 50 mask bytes, then red, green, blue | at once |
| `0xFD` | bitmask | the same | at `T` |
| `0xFF` | full frame | red, green, blue for each LED, LED 0 first | at once |
| `0xFC` | full frame | the same | at `T` |

In the mask, LED i is bit i % 8 (bit 0 the lowest) of mask byte i / 8: a set bit lights the LED in the colour, a clear bit turns it off. The piece sends only `0xFE` packets: 54 bytes, 4.7 ms at 115200 baud.

ASCII commands end in a newline: `L,id,r,g,b` lights one LED and `O,id` turns one off, each shown at once; `X` turns every LED off and shows it; `S,id,r,g,b` stages one LED and `C` clears the buffer, neither shown; `T` shows the buffer.

Each message is answered with one line, such as `ARDUINO :: MSG - Bitmask (immediate)` after a `0xFE` packet is shown. The piece sends its next frame only after that line, because `FastLED.show()` turns interrupts off for about 12 ms at 400 LEDs and serial bytes arriving then are lost.

## Flashing

1. Install the Arduino IDE (or `arduino-cli`) and the FastLED library from its library manager.
2. Open `LedArena.ino`, choose the board Arduino Mega or Mega 2560 and the Mega's port.
3. Upload. In the serial monitor at 115200 baud, a reset shows `ARDUINO :: Ready! 400 LEDs`. Close the monitor before a workflow opens the port.
