#!/usr/bin/env python3
"""Builds docs/windows-handoff/Diduny-Windows-Handoff.pdf from the handoff Markdown and screenshots.

Usage: python3 scripts/build_windows_handoff_pdf.py
Needs Google Chrome. Markdown and mermaid render in the page (marked + mermaid from jsDelivr).
"""
import json
import pathlib
import subprocess
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
HANDOFF = ROOT / "docs" / "windows-handoff"
SHOTS = HANDOFF / "screenshots"
OUT_HTML = HANDOFF / "build" / "handoff.html"
OUT_PDF = HANDOFF / "Diduny-Windows-Handoff.pdf"
CHROME = "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome"

PARTS = [
    HANDOFF / "README.md",
    HANDOFF / "DECISIONS.md",
    HANDOFF / "OPEN-QUESTIONS.md",
    *sorted((HANDOFF / "specs").glob("*.md")),
    SHOTS / "INDEX.md",
    ROOT / "windows" / "AGENTS.md",
]


def gallery() -> str:
    """One Markdown section with every screenshot, grouped by id."""
    lines = ["# Reference screenshots", ""]
    current = None
    for png in sorted(SHOTS.glob("*.png")):
        shot_id = png.name.split("--")[0]
        if shot_id != current:
            lines += ["", f"## {shot_id}", ""]
            current = shot_id
        lines.append(f"![{png.stem}](../screenshots/{png.name})")
    return "\n".join(lines)


def main() -> int:
    docs = []
    for part in PARTS:
        if not part.exists():
            print(f"missing: {part.relative_to(ROOT)}", file=sys.stderr)
            continue
        docs.append({"name": str(part.relative_to(ROOT)), "md": part.read_text(encoding="utf-8")})
    docs.append({"name": "screenshots", "md": gallery()})

    OUT_HTML.parent.mkdir(parents=True, exist_ok=True)
    OUT_HTML.write_text(TEMPLATE.replace("__DOCS__", json.dumps(docs, ensure_ascii=False).replace("</", "<\\/")), encoding="utf-8")
    subprocess.run(
        [CHROME, "--headless=new", "--disable-gpu", "--no-pdf-header-footer", "--virtual-time-budget=60000",
         "--run-all-compositor-stages-before-draw", f"--print-to-pdf={OUT_PDF}", OUT_HTML.as_uri()],
        check=True, capture_output=True,
    )
    print(f"{OUT_PDF.relative_to(ROOT)}: {OUT_PDF.stat().st_size // 1024} KB from {len(docs)} parts")
    return 0


TEMPLATE = """<!doctype html><html><head><meta charset="utf-8"><title>Diduny for Windows: handoff</title>
<script src="https://cdn.jsdelivr.net/npm/marked@12.0.2/marked.min.js"></script>
<script src="https://cdn.jsdelivr.net/npm/mermaid@10.9.1/dist/mermaid.min.js"></script>
<style>
@page{size:A4;margin:16mm 14mm}
body{font:10.5pt/1.5 -apple-system,"Segoe UI",Inter,sans-serif;color:#1D1D1F}
h1{font-size:20pt;color:#C42A4D;margin:0 0 8pt}h2{font-size:14pt;margin:16pt 0 6pt}h3{font-size:11.5pt}
.doc{page-break-after:always}.src{font-size:8pt;color:#63636A;margin-bottom:6pt}
table{border-collapse:collapse;width:100%;font-size:8.5pt;margin:6pt 0}th,td{border:1px solid #D9D9DE;padding:3pt 5pt;vertical-align:top;text-align:left}th{background:#EBEBEF}
code{font:8.5pt ui-monospace,Menlo,monospace;background:#EBEBEF;padding:0 3pt;border-radius:3pt}
pre{background:#F4F4F6;padding:6pt;border-radius:4pt;white-space:pre-wrap;font-size:8pt}pre code{background:none}
img{max-width:100%;max-height:120mm;display:block;margin:4pt 0 10pt;border:1px solid #D9D9DE;page-break-inside:avoid}
.cover{height:250mm;display:flex;flex-direction:column;justify-content:center}.cover h1{font-size:34pt}
</style></head><body>
<div class="doc cover"><h1>Diduny for Windows</h1><p>Handoff package: decisions, phase plan, specs, API contract, data model, design tokens, reference screenshots and the agent system.</p><p>Source: docs/windows-handoff/ in the Diduny repository.</p></div>
<div id="out"></div>
<script>
const docs = __DOCS__;
const out = document.getElementById('out');
for (const d of docs) {
  const el = document.createElement('div'); el.className = 'doc';
  el.innerHTML = '<div class="src">' + d.name + '</div>' + marked.parse(d.md);
  for (const c of el.querySelectorAll('code.language-mermaid')) {
    const div = document.createElement('div'); div.className = 'mermaid'; div.textContent = c.textContent;
    c.parentElement.replaceWith(div);
  }
  out.appendChild(el);
}
mermaid.initialize({startOnLoad:false, theme:'neutral'});
mermaid.run();
</script></body></html>"""

if __name__ == "__main__":
    sys.exit(main())
