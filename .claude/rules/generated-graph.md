---
paths:
  - "health_graph/**"
  - "scripts/gen_*_cypher.py"
  - "swift/Sources/HealthGraph/**"
  - "apps/android/health-graph/**"
  - "apps/windows/HealthGraph/**"
---

# One graph, four languages

- Change the Python in `health_graph/` first. Never edit a generated file by hand.
- Then regenerate all three and commit the result with the change:

  ```bash
  for lang in swift kotlin csharp; do .venv/bin/python scripts/gen_${lang}_cypher.py; done
  ```

- CI runs the same scripts with `--check` and fails on a stale file.
- A new query needs a test in `tests/` with the fixtures; the Swift, Kotlin and C# tests expect the same numbers.
- The hub's names for nodes and properties are a contract, see `docs/SCHEMA.md`.
