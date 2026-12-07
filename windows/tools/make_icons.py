"""Builds the Windows .ico files from the Mac image assets.

Run from the repo root:  python windows/tools/make_icons.py
- Diduny.ico: the app icon (AppIcon.appiconset), frames 16-256.
- tray-idle.ico: the tray brand mark (MenuBarIcon.imageset, the Mac menu bar image), frames 16, 20, 24, 32, 40, 48
  (shared/tokens.json trayIcon.pxPerScale). The light/dark taskbar and high-contrast sets are P1 work.
"""
from pathlib import Path

from PIL import Image

ROOT = Path(__file__).resolve().parents[2]
ASSETS = ROOT / "Diduny" / "Resources" / "Assets.xcassets"
OUT = ROOT / "windows" / "src" / "Diduny.Win" / "Assets"


def save_ico(source: Path, target: Path, sizes: list[int]) -> None:
    image = Image.open(source).convert("RGBA")
    image.save(target, format="ICO", sizes=[(s, s) for s in sizes])
    print(f"{target.relative_to(ROOT)}: {sizes}")


OUT.mkdir(parents=True, exist_ok=True)
save_ico(ASSETS / "AppIcon.appiconset" / "icon_512x512@2x.png", OUT / "Diduny.ico", [16, 20, 24, 32, 40, 48, 64, 256])
save_ico(ASSETS / "MenuBarIcon.imageset" / "menubar_icon@2x.png", OUT / "tray-idle.ico", [16, 20, 24, 32, 40, 48])
