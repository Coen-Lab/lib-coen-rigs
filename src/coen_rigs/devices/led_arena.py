from typing import Dict, Optional

from pydantic import Field
from swc.aeon.schema import BaseSchema

import coen_rigs.core.base as data_types


class LedTile(BaseSchema):
    """One tile of an LED arena: its LEDs on the strip and its centre on the arena's floor."""

    first_led: data_types.Int = Field(ge=0, description="The tile's first LED on the strip, counted from 0.")
    led_count: data_types.Int = Field(gt=0, description="How many LEDs the tile has, in a run from firstLed.")
    x_cm: data_types.Double = Field(description="The tile's centre in cm on the floor as the overhead camera sees it, growing to the right (tile01, xCm 5, at the left).")
    y_cm: data_types.Double = Field(description="The tile's centre in cm on the floor as the overhead camera sees it, growing down the image (tile01, yCm 5, at the top).")


class ArenaTracking(BaseSchema):
    """How a task finds the mouse in the arena camera's image."""

    threshold: data_types.Byte = Field(description="The grey level, 0 to 255, that tells the mouse from the floor.")
    mouse_is_dark: bool = Field(description="Whether the mouse is darker than the floor (true) or lighter (false).")
    min_area_pixels: data_types.Int = Field(gt=0, description="The smallest blob taken as the mouse, in pixels.")


class ArenaTileMapping(BaseSchema):
    """How a task finds each tile in the arena camera's image before Ready, by lighting it."""

    threshold: data_types.Byte = Field(description="The grey level, 0 to 255, above which a pixel is a lit tile's.")
    settle_frames: data_types.Int = Field(ge=1, description="The camera frames to wait after a tile is lit or cleared before reading the image.")


class LedArena(BaseSchema):
    """An LED arena: one strip of WS2812B LEDs under the floor's tiles, driven by an Arduino over USB serial
    (CoenRigs.Devices LedArena, the LedArena sketch in Coen-Lab/hw-av-arena, firmware/LedArena)."""

    port_name: str = Field(examples=["COM11"], description="The Arduino's serial port.")
    usb_serial: str | None = Field(default=None, description="The Arduino's USB serial, which the lab's control app matches against the board its hardware scan finds on portName; this library does not read it.")
    baud_rate: data_types.Int = Field(default=115200, gt=0, description="The serial rate, in bits a second: the sketch's BAUD_RATE.")
    led_count: data_types.Int = Field(gt=0, description="The LEDs on the strip: the sketch's NUM_LEDS, which its ready line says.")
    brightness: data_types.Byte = Field(
        ge=1,
        description="The LEDs' brightness at the start of a run, on FastLED's 0 to 255 scale, which scales every colour sent (10 is about 4%): the piece sends it to the sketch "
        "at its ready line, and the sketch, dark until then, confirms it. A frame built with LedFrame.WithBrightness changes it for that frame and those after, and each "
        "frame's row in the arena's Frames log has the brightness it was shown at. 0 is refused: every LED would stay dark.",
    )
    camera: str = Field(examples=["Camera-Overhead"], description="The camera that sees the arena, by its Kind-Instance name: a camera in this rig.yml.")
    tracking: ArenaTracking = Field(description="Finding the mouse in the camera's image (read by the task, not the LedArena piece).")
    tile_mapping: ArenaTileMapping = Field(description="Finding each tile in the camera's image before Ready (read by the task, not the LedArena piece).")
    tiles: Dict[str, LedTile] = Field(
        default_factory=dict,
        description="The arena's tiles by name, such as tile01: each tile's LEDs on the strip and its centre in cm. No two tiles share an LED.",
    )
    spout_tiles: Dict[str, str] = Field(
        default_factory=dict,
        examples=[{"left": "tile02", "right": "tile10"}],
        description="The tile each lick spout and its reward valve sits on, by the valve's wiring name (left: the RewardValve named left).",
    )

    def tile_problem(self) -> Optional[tuple[str, str]]:
        """What is wrong with the tiles, as (what, how to fix), or None; the rig names the arena."""
        owner: dict[int, str] = {}
        for name, tile in self.tiles.items():
            last = tile.first_led + tile.led_count - 1
            if last >= self.led_count:
                return (f"tile {name} runs from LED {tile.first_led} to LED {last}, past the strip's ledCount {self.led_count}",
                        f"Give {name} a firstLed and ledCount inside LEDs 0 to {self.led_count - 1}, or set ledCount to the strip's.")
            for led in range(tile.first_led, last + 1):
                if led in owner:
                    return (f"tiles {owner[led]} and {name} both have LED {led}",
                            "Give each tile its own run of LEDs: a tile starts after the last LED of the one before it on the strip.")
                owner[led] = name
        unknown = sorted(f"{valve}: {tile}" for valve, tile in self.spout_tiles.items() if tile not in self.tiles)
        if unknown:
            return (f"spoutTiles names {', '.join(unknown)}, and tiles has no such tile",
                    f"Name one of its tiles ({', '.join(self.tiles) or 'none'}), as in `spoutTiles: {{ left: tile02 }}`.")
        return None
