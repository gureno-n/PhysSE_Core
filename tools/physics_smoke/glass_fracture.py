"""Replay the recovered glass regression scene through the real MCP renderer."""
import argparse
import math
import json
from pathlib import Path
import tempfile
import wave

from mcp_smoke import Mcp

FIXTURE = Path(__file__).resolve().parent / "fixtures" / "glass_fracture_regression.json"


def window_rms(wav, start, stop):
    first = round(start * wav.getframerate())
    count = round(stop * wav.getframerate()) - first
    wav.setpos(min(first, wav.getnframes()))
    data = wav.readframes(count)
    width = wav.getsampwidth()
    # A truncated tail is padded with silence for a consistent window.
    total = sum(int.from_bytes(data[i:i + width], "little", signed=True) ** 2
                for i in range(0, len(data), width))
    return math.sqrt(total / (count * wav.getnchannels())) / (2 ** (width * 8 - 1))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("dll", type=lambda value: str(Path(value).resolve()))
    args = parser.parse_args()
    call = json.loads(FIXTURE.read_text(encoding="utf-8"))
    with tempfile.TemporaryDirectory() as output:
        root = Path(output)
        with Mcp(args.dll, root) as mcp:
            result = mcp.tool(call["name"], call["arguments"])["files"][0]
            assert result["paramsSummary"]["bodyAMaterial"] == "Glass", result
            assert result["paramsSummary"]["willCollideNaturally"], result
            assert not result["isSilent"] and not result["clipped"], result
            wav_path = root / call["arguments"]["outputPath"]
            with wave.open(str(wav_path), "rb") as wav:
                rise = window_rms(wav, 0.00, 0.05)
                debris_window = window_rms(wav, 0.10, 0.30)
                late = window_rms(wav, 0.60, 1.20)
            # Distinguish an actual break with an audible short tail from either
            # a muted output or the long, still-ringing intact plate.
            assert rise > 0.001, rise
            assert debris_window > 0.005 * rise, (rise, debris_window)
            assert late < 0.01 * rise, (rise, late)
            print("PASS recovered glass regression:", rise, debris_window, late)


if __name__ == "__main__":
    main()
