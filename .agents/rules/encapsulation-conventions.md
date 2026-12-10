---
trigger: glob
globs: "**/src/**/*.cs"
---

Before adding or exposing types under `src/`, read and follow `.claude/rules/encapsulation-conventions.md` (keep types `internal` unless consumer-facing; place transport-abstraction types in nested namespaces).
