---
trigger: glob
globs: "**/src/Flowly.Templates/**, **/src/Flowly.OpenTelemetry/*.csproj"
---

Before changing OpenTelemetry package versions in templates or `Flowly.OpenTelemetry.csproj`, read and follow `.claude/rules/template-otel-versions.md` (prevent `NU1605` downgrade errors).
