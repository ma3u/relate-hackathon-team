"""scripts/indexnow.py: the key file proves the site, and only sitemap pages are sent.

Nothing here talks to the network: submit() is replaced where it would be called.
"""
import importlib.util
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
spec = importlib.util.spec_from_file_location("indexnow", ROOT / "scripts" / "indexnow.py")
indexnow = importlib.util.module_from_spec(spec)
spec.loader.exec_module(indexnow)

SITE = indexnow.host()


def test_one_key_file_whose_content_is_its_name():
    k = indexnow.key()
    assert len(k) == 32
    assert (ROOT / "docs" / f"{k}.txt").read_text().strip() == k


def test_files_map_to_the_urls_they_are_served_at():
    assert indexnow.url_for("docs/index.html", SITE) == f"https://{SITE}/"
    assert indexnow.url_for("docs/de/vertrauen/index.html", SITE) == f"https://{SITE}/de/vertrauen/"
    assert indexnow.url_for("docs/slides.html", SITE) == f"https://{SITE}/slides.html"
    assert indexnow.url_for("README.md", SITE) is None


def test_only_changed_pages_in_the_sitemap_are_sent():
    urls = indexnow.changed_urls(
        ["docs/trust/index.html", "docs/site/site.css", "docs/img/klarbefund/testflight-qr.svg"], SITE)
    assert urls == [f"https://{SITE}/trust/"]
    assert indexnow.changed_urls(["docs/site/site.js"], SITE) == []


def test_a_changed_sitemap_sends_every_page():
    assert indexnow.changed_urls(["docs/sitemap.xml"], SITE) == indexnow.sitemap_urls()


def test_every_sitemap_url_is_on_the_site_host():
    """IndexNow refuses a URL that is not on the host the key file proves (HTTP 422)."""
    for u in indexnow.sitemap_urls():
        assert u.startswith(f"https://{SITE}/"), u


def test_dry_run_sends_nothing(monkeypatch, capsys):
    monkeypatch.setattr(indexnow, "submit", lambda *a: (_ for _ in ()).throw(AssertionError("sent")))
    assert indexnow.main(["--all", "--dry-run"]) == 0
    assert f"https://{SITE}/trust/" in capsys.readouterr().out
