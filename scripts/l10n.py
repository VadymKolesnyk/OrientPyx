#!/usr/bin/env python3
"""Read and edit the OrientPyx UI strings (uk-UA.json + en-US.json) without opening the 3,5k-line files.

    python scripts/l10n.py get KEY [KEY ...]
    python scripts/l10n.py find REGEX [--keys] [--limit N]      # over keys and both texts, case-insensitive
    python scripts/l10n.py add KEY UK EN [--after KEY]
    python scripts/l10n.py add --json FILE                       # {"Key": ["uk", "en"]} or {"Key": {"uk": .., "en": ..}}; - = stdin
    python scripts/l10n.py set KEY [--uk TEXT] [--en TEXT]
    python scripts/l10n.py rm KEY [KEY ...]

The files keep their layout: one "key": "value" line per key, a blank line between groups. A new key goes into both
files right after the last key that shares the most leading dotted segments with it (Sheet.Status.X after the other
Sheet.Status.* keys); with no shared segment it starts a new group at the end. build/check-localization.py (the Stop
hook) still checks the two files are in sync.
"""
from __future__ import annotations

import argparse
import json
import re
import sys
from pathlib import Path

RES = Path(__file__).resolve().parent.parent / "src" / "OrientPyx.Localization" / "Resources"
LANGS = {"uk": RES / "uk-UA.json", "en": RES / "en-US.json"}
LINE = re.compile(r'^  ("(?:[^"\\]|\\.)*"): ("(?:[^"\\]|\\.)*"),?$')


class Resource:
    def __init__(self, path: Path):
        self.path = path
        self.lines = path.read_text(encoding="utf-8").split("\n")

    def entries(self) -> list[tuple[int, str, str]]:
        out = []
        for i, line in enumerate(self.lines):
            m = LINE.match(line)
            if m:
                out.append((i, json.loads(m.group(1)), json.loads(m.group(2))))
        return out

    def find(self, key: str) -> int | None:
        for i, k, _ in self.entries():
            if k == key:
                return i
        return None

    def get(self, key: str) -> str | None:
        for _, k, v in self.entries():
            if k == key:
                return v
        return None

    @staticmethod
    def render(key: str, value: str) -> str:
        return "  " + json.dumps(key, ensure_ascii=False) + ": " + json.dumps(value, ensure_ascii=False) + ","

    def set(self, key: str, value: str) -> None:
        i = self.find(key)
        if i is None:
            raise SystemExit(f"{key}: not in {self.path.name}")
        self.lines[i] = self.render(key, value)

    def insert(self, key: str, value: str, after: str | None) -> None:
        entries = self.entries()
        if after is not None:
            at = self.find(after)
            if at is None:
                raise SystemExit(f"--after {after}: not in {self.path.name}")
            self.lines.insert(at + 1, self.render(key, value))
            return
        segs = key.split(".")
        best, at = 0, None
        for i, k, _ in entries:
            n = 0
            for a, b in zip(segs, k.split(".")):
                if a != b:
                    break
                n += 1
            if n >= best and n > 0:
                best, at = n, i
        if at is not None:
            self.lines.insert(at + 1, self.render(key, value))
            return
        close = max(i for i, line in enumerate(self.lines) if line == "}")
        self.lines[close:close] = ["", self.render(key, value)]

    def remove(self, key: str) -> None:
        i = self.find(key)
        if i is None:
            raise SystemExit(f"{key}: not in {self.path.name}")
        del self.lines[i]
        # a group emptied this way leaves two blank lines (or a blank before the closing brace): drop one
        if 0 < i < len(self.lines) and self.lines[i - 1] == "" and self.lines[i] in ("", "}"):
            del self.lines[i - 1]

    def save(self) -> None:
        idx = [i for i, _, _ in self.entries()]
        for n, i in enumerate(idx):
            line = self.lines[i].rstrip(",")
            self.lines[i] = line if n == len(idx) - 1 else line + ","
        with open(self.path, "w", encoding="utf-8", newline="\n") as f:
            f.write("\n".join(self.lines))


def load() -> dict[str, Resource]:
    return {lang: Resource(path) for lang, path in LANGS.items()}


def save_all(res: dict[str, Resource]) -> None:
    for r in res.values():
        r.save()
    keys = {lang: {k for _, k, _ in r.entries()} for lang, r in res.items()}
    if keys["uk"] != keys["en"]:
        diff = sorted(keys["uk"] ^ keys["en"])
        print("WARNING: uk-UA and en-US differ in " + ", ".join(diff[:10]))
    else:
        print(f"OK: {len(keys['uk'])} keys, uk-UA and en-US in sync")


def short(text: str, limit: int = 200) -> str:
    return text if len(text) <= limit else text[: limit - 1] + "…"


def cmd_get(args, res):
    missing = False
    for key in args.keys:
        uk, en = res["uk"].get(key), res["en"].get(key)
        if uk is None and en is None:
            print(f"{key}: (missing)")
            missing = True
            continue
        print(key)
        print(f"  uk: {uk if uk is not None else '(missing)'}")
        print(f"  en: {en if en is not None else '(missing)'}")
    return 1 if missing else 0


def cmd_find(args, res):
    rx = re.compile(args.regex, re.IGNORECASE)
    en = {k: v for _, k, v in res["en"].entries()}
    hits = 0
    for _, key, uk in res["uk"].entries():
        e = en.get(key, "")
        if rx.search(key) or (not args.keys and (rx.search(uk) or rx.search(e))):
            hits += 1
            if hits > args.limit:
                continue
            if args.keys:
                print(key)
            else:
                print(key)
                print(f"  uk: {short(uk)}")
                print(f"  en: {short(e)}")
    if hits > args.limit:
        print(f"... {hits - args.limit} more (--limit)")
    if hits == 0:
        print("no match")
    return 0


def cmd_add(args, res):
    if args.json:
        text = sys.stdin.read() if args.json == "-" else Path(args.json).read_text(encoding="utf-8")
        items = []
        for key, value in json.loads(text).items():
            uk, en = (value["uk"], value["en"]) if isinstance(value, dict) else (value[0], value[1])
            items.append((key, uk, en))
    else:
        if not (args.key and args.uk is not None and args.en is not None):
            raise SystemExit("add KEY UK EN (or add --json FILE)")
        items = [(args.key, args.uk, args.en)]
    for key, _, _ in items:
        for lang, r in res.items():
            if r.find(key) is not None:
                raise SystemExit(f"{key}: already in {r.path.name} (use set)")
    after = args.after
    for key, uk, en in items:
        res["uk"].insert(key, uk, after)
        res["en"].insert(key, en, after)
        if after is not None:
            after = key   # a batch with --after stays in its order
    save_all(res)
    print("added " + ", ".join(k for k, _, _ in items))
    return 0


def cmd_set(args, res):
    if args.uk is None and args.en is None:
        raise SystemExit("set KEY --uk TEXT and/or --en TEXT")
    if args.uk is not None:
        res["uk"].set(args.key, args.uk)
    if args.en is not None:
        res["en"].set(args.key, args.en)
    save_all(res)
    return 0


def cmd_rm(args, res):
    for key in args.keys:
        for r in res.values():
            r.remove(key)
    save_all(res)
    print("removed " + ", ".join(args.keys))
    return 0


def main() -> int:
    for stream in (sys.stdout, sys.stderr):
        try:
            stream.reconfigure(encoding="utf-8")
        except AttributeError:
            pass
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = p.add_subparsers(dest="cmd", required=True)
    g = sub.add_parser("get"); g.add_argument("keys", nargs="+")
    f = sub.add_parser("find"); f.add_argument("regex"); f.add_argument("--keys", action="store_true")
    f.add_argument("--limit", type=int, default=30)
    a = sub.add_parser("add"); a.add_argument("key", nargs="?"); a.add_argument("uk", nargs="?"); a.add_argument("en", nargs="?")
    a.add_argument("--after"); a.add_argument("--json")
    s = sub.add_parser("set"); s.add_argument("key"); s.add_argument("--uk"); s.add_argument("--en")
    r = sub.add_parser("rm"); r.add_argument("keys", nargs="+")
    args = p.parse_args()
    res = load()
    return {"get": cmd_get, "find": cmd_find, "add": cmd_add, "set": cmd_set, "rm": cmd_rm}[args.cmd](args, res)


if __name__ == "__main__":
    sys.exit(main())
