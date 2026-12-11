---
name: write-tests
description: Write unit tests for the code the user specified or currently has in context. Use when the user asks to write or add unit tests in this repository.
---

# Write Unit Tests

Follow `.claude/commands/write-tests.md` and `.claude/rules/unittest-conventions.md`:

1. Read the source file(s).
2. Identify the public API surface to test.
3. Locate or create the corresponding `.Tests` project (add to `Flowly.sln` if new).
4. Write tests covering the happy path and key edge cases using the `{ClassName}Tests` outer class and nested `public class` per method convention.
5. Run `dotnet test --filter "FullyQualifiedName~{ClassName}Tests"` to verify they pass.
