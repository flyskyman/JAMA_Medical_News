#!/usr/bin/env python3
"""
jama_dl.py - JAMA Medical News episode → MP3 + transcript HTML

Usage:
  python jama_dl.py <URL>
  python jama_dl.py https://edhub.ama-assn.org/jn-learning/audio-player/19064044
  python jama_dl.py https://podcasts.apple.com/us/podcast/.../id1244256551?i=1000767971841

What it does:
  1. Looks up the episode MP3 in the JAMA Medical News Libsyn RSS feed
  2. Downloads the MP3
  3. Opens the AMA EdHub audio-player page in a persistent Chrome profile
     (so Cloudflare clearance is preserved across runs)
  4. Extracts the transcript text
  5. Builds an HTML page with the MP3 embedded in an <audio> player + the transcript below
  6. Saves everything to the output directory

First-time setup:
    pip install playwright requests
    python -m playwright install chromium
    # First run will pop a real Chrome window. If you see a Cloudflare
    # "verify you are human" checkbox, click it ONCE. The clearance cookie
    # is saved to .pw_profile/ and re-used silently on later runs.

Subsequent runs:
    python jama_dl.py <new_episode_url>
    # Fully automated — no UI shown.
"""

from __future__ import annotations
import argparse, re, sys, time, html, json, os
from pathlib import Path
from urllib.parse import urlparse, parse_qs

import requests
from xml.etree import ElementTree as ET

RSS_URL = "https://jamamedicalnews.libsyn.com/rss"
SCRIPT_DIR = Path(__file__).resolve().parent
DEFAULT_OUT = SCRIPT_DIR
PROFILE_DIR = SCRIPT_DIR / ".pw_profile"


# ---------- step 1: figure out which episode the user wants ----------

def resolve_episode_meta(user_url: str) -> dict:
    """
    Given any input URL, return {title, edhub_url, mp3_url, pub_date, duration, description}.
    Strategy:
      - If user_url is an Apple Podcasts link: fetch the page, grab episode title
        from the meta tags, then match that title in the Libsyn RSS feed.
      - If user_url is an AMA EdHub link: fetch the RSS feed and match the
        edhub link directly.
    """
    print(f"[1/5] resolving episode from: {user_url}")
    rss = requests.get(RSS_URL, timeout=30)
    rss.raise_for_status()
    root = ET.fromstring(rss.text)
    ns = {"itunes": "http://www.itunes.com/dtds/podcast-1.0.dtd"}

    items = []
    for item in root.iter("item"):
        title = (item.findtext("title") or "").strip()
        link = (item.findtext("link") or "").strip()
        enc = item.find("enclosure")
        mp3 = enc.get("url") if enc is not None else None
        pub = (item.findtext("pubDate") or "").strip()
        dur = (item.findtext("itunes:duration", namespaces=ns) or "").strip()
        desc = (item.findtext("description") or "").strip()
        items.append({"title": title, "edhub_url": link, "mp3_url": mp3,
                      "pub_date": pub, "duration": dur, "description": desc})

    target_title = None
    target_edhub = None

    if "edhub.ama-assn.org" in user_url:
        # Try to match the audio-player id segment
        # Examples:
        #   /jn-learning/audio-player/19064044
        #   /jn-learning/audio-player/10.1001/jama.2026.7824
        m = re.search(r"audio-player/([\w./%-]+?)(?:\?|$)", user_url)
        seg = m.group(1) if m else None
        # Libsyn RSS uses the 10.1001/... canonical form, not the numeric form.
        for it in items:
            if seg and seg in it["edhub_url"]:
                target_edhub = it["edhub_url"]
                target_title = it["title"]
                break
        if not target_edhub:
            # numeric-id pages don't appear in RSS — we'll still navigate to the
            # user-supplied URL for transcript, and match the latest episode by
            # publication date as a best guess for MP3.
            target_edhub = user_url
            print("  (warning) couldn't match URL to RSS by ID, using newest episode for MP3.")
            target_title = items[0]["title"]
    elif "podcasts.apple.com" in user_url:
        # Pull title from Apple page's meta tags
        try:
            html_page = requests.get(user_url, timeout=30,
                                     headers={"User-Agent": "Mozilla/5.0"}).text
            m = re.search(r'<meta[^>]+property="og:title"[^>]+content="([^"]+)"', html_page)
            if m:
                target_title = html.unescape(m.group(1)).strip()
        except Exception as e:
            print(f"  warning: couldn't fetch Apple page ({e}); falling back to newest episode")
        if target_title:
            # Best-effort title match
            for it in items:
                if it["title"].lower().strip() == target_title.lower().strip():
                    target_edhub = it["edhub_url"]
                    break
    else:
        # Treat as raw episode title
        for it in items:
            if it["title"].lower().strip() == user_url.lower().strip():
                target_title = it["title"]
                target_edhub = it["edhub_url"]
                break

    if not target_title:
        # final fallback
        target_title = items[0]["title"]
        target_edhub = target_edhub or items[0]["edhub_url"]

    # Now find the matching item to pull mp3_url + meta
    match = next((it for it in items if it["title"] == target_title), items[0])
    if not match["mp3_url"]:
        raise SystemExit("Could not locate MP3 URL in RSS feed.")

    meta = {
        "title": match["title"],
        "edhub_url": target_edhub or match["edhub_url"],
        "mp3_url": match["mp3_url"],
        "pub_date": match["pub_date"],
        "duration": match["duration"],
        "description": match["description"],
    }
    print(f"      title: {meta['title']}")
    print(f"      mp3:   {meta['mp3_url'].split('?')[0]}")
    print(f"      edhub: {meta['edhub_url']}")
    return meta


# ---------- step 2: download MP3 ----------

def download_mp3(url: str, out_dir: Path, slug: str) -> Path:
    print(f"[2/5] downloading MP3 …")
    out_dir.mkdir(parents=True, exist_ok=True)
    target = out_dir / f"{slug}.mp3"
    if target.exists() and target.stat().st_size > 1_000_000:
        print(f"      already exists ({target.stat().st_size//1024} KB), skipping")
        return target
    with requests.get(url, stream=True, timeout=60,
                      headers={"User-Agent": "Mozilla/5.0"}) as r:
        r.raise_for_status()
        with open(target, "wb") as f:
            for chunk in r.iter_content(chunk_size=64 * 1024):
                f.write(chunk)
    print(f"      saved → {target.name} ({target.stat().st_size//1024} KB)")
    return target


# ---------- step 3: fetch transcript via Playwright ----------

def fetch_transcript(edhub_url: str) -> str:
    """
    Open the EdHub audio-player page in a persistent Chromium context so
    Cloudflare clearance cookies survive across runs. On first run the user
    may need to click the Cloudflare "verify you are human" box; after that
    everything is automatic.
    """
    print(f"[3/5] fetching transcript via Playwright …")
    from playwright.sync_api import sync_playwright

    PROFILE_DIR.mkdir(parents=True, exist_ok=True)
    first_run = not (PROFILE_DIR / "Default").exists()

    with sync_playwright() as p:
        ctx = p.chromium.launch_persistent_context(
            user_data_dir=str(PROFILE_DIR),
            headless=not first_run,   # show browser on first run for CF check
            args=["--disable-blink-features=AutomationControlled"],
            user_agent="Mozilla/5.0 (Windows NT 10.0; Win64; x64) "
                       "AppleWebKit/537.36 (KHTML, like Gecko) "
                       "Chrome/147.0.0.0 Safari/537.36",
            viewport={"width": 1366, "height": 900},
            locale="en-US",
        )
        page = ctx.new_page()
        page.goto(edhub_url, wait_until="domcontentloaded", timeout=60_000)

        # Wait for Cloudflare to clear (title changes away from "Just a moment")
        for i in range(60):
            title = page.title()
            if "moment" not in title.lower() and "just a" not in title.lower():
                break
            if first_run and i == 2:
                print("      first run: please click the Cloudflare checkbox in the popup window if it appears")
            time.sleep(1)
        else:
            raise SystemExit("Cloudflare challenge did not clear within 60s.")

        # Wait for transcript section to render
        page.wait_for_load_state("networkidle", timeout=30_000)

        # Try a few likely selectors for the transcript container
        text = page.evaluate(r"""
() => {
  const candidates = [
    '[class*="transcript" i]',
    '[id*="transcript" i]',
    '.transcript-content',
    '.transcript-body',
    '.body-content',
    'main',
    'article',
  ];
  for (const sel of candidates) {
    const el = document.querySelector(sel);
    if (el && /Abbasi|Schweitzer|Rubin|Anderer/i.test(el.innerText) &&
        el.innerText.length > 400) {
      return el.innerText;
    }
  }
  // Fallback: heuristic — find the largest block of text that looks like a transcript
  const all = [...document.querySelectorAll('div,section,article,main')];
  let best = null;
  for (const el of all) {
    const t = el.innerText || '';
    if (t.length > 500 && /(?:Abbasi|Schweitzer|Rubin|Anderer)\s*:/i.test(t)) {
      if (!best || t.length < best.length) best = t;   // tightest container
    }
  }
  return best || document.body.innerText;
}
""")
        ctx.close()
    print(f"      transcript length: {len(text)} chars")
    return text


# ---------- step 4: build HTML output ----------

HTML_TEMPLATE = """<!doctype html>
<html lang="en">
<head>
  <meta charset="utf-8" />
  <title>{title} — JAMA Medical News</title>
  <style>
    :root {{ color-scheme: light dark; }}
    body {{
      font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", Helvetica, Arial, sans-serif;
      max-width: 760px; margin: 2rem auto; padding: 0 1rem; line-height: 1.65;
      color: #1f2328; background: #fafbfc;
    }}
    h1 {{ font-size: 1.6rem; margin-bottom: 0.3rem; }}
    .meta {{ color: #57606a; font-size: 0.95rem; margin-bottom: 1.25rem; }}
    audio {{ width: 100%; margin: 1rem 0 2rem; }}
    .transcript {{ white-space: pre-wrap; }}
    .transcript p {{ margin: 0 0 0.9rem; }}
    .speaker {{ font-weight: 600; }}
    .source-links a {{ color: #0969da; }}
    hr {{ border: none; border-top: 1px solid #d0d7de; margin: 2rem 0 1rem; }}
    @media (prefers-color-scheme: dark) {{
      body {{ background: #0d1117; color: #c9d1d9; }}
      .meta {{ color: #8b949e; }}
      .source-links a {{ color: #58a6ff; }}
      hr {{ border-top-color: #30363d; }}
    }}
  </style>
</head>
<body>
  <h1>{title}</h1>
  <div class="meta">JAMA Medical News &middot; {pub_date}{duration_str}</div>

  <audio controls preload="metadata" src="{mp3_filename}">
    Your browser doesn't support the audio tag.
    <a href="{mp3_filename}">Download the MP3</a>.
  </audio>

  <div class="source-links">
    <strong>Sources:</strong>
    <a href="{edhub_url}" target="_blank" rel="noopener">AMA EdHub audio-player</a>
  </div>

  <hr>

  <h2>Transcript</h2>
  <div class="transcript">
{transcript_html}
  </div>
</body>
</html>
"""

SPEAKER_RE = re.compile(r"^(Abbasi|Schweitzer|Rubin|Anderer|Berlacher|[A-Z][a-z]+):\s", re.MULTILINE)


def render_transcript(text: str) -> str:
    # Trim everything before the first speaker label, if we can find one
    m = SPEAKER_RE.search(text)
    if m:
        text = text[m.start():]

    # Split into paragraphs on blank lines or per-speaker
    paras = re.split(r"\n\s*\n", text.strip())
    out = []
    for p in paras:
        p = p.strip()
        if not p:
            continue
        sm = re.match(r"^([A-Z][a-zA-Z]+):\s*(.*)$", p, re.DOTALL)
        if sm:
            speaker, rest = sm.group(1), sm.group(2).strip()
            out.append(f'    <p><span class="speaker">{html.escape(speaker)}:</span> {html.escape(rest)}</p>')
        else:
            out.append(f"    <p>{html.escape(p)}</p>")
    return "\n".join(out)


def build_html(meta: dict, mp3_path: Path, transcript: str, out_dir: Path, slug: str) -> Path:
    print("[4/5] building HTML …")
    duration_str = f" &middot; {meta['duration']}" if meta.get("duration") else ""
    html_doc = HTML_TEMPLATE.format(
        title=html.escape(meta["title"]),
        pub_date=html.escape(meta["pub_date"]),
        duration_str=duration_str,
        mp3_filename=html.escape(mp3_path.name),
        edhub_url=html.escape(meta["edhub_url"]),
        transcript_html=render_transcript(transcript),
    )
    out_file = out_dir / f"{slug}.html"
    out_file.write_text(html_doc, encoding="utf-8")
    print(f"      saved → {out_file.name}")
    return out_file


# ---------- main ----------

def slugify(s: str) -> str:
    s = re.sub(r"[^\w\s-]", "", s).strip()
    return re.sub(r"[\s_-]+", "_", s)[:80] or "episode"


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("url", help="EdHub URL, Apple Podcasts URL, or exact episode title")
    ap.add_argument("--out", default=str(DEFAULT_OUT), help="Output directory (default: this folder)")
    args = ap.parse_args()

    out_dir = Path(args.out).resolve()
    meta = resolve_episode_meta(args.url)
    slug = slugify(meta["title"])

    mp3_path = download_mp3(meta["mp3_url"], out_dir, slug)
    transcript = fetch_transcript(meta["edhub_url"])
    html_path = build_html(meta, mp3_path, transcript, out_dir, slug)

    print("[5/5] done.")
    print(f"  open: {html_path}")


if __name__ == "__main__":
    main()
