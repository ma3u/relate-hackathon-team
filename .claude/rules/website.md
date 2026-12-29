---
paths:
  - "docs/**"
  - "tests/test_site.py"
---

# The website klarbefund.mabu.red

- The HTML pages in `docs/` go live with the merge to `main`. There is no preview step after it.
- German and English pages are twins: change both, with the same sections and pictures.
- Pages load nothing from another host, and use no em dashes.
- Klarbefund is a free demonstration project without warranty. The notice has the same words everywhere.
- Check with `.venv/bin/python -m pytest -q tests/test_site.py`, then look at the page in light and dark, and at phone width.
