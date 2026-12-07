"""Makes the media test fixtures of spec 14 section 5.5 (P9 S2) from synthetic tones and silence.

Dev tool only: it needs ffmpeg on PATH. The app never uses FFmpeg (Q97). No copyrighted media; each file is small.
Run from this folder: python -I generate_fixtures.py
"""

import struct
import subprocess
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
TONE = "sine=frequency=440:sample_rate=44100:duration={d}"


def ffmpeg(*args: str) -> None:
    subprocess.run(["ffmpeg", "-hide_banner", "-loglevel", "error", "-y", *args], check=True)


def tone(name: str, seconds: float, *codec: str, rate: int = 44100) -> None:
    ffmpeg("-f", "lavfi", "-i", TONE.format(d=seconds), "-ar", str(rate), "-ac", "1", *codec,
           "-map_metadata", "-1", "-fflags", "+bitexact", str(HERE / name))


def patch_inflated_timeline(path: Path, seconds: int) -> None:
    """Makes the movie, track and edit-list durations claim <seconds> while the samples stay as they are
    (the live-recorder pathology of the Mac fixture live-recorded-inflated-duration.m4a)."""
    data = bytearray(path.read_bytes())

    def boxes(start: int, end: int):
        pos = start
        while pos + 8 <= end:
            size, kind = struct.unpack(">I4s", data[pos:pos + 8])
            if size < 8:
                return
            yield pos, size, kind
            pos += size

    movie_scale = None

    def walk(start: int, end: int) -> None:
        nonlocal movie_scale
        for pos, size, kind in boxes(start, end):
            body = pos + 8
            if kind in (b"moov", b"trak", b"edts"):
                walk(body, pos + size)
            elif kind == b"mvhd":
                version = data[body]
                if version == 0:
                    movie_scale = struct.unpack(">I", data[body + 12:body + 16])[0]
                    struct.pack_into(">I", data, body + 16, seconds * movie_scale)
                else:
                    movie_scale = struct.unpack(">I", data[body + 20:body + 24])[0]
                    struct.pack_into(">Q", data, body + 24, seconds * movie_scale)
            elif kind == b"tkhd":
                version = data[body]
                if version == 0:
                    struct.pack_into(">I", data, body + 20, seconds * movie_scale)
                else:
                    struct.pack_into(">Q", data, body + 28, seconds * movie_scale)
            elif kind == b"elst":
                version = data[body]
                count = struct.unpack(">I", data[body + 4:body + 8])[0]
                if count and version == 0:
                    struct.pack_into(">I", data, body + 8, seconds * movie_scale)
                elif count:
                    struct.pack_into(">Q", data, body + 8, seconds * movie_scale)

    walk(0, len(data))
    path.write_bytes(bytes(data))


def main() -> int:
    tone("tone.mp3", 2, "-c:a", "libmp3lame", "-b:a", "32k")
    tone("tone.m4a", 2, "-c:a", "aac", "-b:a", "32k")
    tone("tone.ogg", 2, "-c:a", "libvorbis", "-q:a", "0")
    tone("tone.opus", 2, "-c:a", "libopus", "-b:a", "16k", rate=48000)
    tone("tone.aiff", 1, "-c:a", "pcm_s16be", rate=16000)
    # mp4 with a tiny video track and audio; mp4 with video only.
    ffmpeg("-f", "lavfi", "-i", "color=c=black:s=16x16:r=5:d=2", "-f", "lavfi", "-i", TONE.format(d=2),
           "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "32k", "-ac", "1", "-shortest",
           "-map_metadata", "-1", "-fflags", "+bitexact", str(HERE / "tone-video.mp4"))
    ffmpeg("-f", "lavfi", "-i", "color=c=black:s=16x16:r=5:d=1", "-c:v", "libx264", "-pix_fmt", "yuv420p",
           "-map_metadata", "-1", "-fflags", "+bitexact", str(HERE / "video-only.mp4"))
    # 3 minutes of silence whose container claims 6 hours (spec 14 section 5.5).
    inflated = HERE / "inflated-6h.mp4"
    ffmpeg("-f", "lavfi", "-i", "anullsrc=r=16000:cl=mono", "-t", "180", "-c:a", "aac", "-b:a", "16k",
           "-map_metadata", "-1", "-fflags", "+bitexact", str(inflated))
    patch_inflated_timeline(inflated, 6 * 3600)
    # A broken file: the first half of the m4a (its index is lost).
    whole = (HERE / "tone-video.mp4").read_bytes()
    (HERE / "truncated.mp4").write_bytes(whole[: len(whole) // 2])
    return 0


if __name__ == "__main__":
    sys.exit(main())
