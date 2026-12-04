#!/usr/bin/env python3
import argparse
import datetime
import html
import json
import re
import xml.etree.ElementTree as ET
from pathlib import Path


SPARKLE = "http://www.andymatuschak.org/xml-namespaces/sparkle"
ET.register_namespace("sparkle", SPARKLE)


LANGUAGES = (("en", "English"), ("uk", "Українською"))


def validate_entry(entry, language):
    if not isinstance(entry, dict):
        raise ValueError(f"{language} must be an object with headline and highlights")
    headline = entry.get("headline")
    highlights = entry.get("highlights")
    if not isinstance(headline, str) or not headline.strip():
        raise ValueError(f"{language}.headline must be a non-empty string")
    if not isinstance(highlights, list) or not 1 <= len(highlights) <= 3:
        raise ValueError(f"{language}.highlights must contain one to three items")
    if any(not isinstance(item, str) or not item.strip() for item in highlights):
        raise ValueError(f"every {language} highlight must be a non-empty string")


def load_payload(path):
    payload = json.loads(Path(path).read_text(encoding="utf-8"))
    if type(payload.get("schemaVersion")) is not int or payload["schemaVersion"] != 2:
        raise ValueError("schemaVersion must be 2")
    for language, _ in LANGUAGES:
        validate_entry(payload.get(language), language)
    return payload


def render_markdown(payload):
    sections = []
    for language, title in LANGUAGES:
        entry = payload[language]
        sections.append(
            f"## {title}\n\n### {entry['headline']}\n\n"
            + "".join(f"- {item}\n" for item in entry["highlights"])
        )
    return "\n".join(sections)


def render(arguments):
    payload = load_payload(arguments.input)
    output = Path(arguments.output)
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(render_markdown(payload), encoding="utf-8")


ARTICLE_SECTIONS_WITHOUT_MEDIA = {"виправлення", "як оновитися", "fixes", "how to update"}
GIF_NAME = re.compile(r"[a-z0-9][a-z0-9.-]*\.gif")
MEDIA_SLOT = re.compile(r"<!--\s*media:\s*(\w+)\s*\|\s*([^|]*?)\s*(?:\|\s*(.*?)\s*)?-->")


def article_parts(path):
    """Return [(language, front matter fields, body)] of the release-article skill format."""
    text = Path(path).read_text(encoding="utf-8")
    match = re.search(r"^=== UK ===\n(.*?)^=== EN ===\n(.*)", text, re.S | re.M)
    if match is None:
        raise ValueError("the article must have an '=== UK ===' part and then an '=== EN ===' part")
    parts = []
    for language, part in (("uk", match.group(1)), ("en", match.group(2))):
        front = re.match(r"\s*---\n(.*?)\n---\n", part, re.S)
        if front is None:
            raise ValueError(f"{language}: the article must start with a --- front matter block")
        fields = dict(re.findall(r"^(\w+):\s*(.*?)\s*$", front.group(1), re.M))
        parts.append((language, fields, part[front.end():]))
    return parts


def article_gifs(path):
    """GIF files that the article's media slots name, in the release-article/ folder next to it."""
    folder = Path(path).parent / "release-article"
    names = {slot[1] for _, _, body in article_parts(path) for slot in MEDIA_SLOT.findall(body)
             if slot[0] == "gif" and slot[1].endswith(".gif")}
    # The release uploads these files and the preview publishes them: plain names, no links out of the folder.
    for name in names:
        if not GIF_NAME.fullmatch(name) or (folder / name).is_symlink():
            raise ValueError(f"GIF '{name}' must be a plain file name in release-article/ (a-z, 0-9, '-', '.')")
    return [folder / name for name in sorted(names)]


def validate_article(arguments):
    """Check the release-article skill format. With --version, also check that the article is for
    that version and that each feature section shows a GIF from release-article/."""
    for language, fields, body in article_parts(arguments.input):
        for name in ("product", "versions", "title", "summary"):
            if not fields.get(name):
                raise ValueError(f"{language}: front matter needs a non-empty {name}")
        if len(fields["title"]) > 70:
            raise ValueError(f"{language}: title is longer than 70 characters")
        if len(fields["summary"]) > 160:
            raise ValueError(f"{language}: summary is longer than 160 characters")
        last = re.split(r"\s*[–-]\s*", fields["versions"])[-1]
        if arguments.version and last != arguments.version:
            raise ValueError(f"{language}: versions is '{fields['versions']}', not an article for {arguments.version}")
        sections = re.split(r"^## ", body, flags=re.M)[1:]
        if not sections:
            raise ValueError(f"{language}: the article has no ## sections")
        for section in sections:
            heading = section.splitlines()[0].strip()
            if heading.lower() in ARTICLE_SECTIONS_WITHOUT_MEDIA:
                continue
            slots = MEDIA_SLOT.findall(section)
            if not slots:
                raise ValueError(f"{language}: section '{heading}' has no <!-- media: ... --> slot")
            if arguments.version and not any(kind == "gif" and name.endswith(".gif") for kind, name, _ in slots):
                raise ValueError(f"{language}: section '{heading}' needs <!-- media: gif | <name>.gif | ... -->")
    if arguments.version:
        missing = [str(gif) for gif in article_gifs(arguments.input) if not gif.is_file()]
        if missing:
            raise ValueError("the article names GIFs that are not in the PR: " + ", ".join(missing))


def print_article_gifs(arguments):
    for gif in article_gifs(arguments.input):
        if gif.is_file():
            print(gif)


def markdown_html(body, gif_src):
    """The Markdown subset of the skill, as the blog on rmarinsky.com.ua renders it."""
    def inline(value):
        value = html.escape(value)
        value = re.sub(r"\*\*(.+?)\*\*", r"<strong>\1</strong>", value)
        return re.sub(r"`([^`]+)`", r"<code>\1</code>", value)

    out, in_list = [], False
    for raw in body.splitlines():
        line = raw.strip()
        slot = MEDIA_SLOT.fullmatch(line)
        if line.startswith(("- ", "* ")):
            if not in_list:
                out.append("<ul>")
                in_list = True
            out.append(f"<li>{inline(line[2:])}</li>")
            continue
        if in_list:
            out.append("</ul>")
            in_list = False
        if slot:
            kind, name, what = slot.groups()
            src = gif_src(name) if kind == "gif" else None
            if src:
                out.append(f'<img class="media" src="{html.escape(src)}" alt="">')
            else:
                out.append(f'<div class="slot"><b>{html.escape(kind)} {html.escape(name)}</b> {html.escape(what or "")}</div>')
        elif line.startswith("#"):
            out.append(f"<h2>{inline(line.lstrip('#').strip())}</h2>")
        elif line:
            out.append(f"<p>{inline(line)}</p>")
    if in_list:
        out.append("</ul>")
    return "\n".join(out)


PREVIEW_STYLE = """
@font-face{font-family:"Fixel Display";src:url(https://rmarinsky.com.ua/fonts/FixelDisplay-Bold.woff2) format("woff2");font-weight:700}
@font-face{font-family:"Fixel Text";src:url(https://rmarinsky.com.ua/fonts/FixelText-Regular.woff2) format("woff2");font-weight:400}
@font-face{font-family:"Fixel Text";src:url(https://rmarinsky.com.ua/fonts/FixelText-SemiBold.woff2) format("woff2");font-weight:600}
:root{color-scheme:light dark;--bg:#fff8ee;--bg2:#efe2d3;--ink:#17130f;--mute:#665c53;--line:rgb(44 34 25/13%);--tone:#c42a4d}
@media(prefers-color-scheme:dark){:root{--bg:#17130f;--bg2:#221c17;--ink:#f3e7d8;--mute:#b9ab9c;--line:rgb(243 231 216/16%)}}
*{box-sizing:border-box}
body{margin:0;background:var(--bg);color:var(--ink);font:17px/1.65 "Fixel Text",system-ui,sans-serif}
.note{background:var(--tone);color:#fff;padding:10px max(5vw,16px);font-size:14px}
.wrap{max-width:760px;margin:0 auto}
.eyebrow{color:var(--mute);font-size:14px}
h1{font:700 clamp(32px,5vw,52px)/1.08 "Fixel Display",sans-serif;margin:8px 0 12px}
.lead{color:var(--mute);font-size:19px;margin:0}
main{padding:40px max(5vw,16px) 72px}
article{display:grid;gap:14px}
article+article{margin-top:72px;padding-top:40px;border-top:1px solid var(--line)}
article h2{font:700 26px/1.2 "Fixel Display",sans-serif;margin:22px 0 0}
article p,article ul{margin:0}
article ul{padding-left:20px;display:grid;gap:8px}
code{font-size:.9em}
.media{display:block;width:100%;height:auto;border-radius:10px;border:1px solid var(--line)}
.slot{border:2px dashed var(--tone);border-radius:10px;padding:14px 16px;font-size:15px;color:var(--mute)}
.slot b{color:var(--tone)}
"""


def render_article_preview(arguments):
    """A page that looks like the blog post, with the GIFs from release-article/, for the release PR."""
    validate_article(argparse.Namespace(input=arguments.input, version=None))
    out = Path(arguments.output)
    out.mkdir(parents=True, exist_ok=True)
    available = {gif.name for gif in article_gifs(arguments.input) if gif.is_file()}
    for gif in article_gifs(arguments.input):
        if gif.is_file():
            (out / gif.name).write_bytes(gif.read_bytes())
    gif_src = lambda name: name if name in available else None
    articles = []
    for language, fields, body in article_parts(arguments.input):
        label = "Українською" if language == "uk" else "English"
        articles.append(
            f'<article lang="{language}"><div class="eyebrow">{label} · {html.escape(fields["versions"])}</div>'
            f'<h1>{html.escape(fields["title"])}</h1><p class="lead">{html.escape(fields["summary"])}</p>'
            f"{markdown_html(body, gif_src)}</article>"
        )
    (out / "index.html").write_text(
        '<!doctype html><html lang="uk"><head><meta charset="utf-8">'
        '<meta name="viewport" content="width=device-width,initial-scale=1"><meta name="robots" content="noindex">'
        f"<title>Preview: {html.escape(article_parts(arguments.input)[0][1]['title'])}</title><style>{PREVIEW_STYLE}</style></head><body>"
        f'<div class="note">Preview of the blog article for {html.escape(arguments.label)}. It is not published.</div>'
        f'<main><div class="wrap">{"".join(articles)}</div></main></body></html>',
        encoding="utf-8",
    )


def set_text(parent, tag, value):
    element = parent.find(tag)
    if element is None:
        element = ET.SubElement(parent, tag)
    element.text = value


def ensure_release_notes_links(channel):
    release_notes_tag = f"{{{SPARKLE}}}releaseNotesLink"
    for item in channel.findall("item"):
        existing_link = item.find(release_notes_tag)
        if existing_link is not None and (existing_link.text or "").strip():
            continue
        enclosure = item.find("enclosure")
        download_url = enclosure.get("url") if enclosure is not None else None
        match = re.match(
            r"^(https://github\.com/[^/]+/[^/]+)/releases/download/([^/]+)/",
            download_url or "",
        )
        if match is None:
            raise ValueError("every appcast item must have a release notes link")
        set_text(item, release_notes_tag, f"{match.group(1)}/releases/tag/{match.group(2)}")


def upsert_appcast(arguments):
    if not re.fullmatch(r"\d+\.\d+\.\d+", arguments.version):
        raise ValueError("version must use major.minor.patch")
    if not arguments.build_number.isdigit() or not arguments.length.isdigit():
        raise ValueError("build number and length must be positive integers")

    appcast = Path(arguments.appcast)
    tree = ET.parse(appcast)
    channel = tree.getroot().find("channel")
    if channel is None:
        raise ValueError("appcast is missing its channel")

    version_tag = f"{{{SPARKLE}}}shortVersionString"
    item = next(
        (candidate for candidate in channel.findall("item")
         if candidate.findtext(version_tag) == arguments.version),
        None,
    )
    if item is None:
        item = ET.SubElement(channel, "item")
        ET.SubElement(item, "title")
        ET.SubElement(item, "pubDate").text = arguments.pub_date or datetime.datetime.now(
            datetime.timezone.utc
        ).strftime("%a, %d %b %Y %H:%M:%S %z")

    set_text(item, "title", f"Version {arguments.version}")
    set_text(item, f"{{{SPARKLE}}}version", arguments.build_number)
    set_text(item, version_tag, arguments.version)
    set_text(item, f"{{{SPARKLE}}}releaseNotesLink", arguments.release_notes_url)
    set_text(item, f"{{{SPARKLE}}}minimumSystemVersion", "14.0")
    # Every release is mandatory: Sparkle hides "Skip This Version" and "Remind Me Later".
    set_text(item, f"{{{SPARKLE}}}criticalUpdate", None)

    enclosure = item.find("enclosure")
    if enclosure is None:
        enclosure = ET.SubElement(item, "enclosure")
    enclosure.attrib = {
        "url": arguments.download_url,
        f"{{{SPARKLE}}}edSignature": arguments.signature,
        "length": arguments.length,
        "type": "application/octet-stream",
    }

    deltas_tag = f"{{{SPARKLE}}}deltas"
    for stale in item.findall(deltas_tag):
        item.remove(stale)
    if arguments.delta_url:
        if not arguments.delta_from.isdigit() or not arguments.delta_length.isdigit():
            raise ValueError("delta source build and length must be positive integers")
        ET.SubElement(ET.SubElement(item, deltas_tag), "enclosure", {
            "url": arguments.delta_url,
            f"{{{SPARKLE}}}version": arguments.build_number,
            f"{{{SPARKLE}}}deltaFrom": arguments.delta_from,
            f"{{{SPARKLE}}}edSignature": arguments.delta_signature,
            "length": arguments.delta_length,
            "type": "application/octet-stream",
        })

    ensure_release_notes_links(channel)

    ET.indent(tree, space="  ")
    tree.write(appcast, encoding="utf-8", xml_declaration=True)


def build_parser():
    parser = argparse.ArgumentParser(description="Validate and publish Diduny release highlights")
    commands = parser.add_subparsers(dest="command", required=True)

    validate = commands.add_parser("validate")
    validate.add_argument("input")
    validate.set_defaults(handler=lambda arguments: load_payload(arguments.input))

    article = commands.add_parser("validate-article")
    article.add_argument("input")
    article.add_argument("--version", help="release check: the article is for this version and shows its GIFs")
    article.set_defaults(handler=validate_article)

    gifs = commands.add_parser("article-gifs", help="print the GIF files that the article names")
    gifs.add_argument("input")
    gifs.set_defaults(handler=print_article_gifs)

    preview = commands.add_parser("article-preview", help="write a blog-style preview page of the article")
    preview.add_argument("input")
    preview.add_argument("output")
    preview.add_argument("--label", default="this PR")
    preview.set_defaults(handler=render_article_preview)

    render_command = commands.add_parser("render")
    render_command.add_argument("input")
    render_command.add_argument("output")
    render_command.set_defaults(handler=render)

    appcast = commands.add_parser("upsert-appcast")
    appcast.add_argument("appcast")
    appcast.add_argument("--version", required=True)
    appcast.add_argument("--build-number", required=True)
    appcast.add_argument("--download-url", required=True)
    appcast.add_argument("--signature", required=True)
    appcast.add_argument("--length", required=True)
    appcast.add_argument("--release-notes-url", required=True)
    appcast.add_argument("--pub-date")
    # Optional Sparkle binary delta from the previous release's build.
    appcast.add_argument("--delta-url")
    appcast.add_argument("--delta-from", default="")
    appcast.add_argument("--delta-signature", default="")
    appcast.add_argument("--delta-length", default="")
    appcast.set_defaults(handler=upsert_appcast)
    return parser


def main():
    parser = build_parser()
    arguments = parser.parse_args()
    try:
        arguments.handler(arguments)
    except (OSError, ValueError, json.JSONDecodeError, ET.ParseError) as error:
        parser.error(str(error))


if __name__ == "__main__":
    main()
