"""The background noise: band-limited pink Gaussian noise that loops without a seam, as a mono
32-bit float WAV.

    uv run --no-project --with numpy python scripts/make-background-noise.py background_noise.wav
    uv run --no-project --with numpy python scripts/make-background-noise.py --check background_noise.wav

Power per Hz falls as 1/f (-3.01 dB an octave, so every octave holds the same power) from LOW_HZ
to the Nyquist frequency, with nothing below LOW_HZ. The spectrum is shaped over the whole file at
once, so the noise is periodic: looped, its last sample runs into its first like any other pair and
there is no click. The player sets the level (dBFS RMS of the file as stored), so the stored level
only keeps the file well inside full scale.

--check prints what a file is (format, level, peak, band levels, loop seam), for the copy a rig plays.
"""

from __future__ import annotations

import argparse
import hashlib
import struct
import sys
from pathlib import Path

import numpy as np

SAMPLE_RATE = 48000  # Hz, the audio device's rate
SECONDS = 60  # loop length
SEED = 0
LOW_HZ = 1500.0  # lower band edge; pink up to the Nyquist frequency
STORED_RMS_DBFS = -20.0  # the file's own level; peaks near -5 dBFS


def pink_noise(seconds: float = SECONDS, rate: int = SAMPLE_RATE, low_hz: float = LOW_HZ,
               seed: int = SEED, rms_dbfs: float = STORED_RMS_DBFS) -> np.ndarray:
    """Periodic pink Gaussian noise, float32: complex Gaussian bins shaped to 1/f power."""
    n = int(round(seconds * rate))
    freqs = np.fft.rfftfreq(n, 1 / rate)
    rng = np.random.default_rng(seed)
    bins = rng.standard_normal(freqs.size) + 1j * rng.standard_normal(freqs.size)
    in_band = (freqs >= low_hz) & (freqs < rate / 2)  # the Nyquist bin can only be real: left out
    bins[~in_band] = 0
    bins[in_band] /= np.sqrt(freqs[in_band])
    noise = np.fft.irfft(bins, n)
    noise *= 10 ** (rms_dbfs / 20) / np.sqrt(np.mean(noise**2))
    return noise.astype(np.float32)


def write_wave(path: Path, samples: np.ndarray, rate: int = SAMPLE_RATE) -> None:
    """A mono 32-bit float WAV (format 3), as OpenRigs.Audio's Wave.Read reads it."""
    data = np.asarray(samples, dtype="<f4").tobytes()
    fmt = struct.pack("<HHIIHH", 3, 1, rate, rate * 4, 4, 32)
    body = b"WAVE" + b"fmt " + struct.pack("<I", len(fmt)) + fmt
    body += b"data" + struct.pack("<I", len(data)) + data
    Path(path).write_bytes(b"RIFF" + struct.pack("<I", len(body)) + body)


def read_wave(path: Path) -> tuple[int, np.ndarray]:
    """(rate, samples) of a mono WAV, 32-bit float or 16-bit PCM, skipping other chunks."""
    raw = Path(path).read_bytes()
    if raw[:4] != b"RIFF" or raw[8:12] != b"WAVE":
        raise ValueError(f"{path} is not a WAV file")
    pos, fmt = 12, None
    while pos + 8 <= len(raw):
        chunk, size = raw[pos:pos + 4], struct.unpack("<I", raw[pos + 4:pos + 8])[0]
        body = raw[pos + 8:pos + 8 + size]
        if chunk == b"fmt ":
            fmt = struct.unpack("<HHIIHH", body[:16])
        elif chunk == b"data" and fmt is not None:
            kind, channels, rate, _, _, bits = fmt
            if channels != 1 or (kind, bits) not in ((3, 32), (1, 16)):
                raise ValueError(f"{path} is not mono 32-bit float or 16-bit PCM: {fmt}")
            samples = np.frombuffer(body, "<f4") if kind == 3 else np.frombuffer(body, "<i2") / 32768
            return rate, samples.astype(np.float64)
        pos += 8 + size + (size & 1)
    raise ValueError(f"{path} has no fmt and data chunks")


def dbfs(power: float) -> float:
    return float(10 * np.log10(power)) if power > 0 else -np.inf


def band_levels(samples: np.ndarray, rate: int, low_hz: float = 2000.0, high_hz: float = 20000.0,
                per_octave: int = 3) -> tuple[np.ndarray, np.ndarray]:
    """(centre Hz, dB) of the power in each 1/per_octave-octave band from low_hz to high_hz, from
    the whole file's spectrum. Pink noise has the same power in every band."""
    power = np.abs(np.fft.rfft(samples)) ** 2
    freqs = np.fft.rfftfreq(samples.size, 1 / rate)
    count = int(round(per_octave * np.log2(high_hz / low_hz)))
    edges = low_hz * 2.0 ** (np.arange(count + 1) / per_octave)
    levels = [dbfs(float(power[(freqs >= a) & (freqs < b)].sum())) for a, b in zip(edges[:-1], edges[1:])]
    return np.sqrt(edges[:-1] * edges[1:]), np.array(levels)


def slope_db_per_octave(samples: np.ndarray, rate: int) -> float:
    """The power density's slope from 2 to 20 kHz, from 1/3-octave bands: 0 white, -3.01 pink."""
    centres, levels = band_levels(samples, rate)
    widths_db = 10 * np.log10(centres * (2 ** (1 / 6) - 2 ** (-1 / 6)))  # band power to density
    return float(np.polyfit(np.log2(centres), levels - widths_db, 1)[0])


def seam_percentile(samples: np.ndarray) -> float:
    """Where the loop's step (last sample to first) falls among all other steps, in percent."""
    steps = np.abs(np.diff(samples))
    return float(100 * np.mean(steps < abs(samples[0] - samples[-1])))


def check(path: Path) -> None:
    """Print what a noise file is."""
    rate, samples = read_wave(path)
    rms = dbfs(float(np.mean(samples**2)))
    peak = float(20 * np.log10(np.max(np.abs(samples))))
    power = np.abs(np.fft.rfft(samples)) ** 2
    freqs = np.fft.rfftfreq(samples.size, 1 / rate)
    below = dbfs(float(power[(freqs > 0) & (freqs < LOW_HZ)].sum() / power.sum()))
    centres, levels = band_levels(samples, rate)
    print(f"{path}\n  sha256 {hashlib.sha256(Path(path).read_bytes()).hexdigest()}")
    print(f"  {rate} Hz, {samples.size} samples ({samples.size / rate:g} s)")
    print(f"  RMS {rms:.2f} dBFS, peak {peak:.2f} dBFS (crest {peak - rms:.1f} dB)")
    print(f"  power below {LOW_HZ:g} Hz: {below:.1f} dB of the total")
    print(f"  density slope, 2 to 20 kHz: {slope_db_per_octave(samples, rate):+.2f} dB/octave")
    print(f"  loop step at the {seam_percentile(samples):.1f}th percentile of all steps")
    print("  1/3-octave band levels, dB against their mean:")
    for centre, level in zip(centres, levels - levels.mean()):
        print(f"    {centre / 1000:6.2f} kHz {level:+6.2f}")


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Make, or check, the background noise WAV.")
    parser.add_argument("wav", type=Path)
    parser.add_argument("--check", action="store_true", help="describe an existing file, writing nothing")
    args = parser.parse_args(argv)
    if not args.check:
        write_wave(args.wav, pink_noise())
    check(args.wav)
    return 0


if __name__ == "__main__":
    sys.exit(main())
