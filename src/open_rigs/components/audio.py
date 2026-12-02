from typing import Dict, List

from pydantic import Field, field_validator
from swc.aeon.schema import BaseSchema

import open_rigs.core.base as data_types
from open_rigs.core.artefacts import ArtefactPath
from open_rigs.core.calibration import Calibration


class SphericalPosition(BaseSchema):
    """A position on a sphere centred on the subject."""

    azimuth: data_types.Double = Field(
        ge=-180, le=180, description="Azimuth, in degrees. Zero is straight ahead, positive to the right."
    )
    elevation: data_types.Double = Field(
        ge=-90, le=90, description="Elevation, in degrees. Zero is the horizontal plane."
    )
    radius: data_types.Double = Field(default=1.0, gt=0, description="Distance from the subject, in metres.")


class Speaker(BaseSchema):
    """A single speaker in a spatial audio array."""

    position: SphericalPosition = Field(description="Position of the speaker relative to the subject.")
    channel: data_types.Int = Field(ge=0, description="Mixer output channel driving this speaker.")
    filter: ArtefactPath | None = Field(
        default=None,
        examples=["calibration/Speaker-Left.json"],
        description="Path of this speaker's SpeakerFilter artefact, relative to rig.yml's folder. Every speaker plays equalised, so a speaker without one stops the workflow at Start (OpenRigs.Audio LoadSpeakers).",
    )


class SpeakerFilter(Calibration):
    """An equalisation filter measured for one speaker, with its FIR taps inline."""

    taps: List[data_types.Double] = Field(min_length=1, description="FIR filter coefficients, in order.")
    sample_rate: data_types.Double = Field(
        gt=0, description="Sampling rate the taps were designed for, in Hz; must match the audio device."
    )


class AudioDevice(BaseSchema):
    """A multi-channel audio output device driven through the mixer."""

    device_name: str = Field(
        examples=["Speakers (XMOS xCORE-200 MC (UAC2.0))"], description="The name of the audio output device."
    )
    host_api: str = Field(
        default="Windows WDM-KS", description="The audio host API used to open the device."
    )
    sample_rate: data_types.Int = Field(default=48000, gt=0, description="Output sampling rate, in Hz.")
    channel_count: data_types.Int = Field(default=32, gt=0, description="Number of output channels.")
    suggested_latency: data_types.Double = Field(
        default=0.002, gt=0, description="Suggested output latency, in seconds."
    )
    boot_delay_seconds: data_types.Double = Field(
        default=3.0,
        ge=0,
        description="Delay before starting the mixer, in seconds; the mixer never starts sooner than 3 s after Start, as a fault while the sound card boots can blue-screen the PC.",
    )


class SpeakerArray(BaseSchema):
    """A spatial speaker array driven by a single audio device."""

    device: AudioDevice = Field(description="The audio device driving the array.")
    speakers: Dict[str, Speaker] = Field(
        description="Speakers in the array, keyed by name.",
        examples=[
            {
                "left": {"position": {"azimuth": -90, "elevation": 15}, "channel": 0},
                "right": {"position": {"azimuth": 90, "elevation": 15}, "channel": 1},
                "centre": {"position": {"azimuth": 0, "elevation": 15}, "channel": 2},
            }
        ],
    )
    sync_channel: data_types.Int | None = Field(
        default=None, ge=0, description="Channel carrying a sync copy of each stimulus, for alignment with acquisition."
    )
    sync_gain: data_types.Double = Field(default=0.2, ge=0, description="Gain applied to the sync channel.")
    unused_channels: list[data_types.Int] = Field(
        default_factory=list, description="Output channels with nothing connected."
    )


# OpenAL (Bonsai.Audio's openal.redist) lists a capture device by Windows' name cut to this many characters.
OPENAL_NAME_LENGTH = 31


class Microphone(BaseSchema):
    """A microphone recorded on one channel of 16-bit samples through OpenAL (Bonsai.Audio AudioCapture)."""

    device_name: str = Field(
        examples=["Microphone (UltraMic 192K 16 bi"],
        description="The capture device's name as OpenAL lists it: Windows' name cut to its first 31 characters, so Microphone (UltraMic 192K 16 bit r4) is Microphone (UltraMic 192K 16 bi. A name no capture device has stops the workflow at Start (OpenRigs.Devices RequireMicrophone), naming the devices there are.",
    )
    sample_rate: data_types.Int = Field(
        default=192000,
        gt=0,
        le=192000,
        description="Capture sampling rate, in Hz: the WAV's. At most 192000, so a WAV of 3 h (LogAudio's ChunkSize) stays under the 4 GB a WAV can hold. Windows' Default Format for the device (Sound > Recording > Properties > Advanced) must be 1 channel, 16 bit at this rate, or the workflow stops at Start (OpenRigs.Devices RequireMicrophone): Windows converts a capture to its Default Format, so one left at 48000 Hz records nothing above 24 kHz.",
    )
    buffer_length_ms: data_types.Double = Field(
        default=100, gt=0, description="The length of each buffer read from the device, in milliseconds: one row of the buffers' CSV each."
    )

    @field_validator("device_name")
    @classmethod
    def _as_openal_lists_it(cls, name: str) -> str:
        if len(name) > OPENAL_NAME_LENGTH:
            raise ValueError(
                f"A microphone's deviceName '{name}' is longer than the {OPENAL_NAME_LENGTH} characters OpenAL lists a capture device's "
                f"name by, so no device has it (lab rig model, open_rigs.rigs.lab_rig). Cut it to `{name[:OPENAL_NAME_LENGTH]}`."
            )
        return name
