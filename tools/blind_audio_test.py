"""Prepare a blind WAV comparison and reveal the result after a verdict."""

import argparse
from datetime import datetime, timezone
import json
import os
from pathlib import Path
import re
import secrets
import shutil
import struct
import sys
import time
import wave


def validate_wav(path):
    if not path.is_file():
        raise ValueError(f"WAV ファイルが見つかりません: {path}")
    try:
        with wave.open(str(path), "rb") as wav:
            remaining = wav.getnframes()
            frame_size = wav.getnchannels() * wav.getsampwidth()
            if remaining <= 0 or wav.getframerate() <= 0:
                raise ValueError(f"音声データまたはサンプルレートが無効です: {path}")
            while remaining:
                count = min(remaining, max(1, 1048576 // frame_size))
                if len(wav.readframes(count)) != count * frame_size:
                    raise ValueError(f"WAV データが途中で切れています: {path}")
                remaining -= count
    except (wave.Error, EOFError, struct.error, OverflowError) as exc:
        raise ValueError(f"破損または未対応の WAV 形式です: {path} ({exc})") from exc


def write_json(path, data):
    with path.open("w", encoding="utf-8") as stream:
        json.dump(data, stream, ensure_ascii=False, indent=2)
        stream.write("\n")


def shuffle(args):
    sources = {"before": args.before, "after": args.after}
    for path in sources.values():
        validate_wav(path)

    directory = args.out_dir
    directory.mkdir(parents=True, exist_ok=True)
    outputs = {letter: directory / f"blind_{letter}.wav" for letter in "AB"}
    key_path = directory / "answer_key.json"
    # Avoid overwriting source audio or mixing results from different trials.
    for path in (*outputs.values(), key_path, directory / "unblind_result.json"):
        if path.exists() or path.is_symlink():
            raise ValueError(f"既存の出力があります。別の出力先を指定してください: {path}")

    mapping = secrets.SystemRandom().choice([
        {"A": "before", "B": "after"},
        {"A": "after", "B": "before"},
    ])
    for letter, path in outputs.items():
        shutil.copyfile(sources[mapping[letter]], path)
    now = time.time_ns()
    for path in outputs.values():
        os.utime(path, ns=(now, now))
    write_json(key_path, {
        "label": args.label,
        "mapping": mapping,
        "sources": {side: str(path.resolve()) for side, path in sources.items()},
        "created_at_utc": datetime.now(timezone.utc).isoformat(),
    })
    print(outputs["A"], outputs["B"], key_path, sep="\n")
    print("判定確定まで answer_key.json を開かないでください")
    return 0


def unblind(args):
    if not args.verdict_file.is_file():
        raise ValueError(f"判定ファイルが見つかりません: {args.verdict_file}")
    verdict = args.verdict_file.read_text(encoding="utf-8-sig")
    if not verdict.strip():
        raise ValueError("判定ファイルが空です。")
    matches = re.findall(r"\bWINNER:\s*(A|B|TIE)\b", verdict, re.IGNORECASE)
    winners = {match.upper() for match in matches}
    if len(winners) != 1:
        raise ValueError("WINNER: A、WINNER: B、WINNER: TIE のいずれか一つを指定してください。")
    winner = winners.pop()

    key_path = args.out_dir / "answer_key.json"
    key = json.loads(key_path.read_text(encoding="utf-8-sig"))
    mapping = key.get("mapping") if isinstance(key, dict) else None
    if mapping not in ({"A": "before", "B": "after"}, {"A": "after", "B": "before"}):
        raise ValueError("answer_key.json の mapping が無効です。")
    side = "tie" if winner == "TIE" else mapping[winner]
    outcome = {"after": "IMPROVED", "tie": "TIE", "before": "REGRESSED"}[side]
    result = {"winner": winner, "actual_winner": side, "outcome": outcome, "mapping": mapping}
    result_path = args.out_dir / "unblind_result.json"
    if result_path.is_symlink() or (result_path.exists() and any(
        result_path.samefile(path) for path in (args.verdict_file, key_path)
    )):
        raise ValueError(f"結果の出力先が判定ファイルなどと競合しています: {result_path}")
    write_json(result_path, result)
    print(f"winner={winner} outcome={outcome} mapping={json.dumps(mapping)}")
    return 2 if outcome == "REGRESSED" else 0


def main():
    for stream in (sys.stdout, sys.stderr):
        if hasattr(stream, "reconfigure"):
            stream.reconfigure(encoding="utf-8", errors="backslashreplace")
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(required=True)
    prepare = commands.add_parser("shuffle")
    prepare.add_argument("--before", type=Path, required=True)
    prepare.add_argument("--after", type=Path, required=True)
    prepare.add_argument("--out-dir", type=Path, required=True)
    prepare.add_argument("--label", default="")
    prepare.set_defaults(run=shuffle)
    reveal = commands.add_parser("unblind")
    reveal.add_argument("--out-dir", type=Path, required=True)
    reveal.add_argument("--verdict-file", type=Path, required=True)
    reveal.set_defaults(run=unblind)
    args = parser.parse_args()
    try:
        return args.run(args)
    except (OSError, ValueError, RuntimeError) as exc:
        print(f"エラー: {exc}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())
