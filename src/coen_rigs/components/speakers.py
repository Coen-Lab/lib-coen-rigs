"""The lab's speaker array: every speaker played equalised, the lab's one penalty sound and its channel, and the background noise."""
from pydantic import Field, model_validator

from coen_rigs.components.audio import SpeakerArray
from coen_rigs.core.artefacts import ArtefactPath


class EqualisedSpeakerArray(SpeakerArray):
    __doc__ = SpeakerArray.__doc__
    penalty_sound_channel: int = Field(ge=0, description="Mixer output channel the penalty sound plays on.")
    penalty_sound: ArtefactPath | None = Field(
        default=None,
        examples=["../shared/sounds/penalty_tone.wav"],
        description="The lab's penalty sound, one mono WAV at the device's rate, relative to rig.yml's folder: the server's config/shared copy, which the rig's upkeep keeps in shared/ beside the rig's folder. Every task with a penalty sound plays it (CoenRigs.Audio PenaltySoundBuffer), which stops at Start when it is missing.",
    )
    background_noise: ArtefactPath | None = Field(
        default=None,
        examples=["../shared/sounds/background_noise.wav"],
        description="The lab's background noise, one mono WAV at the device's rate, relative to rig.yml's folder: the server's config/shared copy, which the rig's upkeep keeps in shared/ beside the rig's folder. Every task with sound plays it (CoenRigs.Audio BackgroundNoise), which stops at Start when it is missing.",
    )

    background_noise_level_dbfs: float | None = Field(
        default=None,
        le=-1,
        examples=[-50],
        description="The background noise's level in dBFS RMS: the RMS of the file over its samples outside silent "
        "stretches (runs of exactly-zero samples at least 1 ms long), before each speaker's equalisation "
        "(CoenRigs.Audio SoundLevel). Required with backgroundNoise; every task plays the noise at this level.",
    )

    @model_validator(mode="after")
    def _noise_has_a_level(self):
        # CoenRigs.Audio SpeakerSet.Load refuses a noise without its level at Start; said here first.
        if self.background_noise is not None and self.background_noise_level_dbfs is None:
            raise ValueError("speakerArray: backgroundNoise has no backgroundNoiseLevelDbfs; give the noise's level in dBFS RMS, "
                             "such as `backgroundNoiseLevelDbfs: -50`.")
        return self

    @model_validator(mode="after")
    def _every_speaker_filtered(self):
        # Every speaker is played equalised; CoenRigs.Audio SpeakerSet.RequireFilters refuses at Start.
        missing = sorted(name for name, speaker in self.speakers.items() if speaker.filter is None)
        if missing:
            raise ValueError(
                f"speakerArray: speaker {', '.join(missing)} has no filter, and every speaker is played equalised "
                "(lab rig model, coen_rigs.rigs.lab_rig). "
                f"Give each its SpeakerFilter artefact, as in `filter: calibration/Speaker-{missing[0][:1].upper() + missing[0][1:]}.json`."
            )
        return self

    @model_validator(mode="after")
    def _channels_fit(self):
        # The channel rules CoenRigs.Audio SpeakerSet.Load refuses at Start, said here first.
        count = self.device.channel_count
        speakers = sorted(self.speakers.items())
        problems = [f"speaker '{name}' channel {speaker.channel} is not one of the audio device's {count} channels (0 to {count - 1})"
                    for name, speaker in speakers if speaker.channel >= count]
        by_channel: dict[int, list[str]] = {}
        for name, speaker in speakers:
            by_channel.setdefault(speaker.channel, []).append(name)
        problems += [f"speakers {', '.join(names)} share channel {channel}: each speaker needs its own"
                     for channel, names in sorted(by_channel.items()) if len(names) > 1]
        if self.sync_channel is not None and self.sync_channel >= count:
            problems.append(f"syncChannel {self.sync_channel} is not one of the audio device's {count} channels (0 to {count - 1})")
        if self.sync_channel in by_channel:
            # SpeakerSet.AddSyncCopy refuses it at the first stimulus.
            problems.append(f"syncChannel {self.sync_channel} has speaker {', '.join(by_channel[self.sync_channel])} on it: the sync copy needs a channel of its own")
        if self.penalty_sound_channel not in by_channel:
            problems.append(f"penaltySoundChannel {self.penalty_sound_channel} has no speaker on it, and the penalty sound is never "
                            "played unequalised: set it to a speaker's channel")
        if problems:
            raise ValueError(f"speakerArray: {'; '.join(problems)} (lab rig model, coen_rigs.rigs.lab_rig).")
        return self
