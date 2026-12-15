"""Launches a Debug build with its own bundle ID (see screenshots/INDEX.md) with UI-test fixtures and
captures its windows with screencapture. "Diduny DEV" ignores the fixtures.
Usage: python3 capture.py <Diduny Capture.app> <out dir> [group ...]"""
import json, os, subprocess, sys, time

TOOLS = os.path.dirname(os.path.abspath(__file__))
APP = os.path.join(sys.argv[1], "Contents/MacOS", os.path.splitext(os.path.basename(sys.argv[1].rstrip("/")))[0])
OUT = sys.argv[2]
GROUPS = set(sys.argv[3:])
os.makedirs(OUT, exist_ok=True)

STD = ("--ui-testing-signed-in --ui-testing-quota=available --ui-testing-stub-engines --ui-testing-stub-paste "
       "--ui-testing-fixed-clock=2026-11-06T10:00:00Z --ui-testing-command-panel-pinned --ui-testing-power=ac "
       "--ui-testing-parakeet=downloaded --ui-testing-whisper-models=ggml-large-v3-turbo:active "
       "--ui-testing-elevenlabs-key=absent --ui-testing-apple-speech=available --ui-testing-input-bridge "
       "--ui-testing-probe --ui-testing-reduce-motion").split()
SEED = json.dumps({"defaults": {"edgePanelDockEdge": "right", "recordingFeedbackSurface": "compactPanel"}})
TITLES = {"History": "Історія", "Translate": "Перекласти"}

# (group, id, open target, extra args, rule, onboarding completed, bridge commands)
T = []
for sid, target, extra in [
    ("settings.overview", "overview", []), ("recordings.list", "recordings", []), ("settings.notes", "notes", []),
    ("settings.clipboard", "clipboard", ["--ui-testing-clipboard=sample"]), ("settings.vocabulary", "vocabulary", []),
    ("settings.general", "general", []), ("settings.modes", "modes", []), ("settings.modes-meeting", "modes.meeting", []),
    ("settings.languages", "languages", []), ("settings.typing", "typing", []), ("settings.typing-test", "typingTest", []),
    ("settings.meetings", "meetings", []),
    ("settings.audio", "audioDictation", ["--ui-testing-audio-devices=Test Mic A,Test Mic B"]),
    ("settings.models", "models", []), ("settings.benchmark", "benchmark", []), ("settings.providers", "providers", []),
    ("settings.account", "account", []), ("settings.about", "about", []),
]:
    T.append(("main", sid, "settings." + target, extra, "main", True, []))
T += [
    ("panel", "panel.tab", None, [], "tab", True, []),
    ("panel", "panel.home", "commandPanel.home", [], "panel", True, []),
    ("panel", "panel.prompt", "commandPanel.prompt", [], "panel", True, []),
]
for lid, target in [("live.dictation", "dictation"), ("live.translation", "dictationTranslation"),
                    ("live.meeting.cloud", "meeting.cloudLive"), ("live.meeting.local", "meeting.localLive"),
                    ("live.meeting.record-only", "meeting.recordOnly"), ("live.meeting-translation", "meetingTranslation")]:
    T.append(("live", lid, "livePanel." + target, ["--ui-testing-transcript-emit=4"], "panel", True, []))
T += [
    ("onboarding", "onboarding.welcome", "onboarding", [], "largest", False, []),
    ("onboarding", "onboarding.sign-in", "onboarding.signIn", ["--ui-testing-signed-out"], "largest", False, []),
    ("signedout", "onboarding.sign-in", "onboarding.signIn", ["--ui-testing-signed-out"], "largest", False, []),
    ("onboarding", "onboarding.sign-in-done", "onboarding.signIn", [], "largest", False, []),
    ("onboarding", "onboarding.ready", "onboarding.ready", [], "largest", False, []),
    ("other", "palette.history", None, [], "named:History", True, [{"cmd": "hotkey", "keys": "cmd+opt+h"}]),
    ("other", "translate.window", None, [], "named:Translate", True,
     [{"cmd": "selection.set", "text": "Good morning, let's start the review."}, {"cmd": "hotkey", "keys": "cmd+opt+t"}]),
    ("other", "typing.hint", None, ["--ui-testing-typing-hints=200,1200"], "hints", True, []),
]

def windows(pid):
    out = subprocess.run([os.path.join(TOOLS, "wins"), str(pid)], capture_output=True, text=True).stdout
    rows = []
    for line in out.splitlines():
        p = line.split(" ", 6)
        rows.append(dict(id=p[0], layer=int(p[1]), x=int(p[2]), y=int(p[3]), w=int(p[4]), h=int(p[5]), name=(p[6] if len(p) > 6 else "").strip()))
    return rows

def pick(rule, rows, lang):
    big = [r for r in rows if r["w"] > 40 and r["h"] > 40]
    if rule == "main":
        return [r for r in big if r["name"] == "Diduny"][:1]
    if rule == "tab":
        return [r for r in rows if r["layer"] > 0 and r["w"] <= 40 and r["h"] > 20][:1]
    if rule == "panel":
        c = [r for r in big if r["name"] != "Diduny" and r["layer"] > 0]
        return sorted(c, key=lambda r: -r["w"] * r["h"])[:1]
    if rule == "largest":
        return sorted(big, key=lambda r: -r["w"] * r["h"])[:1]
    if rule.startswith("named:"):
        title = rule[6:]
        title = TITLES[title] if lang == "uk" else title
        return [r for r in big if r["name"] == title][:1]
    if rule == "hints":
        return sorted([r for r in big if r["name"] != "Diduny" and r["w"] < 900], key=lambda r: r["y"])
    return []

for appearance in ["light", "dark"]:
    for lang in ["en", "uk"]:
        for group, sid, target, extra, rule, done, bridge in T:
            if GROUPS and group not in GROUPS:
                continue
            args = [APP, "-AppleLanguages", f"({lang})", "-AppleLocale", "uk_UA" if lang == "uk" else "en_US",
                    "-proxyBaseURL", "http://127.0.0.1:9", "-SUEnableAutomaticChecks", "NO", "--ui-testing-reset"]
            args += ["-NSRequiresAquaSystemAppearance", "YES"] if appearance == "light" else ["-AppleInterfaceStyle", "Dark"]
            if done:
                args += ["-onboarding.completed", "YES", "-onboarding.version", "1"]
            std = [f for f in STD if not (f == "--ui-testing-signed-in" and "--ui-testing-signed-out" in extra)]
            args += std + extra + ([f"--ui-testing-open={target}"] if target else [])
            proc = subprocess.Popen(args, env={**os.environ, "DIDUNY_UI_TEST_SEED": SEED},
                                    stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
            time.sleep(5)
            for seq, cmd in enumerate(bridge, 1):
                subprocess.run([os.path.join(TOOLS, "bridge"), json.dumps({**cmd, "seq": seq})])
                time.sleep(1)
            if bridge:
                time.sleep(2)
            chosen = pick(rule, windows(proc.pid), lang)
            if not chosen:
                print(f"MISSING {sid} {appearance} {lang}: {windows(proc.pid)}", flush=True)
            for i, w in enumerate(chosen, 1):
                name = sid + (f".{i}" if rule == "hints" else "")
                path = os.path.join(OUT, f"{name}--{appearance}--{lang}.png")
                subprocess.run(["screencapture", "-x", "-o", f"-l{w['id']}", path])
                print(f"WROTE {os.path.basename(path)} {w['w']}x{w['h']}", flush=True)
            proc.terminate()
            proc.wait(timeout=10)
            time.sleep(0.5)
