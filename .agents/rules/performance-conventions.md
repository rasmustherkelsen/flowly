---
trigger: glob
globs: "**/*.cs"
---

Before writing or optimizing C# code, read and follow `.claude/rules/performance-conventions.md` (parallelize independent awaits with `Task.WhenAll` when appropriate, minimize allocations).
