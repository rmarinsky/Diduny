#!/usr/bin/env python3
"""Reduces a `sample` call tree (docs/specs/perf/00-README.md section 2.3, item 5).

Prints `busy_main_samples=<n>` (main-thread samples not waiting in mach_msg /
__CFRunLoopServiceMachPort) and `top_frames=<frame:count;...>`: the 20 frames of the app's own image
with the highest sample counts on the main thread.

usage: reduce_sample.py <sample.txt> <image name, e.g. "Diduny DEV">
"""
import re
import sys

WAIT_MARKERS = ("mach_msg", "__CFRunLoopServiceMachPort")
# The outermost frames hold every main-thread sample, waits included: they say nothing.
SKIPPED_FRAMES = ("__debug_main_executable_dylib_entry_point", "DidunyApp.$main()", "main")
LINE = re.compile(r"^(?P<indent>[\s+!:|]*)(?P<count>\d+)\s+(?P<frame>.+?)\s+\(in (?P<image>[^)]+)\)")


def main():
    if len(sys.argv) != 3:
        print("usage: reduce_sample.py <sample.txt> <image>", file=sys.stderr)
        return 2
    path, image = sys.argv[1], sys.argv[2]
    try:
        lines = open(path, encoding="utf-8", errors="replace").read().splitlines()
    except OSError as error:
        print(f"cannot read {path}: {error}", file=sys.stderr)
        return 2
    in_main = False
    main_total = 0
    waiting = 0
    frames = {}
    wait_indent = None  # indent of the wait frame being counted; deeper lines are inside it
    for line in lines:
        if line.startswith("Call graph:"):
            continue
        stripped = line.strip()
        if "Thread_" in stripped and ("DispatchQueue" in stripped or "com.apple" in stripped or stripped.split()[0].isdigit()):
            # A thread header: "<count> Thread_1234   DispatchQueue_1: com.apple.main-thread  (serial)"
            in_main = "com.apple.main-thread" in stripped
            if in_main:
                head = re.match(r"\s*(\d+)\s+Thread_", line)
                if head:
                    main_total = int(head.group(1))
                wait_indent = None
            continue
        if not stripped or stripped.startswith(("Total number in stack", "Sort by top of stack", "Binary Images")):
            if stripped.startswith(("Total number in stack", "Binary Images")):
                in_main = False
            continue
        if not in_main:
            continue
        match = LINE.match(line)
        if not match:
            continue
        count = int(match.group("count"))
        frame = match.group("frame")
        indent = len(match.group("indent"))
        if wait_indent is not None and indent <= wait_indent:
            wait_indent = None  # left the counted wait frame: a sibling path starts
        if wait_indent is None and any(marker in frame for marker in WAIT_MARKERS):
            # The outermost wait frame on each path (a run loop can wait at two call sites); deeper ones are inside it.
            waiting += count
            wait_indent = indent
        # Debug builds keep the app's code in "<name>.debug.dylib".
        if match.group("image") in (image, image + ".debug.dylib"):
            name = re.sub(r"\s+\+\s+\d+.*$", "", frame)
            name = re.sub(r"\s*\[0x[0-9a-f]+\]$", "", name)
            if name.endswith(SKIPPED_FRAMES) or name in SKIPPED_FRAMES:
                continue
            frames[name] = max(frames.get(name, 0), count)
    busy = max(0, main_total - waiting)
    top = sorted(frames.items(), key=lambda item: -item[1])[:20]
    print(f"busy_main_samples={busy}")
    print("top_frames=" + ";".join(f"{name.replace(';', ',')}:{count}" for name, count in top))
    return 0


if __name__ == "__main__":
    sys.exit(main())
