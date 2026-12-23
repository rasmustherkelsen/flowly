# AGENTS.md

Repository guidance for AI coding agents working in **Flowly** (`Flowly.sln`, .NET 10.0, nullable enabled, implicit usings).

The canonical agent instructions, rules, commands, and skills live under `.claude/` and `docs/ai/`. This file and `.agents/` exist so agents that discover `AGENTS.md` and `.agents/` automatically pick up those rules and skills without duplicating them.

## Primary Onboarding & Architecture

- Read `.claude/CLAUDE.md` for solution structure, registration, transport capabilities, handler types, handler/send steps, retry/DLQ/job/stream behaviour, testing conventions, and `Flowly.Tool` CLI commands. (It exceeds 24 KB, so read it directly rather than relying on inline rule expansion.)
- Read `docs/ai/CONTEXT.md` for deeper implementation details.

## Build & Test

```bash
dotnet build
dotnet test

# Single test class or nested test method class
dotnet test --filter "FullyQualifiedName~MessageQueueNameResolverTests"
dotnet test --filter "FullyQualifiedName~MessageQueueNameResolverTests+Resolve"
```

## Always-On Rules

Follow these unconditional rules from `.claude/rules/` across all tasks (read the linked file for full requirements):

- **Commit messages** (`.claude/rules/commit-message-conventions.md`): Use Conventional Commits (`<type>[optional scope]: <description>`, imperative lowercase, no trailing period; explain *why* in body).
- **Public mirror safety** (`.claude/rules/public-mirror-conventions.md`): Everything tracked in git is mirrored publicly. Never put private hostnames/IPs/ports, local filesystem paths, personal emails, secrets/tokens, or Gitea issue/PR numbers into tracked files, commit messages, or PR descriptions. Check staged diffs before committing.
- **Project management** (`.claude/rules/project-management-conventions.md`): Track work, deferred items, and open questions in Gitea via `tea`, not in repo files. Never add status lines, progress checklists, roadmaps, backlogs, or TODO lists to docs, rules, skills, or comments. When opening a PR for an explicit issue, post `Closes #<number>` as a PR comment (not in the PR description) so it closes automatically on merge without leaking to the public mirror.
- **Bug reporting** (`.claude/rules/bug-reporting-conventions.md`): Do not side-effect-fix or ignore unrelated bugs; search and file a Gitea `bug` issue via `tea`, then return to the current task.
- **Local environment** (`.claude/rules/local-environment-conventions.md`): Only clean up Docker containers, networks, and named volumes you created yourself (unique name + `--label flowly-agent=<task>`, remove with `docker rm -fv`); never run `docker ... prune`; keep throwaway files in session scratch/temp, not the repo.
- **Documentation** (`.claude/rules/documentation-conventions.md`): Keep `README.md`, `docs/`, `docs/ai/CONTEXT.md`, `.claude/CLAUDE.md`, `docs/attributes-reference.md`, and XML doc comments on public/protected members current with every change.
- **Dead code** (`.claude/rules/deadcode-removal.md`): Remove any methods made unused by a change.
- **Flowly CLI** (`.claude/rules/flowly-tool-conventions.md`): Before running `flowly`, verify or install `Flowly.Tool` globally (`dotnet tool list --global | grep -q "flowly.tool" || dotnet tool install --global Flowly.Tool`); never hand-craft outputs the CLI generates.

## Path-Scoped Rules & Skills

- **Path-scoped rules**: `.agents/rules/*.md` declares `trigger: glob` shims matching the `paths:` scopes of the 18 path-scoped files in `.claude/rules/` (including `.cs`, `.csproj`, `tests/**`, `Samples/**`, `src/Flowly.Templates/**`, EF Core backends, Management API/PowerShell, and Message Streaming). Read the referenced `.claude/rules/<file>.md` whenever working in its scope.
- **Skills**: `.agents/skills.json` registers `.claude/skills/` automatically, and `.agents/skills/write-tests/SKILL.md` exposes `.claude/commands/write-tests.md`.
