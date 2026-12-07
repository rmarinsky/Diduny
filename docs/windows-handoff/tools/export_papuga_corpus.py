"""Exports the PapugaKit wrong-layout typing corpus to shared/papuga/ for the Windows port (spec 13 section 2).

Usage (from the repo root, any OS, Python 3.9+, no packages):
    python docs/windows-handoff/tools/export_papuga_corpus.py [--check]

Reads   Packages/PapugaKit/Tests/PapugaKitTests/Fixtures/typing/corpus.json (the reviewed Mac oracle).
Writes  shared/papuga/corpus.json            every case, with Mac and Windows fields
        shared/papuga/convert-selection.json Ctrl+Shift x2 (Convert) cases derived from the corpus
--check  writes nothing; exits 1 when the files on disk differ from a fresh export (for CI).

The Mac file stays the source of truth. Never edit the exported files by hand: change the Mac
corpus (reviewed, see its README) and run this script again.
"""
import hashlib
import json
import os
import sys

ROOT = os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", ".."))
SOURCE = os.path.join(ROOT, "Packages", "PapugaKit", "Tests", "PapugaKitTests", "Fixtures", "typing", "corpus.json")
OUT_DIR = os.path.join(ROOT, "shared", "papuga")
SOURCE_REL = "Packages/PapugaKit/Tests/PapugaKitTests/Fixtures/typing/corpus.json"
TOOL_REL = "docs/windows-handoff/tools/export_papuga_corpus.py"

MAC_US = "com.apple.keylayout.US"
MAC_UK = "com.apple.keylayout.Ukrainian-PC"
WIN_US = "00000409"   # KLID US
WIN_UK = "00020422"   # KLID Ukrainian (Enhanced); spec 13 Q70 picks the reference layout

# US ANSI physical keys as Windows set-1 scan codes: unshifted and shifted characters.
US_KEYS = [
    (0x29, "`~"), (0x02, "1!"), (0x03, "2@"), (0x04, "3#"), (0x05, "4$"), (0x06, "5%"), (0x07, "6^"),
    (0x08, "7&"), (0x09, "8*"), (0x0A, "9("), (0x0B, "0)"), (0x0C, "-_"), (0x0D, "=+"),
    (0x10, "qQ"), (0x11, "wW"), (0x12, "eE"), (0x13, "rR"), (0x14, "tT"), (0x15, "yY"), (0x16, "uU"),
    (0x17, "iI"), (0x18, "oO"), (0x19, "pP"), (0x1A, "[{"), (0x1B, "]}"), (0x2B, "\\|"),
    (0x1E, "aA"), (0x1F, "sS"), (0x20, "dD"), (0x21, "fF"), (0x22, "gG"), (0x23, "hH"), (0x24, "jJ"),
    (0x25, "kK"), (0x26, "lL"), (0x27, ";:"), (0x28, "'\""),
    (0x2C, "zZ"), (0x2D, "xX"), (0x2E, "cC"), (0x2F, "vV"), (0x30, "bB"), (0x31, "nN"), (0x32, "mM"),
    (0x33, ",<"), (0x34, ".>"), (0x35, "/?"), (0x39, "  "),
]
STROKE = {}
for scan, pair in US_KEYS:
    STROKE.setdefault(pair[0], (scan, False))
    STROKE.setdefault(pair[1], (scan, True))

# Mac Ukrainian-PC types U+02BC on the US "\" key. Windows Ukrainian layouts put the apostrophe on the US "`" key
# (U+0027) [unverified on a real install; spec 13 Q70]. Every other key the corpus uses types the same character.
MAC_APOSTROPHE_KEY, WIN_APOSTROPHE_KEY = "\\", "`"
MAC_APOSTROPHE, WIN_APOSTROPHE = "ʼ", "'"

# Keys whose Ukrainian character is the same on Mac Ukrainian-PC and Windows Ukrainian (Enhanced and standard):
# letters, the letter-like punctuation keys, hyphen and space. Convert cases use only these.
_US = "qwertyuiop[]asdfghjkl;'zxcvbnm,."
_UK = "йцукенгшщзхїфівапролджєячсмитьбю"
UK_OF = dict(zip(_US, _UK))
UK_OF.update(zip('QWERTYUIOP{}ASDFGHJKL:"ZXCVBNM<>', _UK.upper()))
UK_OF.update({"-": "-", " ": " "})


def convert_text(keys):
    """What Convert types for US keys on the Ukrainian layout; None when a key is outside the shared table."""
    if any(ch not in UK_OF for ch in keys):
        return None
    return "".join(UK_OF[ch] for ch in keys)


def strokes(text):
    """Scan codes in hex, space-separated; "+" marks Shift held (for example "+22 17" = Shift+G, I)."""
    out = []
    for ch in text:
        if ch not in STROKE:
            raise SystemExit(f"no US ANSI key for {ch!r}")
        scan, shift = STROKE[ch]
        out.append(("+" if shift else "") + f"{scan:02X}")
    return " ".join(out)


def export():
    raw = open(SOURCE, "rb").read()
    cases = json.loads(raw.decode("utf-8"))
    ids = [c["id"] for c in cases]
    if len(ids) != len(set(ids)):
        raise SystemExit("duplicate case ids in the Mac corpus")

    out_cases, convert = [], []
    for c in cases:
        positive = c["expectedLayout"] == MAC_UK
        if c["expectedLayout"] not in (MAC_US, MAC_UK) or not c["keys"].endswith(" ") or not c["expectedText"].endswith(" "):
            raise SystemExit(f"{c['id']}: unexpected shape")
        win_keys = c["keys"].replace(MAC_APOSTROPHE_KEY, WIN_APOSTROPHE_KEY) if positive else c["keys"]
        win_text = c["expectedText"].replace(MAC_APOSTROPHE, WIN_APOSTROPHE)
        out_cases.append({
            "id": c["id"],
            "category": c["category"],
            # evaluator: one token through AutoFixWordEvaluator (keys minus the final space), as in
            # AutoFixTypingCorpusTests.check. continuation: typed as a run; system harness only.
            "layer": "continuation" if c["category"] == "continuous" else "evaluator",
            "expect": "replace" if positive else "keep",
            "macKeys": c["keys"],
            "macExpectedText": c["expectedText"],
            "macExpectedLayout": c["expectedLayout"],
            "winKeys": win_keys,
            "winStrokes": strokes(win_keys),
            "winExpectedText": win_text,
            "winExpectedLayout": WIN_UK if positive else WIN_US,
            "observationDelayMS": c["observationDelayMS"],
        })
        # Convert: a selection typed in en-US with Ukrainian intent, without the boundary space.
        # Only where the 1:1 key map gives the reviewed text: autofix keeps literal punctuation, Convert does not.
        if positive and convert_text(c["keys"]) == c["expectedText"]:
            convert.append({
                "id": "convert." + c["id"],
                "fromCorpus": c["id"],
                "selection": c["keys"][:-1],
                "sourceLayout": WIN_US,
                "expectedText": c["expectedText"][:-1],
                "expectedLayout": WIN_UK,
            })

    # Each Convert case also runs backwards (the selection is the Ukrainian text): doing Convert again restores it.
    convert += [{
        "id": k["id"] + ".back",
        "fromCorpus": k["fromCorpus"],
        "selection": k["expectedText"],
        "sourceLayout": WIN_UK,
        "expectedText": k["selection"],
        "expectedLayout": WIN_US,
    } for k in list(convert)]

    header = {
        "schemaVersion": 1,
        "generatedBy": TOOL_REL,
        "source": SOURCE_REL,
        "sourceSha256": hashlib.sha256(raw).hexdigest(),
        "layouts": {"mac": {"source": MAC_US, "target": MAC_UK}, "windows": {"source": WIN_US, "target": WIN_UK}},
    }
    corpus = dict(header, notes=(
        "keys are physical US ANSI keys, not text to paste. winStrokes = set-1 scan codes in hex, "+" = Shift held. "
        "layer=evaluator cases run through the ported AutoFixWordEvaluator with the token = winKeys minus its final "
        "space; expect=replace asserts the replacement (winExpectedText minus the space) and its layout; expect=keep "
        "asserts no automatic replacement (a proposal is allowed). layer=continuation cases run only in the "
        "interactive Windows harness. Windows differs from the Mac only on the Ukrainian apostrophe key (spec 13 Q70)."),
        cases=out_cases)
    convert_doc = dict(header, provenance=(
        "Derived from reviewed corpus cases whose keys type the same character on Mac Ukrainian-PC and Windows "
        "Ukrainian; the Mac Convert maps each key 1:1, so its output equals the corpus text. Not run on a Mac "
        "[unverified]; spec 13 Q71."),
        cases=convert)
    return {
        "corpus.json": json.dumps(corpus, ensure_ascii=False, indent=2) + "\n",
        "convert-selection.json": json.dumps(convert_doc, ensure_ascii=False, indent=2) + "\n",
    }, out_cases, convert


def main():
    files, cases, convert = export()
    check = "--check" in sys.argv[1:]
    stale = []
    for name, text in files.items():
        path = os.path.join(OUT_DIR, name)
        if check:
            # A Windows checkout may have CRLF (core.autocrlf); compare the content, not the line endings.
            current = open(path, encoding="utf-8", newline="").read().replace("\r\n", "\n") if os.path.exists(path) else None
            if current != text:
                stale.append(name)
        else:
            os.makedirs(OUT_DIR, exist_ok=True)
            with open(path, "w", encoding="utf-8", newline="\n") as f:
                f.write(text)
    by_layer = {}
    for c in cases:
        key = f"{c['layer']}/{c['expect']}"
        by_layer[key] = by_layer.get(key, 0) + 1
    print(f"cases {len(cases)}: " + ", ".join(f"{k} {v}" for k, v in sorted(by_layer.items())))
    print(f"convert cases {len(convert)}")
    if stale:
        print("stale: " + ", ".join(stale) + " (run the script without --check)")
        sys.exit(1)


if __name__ == "__main__":
    main()
