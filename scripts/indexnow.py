"""Tell search engines which pages of the website changed (IndexNow).

    python scripts/indexnow.py --all                    # every page in the sitemap
    python scripts/indexnow.py docs/trust/index.html …  # the pages these files serve
    python scripts/indexnow.py --all --dry-run          # print, send nothing

IndexNow (https://www.indexnow.org) is how Bing, Yandex, Seznam, Naver and others learn of a
new or changed page within minutes instead of waiting for their next crawl. Google does not
take part; it reads the sitemap.

The key proves that we run the site: it is the name and the content of a text file at the
site's root (docs/<key>.txt). It is public by design, not a secret. The host comes from
docs/CNAME, so a new domain needs no change here; the sitemap is the list of pages we want
found, so only URLs in it are sent.
"""
from __future__ import annotations

import argparse
import json
import re
import sys
import urllib.error
import urllib.request
from pathlib import Path

DOCS = Path(__file__).resolve().parent.parent / "docs"
ENDPOINT = "https://api.indexnow.org/indexnow"
KEY_NAME = re.compile(r"^[0-9a-f]{32}\.txt$")


def key() -> str:
    """The key: the one file at the site root named <32 hex>.txt whose content is its name."""
    keys = [p.stem for p in DOCS.glob("*.txt")
            if KEY_NAME.match(p.name) and p.read_text().strip() == p.stem]
    if len(keys) != 1:
        raise SystemExit(f"expected one IndexNow key file in docs/, found {len(keys)}")
    return keys[0]


def host() -> str:
    return (DOCS / "CNAME").read_text().strip()


def sitemap_urls() -> list[str]:
    return re.findall(r"<loc>([^<]+)</loc>", (DOCS / "sitemap.xml").read_text(encoding="utf-8"))


def url_for(path: str, site: str) -> str | None:
    """The URL a file under docs/ is served at, or None for a file outside the site."""
    p = Path(path)
    try:
        rel = p.relative_to("docs") if not p.is_absolute() else p.relative_to(DOCS)
    except ValueError:
        return None
    s = rel.as_posix()
    if s == "index.html":
        s = ""
    elif s.endswith("/index.html"):
        s = s[: -len("index.html")]
    return f"https://{site}/{s}"


def changed_urls(paths: list[str], site: str) -> list[str]:
    """The sitemap URLs among the pages these files serve; a changed sitemap counts as all."""
    listed = sitemap_urls()
    if any(Path(p).as_posix().endswith("docs/sitemap.xml") or p == "docs/sitemap.xml" for p in paths):
        return listed
    wanted = {url_for(p, site) for p in paths}
    return [u for u in listed if u in wanted]


def submit(urls: list[str], site: str, k: str) -> int:
    body = json.dumps({"host": site, "key": k, "keyLocation": f"https://{site}/{k}.txt",
                       "urlList": urls}).encode()
    req = urllib.request.Request(ENDPOINT, data=body, method="POST",
                                 headers={"Content-Type": "application/json; charset=utf-8"})
    try:
        with urllib.request.urlopen(req, timeout=30) as r:
            return r.status
    except urllib.error.HTTPError as e:
        return e.code


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    ap.add_argument("paths", nargs="*", help="changed files under docs/")
    ap.add_argument("--all", action="store_true", help="every page in the sitemap")
    ap.add_argument("--dry-run", action="store_true", help="print the URLs, send nothing")
    a = ap.parse_args(argv)
    site, k = host(), key()
    urls = sitemap_urls() if a.all else changed_urls(a.paths, site)
    if not urls:
        print("no page in the sitemap changed; nothing to send")
        return 0
    print("\n".join(urls))
    if a.dry_run:
        return 0
    status = submit(urls, site, k)
    # 200 and 202 are accepted; 403 means the key file is not (yet) reachable, 422 that a URL
    # is not on the host, 429 too many requests.
    print(f"IndexNow: HTTP {status} for {len(urls)} URL(s)")
    return 0 if status in (200, 202) else 1


if __name__ == "__main__":
    sys.exit(main())
