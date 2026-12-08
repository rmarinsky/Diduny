#!/usr/bin/env python3
import json
import subprocess
import sys
import tempfile
import unittest
import xml.etree.ElementTree as ET
from pathlib import Path


ROOT = Path(__file__).resolve().parents[1]
SCRIPT = ROOT / "scripts" / "release_highlights.py"
PAYLOAD = ROOT / "Diduny" / "Resources" / "ReleaseHighlights.json"
SPARKLE = "http://www.andymatuschak.org/xml-namespaces/sparkle"


class ReleaseHighlightsPipelineTests(unittest.TestCase):
    def test_render_and_appcast_upsert_share_curated_release(self):
        with tempfile.TemporaryDirectory() as directory:
            output = Path(directory)
            markdown = output / "2.2.0.md"
            appcast = output / "appcast.xml"
            appcast.write_text(
                '<?xml version="1.0" encoding="utf-8"?>\n'
                f'<rss version="2.0" xmlns:sparkle="{SPARKLE}"><channel>'
                "<title>Diduny Updates</title>"
                "<item><title>Version 2.1.0</title>"
                f"<sparkle:shortVersionString>2.1.0</sparkle:shortVersionString>"
                "<sparkle:releaseNotesLink> </sparkle:releaseNotesLink>"
                '<enclosure url="https://github.com/example/Diduny/releases/download/v2.1.0/Diduny-2.1.0.dmg" />'
                "</item></channel></rss>\n",
                encoding="utf-8",
            )

            self.run_script("render", str(PAYLOAD), str(markdown))
            payload = json.loads(PAYLOAD.read_text(encoding="utf-8"))
            rendered = markdown.read_text(encoding="utf-8")
            self.assertLess(rendered.index("## English"), rendered.index("## Українською"))
            for language in ("en", "uk"):
                self.assertIn(f"### {payload[language]['headline']}\n", rendered)
                for item in payload[language]["highlights"]:
                    self.assertIn(f"- {item}\n", rendered)

            arguments = (
                "upsert-appcast",
                str(appcast),
                "--version", "2.2.0",
                "--build-number", "102",
                "--download-url", "https://example.com/Diduny-2.2.0.dmg",
                "--signature", "signature",
                "--length", "123",
                "--release-notes-url", "https://example.com/release-notes/2.2.0.md",
                "--pub-date", "Mon, 03 Aug 2026 12:00:00 +0000",
            )
            self.run_script(*arguments)
            first_upsert = appcast.read_bytes()
            self.run_script(*arguments)
            self.assertEqual(appcast.read_bytes(), first_upsert)

            items = ET.parse(appcast).getroot().findall("channel/item")
            self.assertEqual(len(items), 2)
            item = next(
                item for item in items
                if item.findtext(f"{{{SPARKLE}}}shortVersionString") == "2.2.0"
            )
            self.assertIsNotNone(item)
            self.assertEqual(item.findtext(f"{{{SPARKLE}}}shortVersionString"), "2.2.0")
            self.assertEqual(
                item.findtext(f"{{{SPARKLE}}}releaseNotesLink"),
                "https://example.com/release-notes/2.2.0.md",
            )
            self.assertEqual(len(item.findall(f"{{{SPARKLE}}}criticalUpdate")), 1)
            previous_item = next(
                item for item in items
                if item.findtext(f"{{{SPARKLE}}}shortVersionString") == "2.1.0"
            )
            self.assertEqual(
                previous_item.findtext(f"{{{SPARKLE}}}releaseNotesLink"),
                "https://github.com/example/Diduny/releases/tag/v2.1.0",
            )

    def test_appcast_upsert_publishes_sparkle_delta_from_previous_build(self):
        with tempfile.TemporaryDirectory() as directory:
            appcast = Path(directory) / "appcast.xml"
            appcast.write_text(
                '<?xml version="1.0" encoding="utf-8"?>\n'
                f'<rss version="2.0" xmlns:sparkle="{SPARKLE}"><channel><title>Diduny Updates</title>'
                "</channel></rss>\n",
                encoding="utf-8",
            )
            arguments = (
                "upsert-appcast",
                str(appcast),
                "--version", "2.2.0",
                "--build-number", "102",
                "--download-url", "https://example.com/Diduny-2.2.0.dmg",
                "--signature", "signature",
                "--length", "123",
                "--release-notes-url", "https://example.com/release-notes/2.2.0.md",
                "--delta-url", "https://example.com/Diduny-2.2.0-101.delta",
                "--delta-from", "101",
                "--delta-signature", "delta-signature",
                "--delta-length", "45",
            )
            self.run_script(*arguments)
            self.run_script(*arguments)

            item = ET.parse(appcast).getroot().find("channel/item")
            deltas = item.findall(f"{{{SPARKLE}}}deltas/enclosure")
            self.assertEqual(len(deltas), 1)
            self.assertEqual(deltas[0].attrib, {
                "url": "https://example.com/Diduny-2.2.0-101.delta",
                f"{{{SPARKLE}}}version": "102",
                f"{{{SPARKLE}}}deltaFrom": "101",
                f"{{{SPARKLE}}}edSignature": "delta-signature",
                "length": "45",
                "type": "application/octet-stream",
            })
            self.assertEqual(item.find("enclosure").get("url"), "https://example.com/Diduny-2.2.0.dmg")

    def test_validate_rejects_malformed_curated_payload(self):
        with tempfile.TemporaryDirectory() as directory:
            payload = Path(directory) / "ReleaseHighlights.json"
            payload.write_text(
                '{"schemaVersion":1,"headline":" ","highlights":[]}',
                encoding="utf-8",
            )

            result = subprocess.run(
                [sys.executable, str(SCRIPT), "validate", str(payload)],
                cwd=ROOT,
                text=True,
                capture_output=True,
            )

            self.assertNotEqual(result.returncode, 0)
            self.assertIn("schemaVersion must be 2", result.stderr)

    def test_validate_requires_both_languages(self):
        with tempfile.TemporaryDirectory() as directory:
            payload = Path(directory) / "ReleaseHighlights.json"
            payload.write_text(
                '{"schemaVersion":2,"en":{"headline":"New","highlights":["One"]}}',
                encoding="utf-8",
            )

            result = subprocess.run(
                [sys.executable, str(SCRIPT), "validate", str(payload)],
                cwd=ROOT,
                text=True,
                capture_output=True,
            )

            self.assertNotEqual(result.returncode, 0)
            self.assertIn("uk must be an object", result.stderr)

    ARTICLE = (
        "=== UK ===\n---\nproduct: diduny\nversions: 2.25.0–2.28.0\nfeatures: clipboard\ntitle: Заголовок\nsummary: Підсумок.\n---\n\n"
        "Вступ.\n\n## Історія буфера\n\nТекст.\n\n<!-- media: gif | clipboard.gif | ⌥⌘H, вибір, вставка -->\n\n"
        "## Виправлення\n\n- Фікс (2.27.1)\n"
        "=== EN ===\n---\nproduct: diduny\nversions: 2.25.0–2.28.0\nfeatures: clipboard\ntitle: Title\nsummary: Summary.\n---\n\n"
        "Lead.\n\n## Clipboard history\n\nText.\n\n<!-- media: gif | clipboard.gif | ⌥⌘H, pick, paste -->\n\n## Fixes\n\n- Fix (2.27.1)\n"
    )

    def run_on_article(self, text, *arguments, gifs=("clipboard.gif",)):
        with tempfile.TemporaryDirectory() as directory:
            article = Path(directory) / "ReleaseArticle.md"
            article.write_text(text, encoding="utf-8")
            (Path(directory) / "release-article").mkdir()
            for name in gifs:
                (Path(directory) / "release-article" / name).write_bytes(b"GIF89a")
            result = subprocess.run(
                [sys.executable, str(SCRIPT), *[str(article) if a == "ARTICLE" else a for a in arguments]],
                cwd=ROOT,
                text=True,
                capture_output=True,
            )
            return result

    def test_validate_article_accepts_the_skill_format_for_its_version(self):
        self.assertEqual(self.run_on_article(self.ARTICLE, "validate-article", "ARTICLE").returncode, 0)
        result = self.run_on_article(self.ARTICLE, "validate-article", "ARTICLE", "--version", "2.28.0")
        self.assertEqual(result.returncode, 0, result.stderr)

    def test_validate_article_rejects_an_article_for_another_version(self):
        result = self.run_on_article(self.ARTICLE, "validate-article", "ARTICLE", "--version", "2.29.0")
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("not an article for 2.29.0", result.stderr)

    def test_validate_article_requires_a_media_slot_in_each_feature_section(self):
        text = self.ARTICLE.replace("<!-- media: gif | clipboard.gif | ⌥⌘H, pick, paste -->", "")
        result = self.run_on_article(text, "validate-article", "ARTICLE")
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("section 'Clipboard history' has no", result.stderr)

    def test_release_check_requires_a_gif_not_a_screenshot(self):
        text = self.ARTICLE.replace("<!-- media: gif | clipboard.gif | ⌥⌘H, pick, paste -->", "<!-- media: screenshot | the window -->")
        self.assertEqual(self.run_on_article(text, "validate-article", "ARTICLE").returncode, 0)
        result = self.run_on_article(text, "validate-article", "ARTICLE", "--version", "2.28.0")
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("needs <!-- media: gif", result.stderr)

    def test_release_check_requires_the_named_gif_files(self):
        result = self.run_on_article(self.ARTICLE, "validate-article", "ARTICLE", "--version", "2.28.0", gifs=())
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("clipboard.gif", result.stderr)

    def test_validate_article_requires_known_features(self):
        result = self.run_on_article(self.ARTICLE.replace("features: clipboard\n", "", 1), "validate-article", "ARTICLE")
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("needs a non-empty features", result.stderr)
        result = self.run_on_article(
            self.ARTICLE.replace("features: clipboard", "features: clipboard, teleport", 1), "validate-article", "ARTICLE"
        )
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("unknown features: teleport", result.stderr)
        result = self.run_on_article(self.ARTICLE.replace("features: clipboard", "features: ,,", 1), "validate-article", "ARTICLE")
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("features names no feature", result.stderr)

    def test_validate_article_rejects_repeated_front_matter_fields(self):
        text = self.ARTICLE.replace("features: clipboard\n", "features: clipboard\nfeatures: dictation\n", 1)
        result = self.run_on_article(text, "validate-article", "ARTICLE")
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("front matter repeats features", result.stderr)

    def test_validate_article_requires_both_languages(self):
        result = self.run_on_article(self.ARTICLE.split("=== EN ===")[0], "validate-article", "ARTICLE")
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("'=== EN ===' part", result.stderr)

    def test_gif_names_cannot_leave_the_release_article_folder(self):
        text = self.ARTICLE.replace("clipboard.gif", "../secret.gif")
        result = self.run_on_article(text, "article-gifs", "ARTICLE")
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("plain file name", result.stderr)

    def test_article_gifs_lists_the_named_gif(self):
        listed = self.run_on_article(self.ARTICLE, "article-gifs", "ARTICLE")
        self.assertTrue(listed.stdout.strip().endswith("release-article/clipboard.gif"))

    def test_repository_article_is_valid(self):
        self.assertEqual(self.run_on_article((ROOT / "ReleaseArticle.md").read_text(encoding="utf-8"), "validate-article", "ARTICLE").returncode, 0)

    def test_release_workflow_serializes_gh_pages_writers(self):
        workflow = (ROOT / ".github" / "workflows" / "release.yml").read_text(
            encoding="utf-8"
        )

        self.assertIn("  group: release\n", workflow)
        self.assertNotIn("group: release-${{ github.ref }}", workflow)

    def run_script(self, *arguments):
        subprocess.run(
            [sys.executable, str(SCRIPT), *arguments],
            cwd=ROOT,
            check=True,
            text=True,
            capture_output=True,
        )


if __name__ == "__main__":
    unittest.main()
