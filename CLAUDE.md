# OpenPreview — project rules for AI agents

OpenPreview is a clean-room re-creation of macOS Preview and Quick Look. The macOS version (`macos/`) is done and is the
reference implementation. The current job is the Windows port. Follow `docs/WINDOWS_PLAN.md` milestone by milestone.

## Read in this order (every new session)
1. This file.
2. `docs/WINDOWS_PLAN.md` — the plan, with acceptance criteria per milestone.
3. `docs/PROGRESS.md` — what is done, what is next, known problems (you keep it updated).
4. Only the spec files the current milestone points to (`reference/...`). Do not read everything up front.

## Hard rules
- Clean room: Apple binaries are a behaviour spec only. Never copy Apple code, icons, nibs, sounds or exact
  long strings. Short UI labels like "Adjust Color…" are fine.
- Behaviour comes from evidence. If you need a fact that is not in `reference/`, say so and either
  (a) ask the user to run a check on the Mac, or (b) mark it "inferred" in the code comment and in PROGRESS.md.
  Never present a guess as Preview's behaviour.
- One milestone at a time. Do not start the next one until the current one meets its acceptance criteria and
  PROGRESS.md is updated and committed.
- Port the tests before the code they test (`macos/Tests/PreviewCoreTests` → `windows/tests`).
  A milestone is not done with failing or skipped tests.
- Verify on real Windows (the user's PC). Say exactly what was run: unit test, app launch, manual click-through.
  A successful build alone proves nothing.
- Commit at the end of each milestone, with message `M<n>: <summary>`, and push `main` to `origin` (the private GitHub
  repository) after every commit. Never force-push.
- Never edit `macos/` from Windows except to fix the spec. It is the reference.
- Privacy: no user names, emails or paths in test files, commits or generated documents. PDF annotation authors
  are written only when "Add name to annotations" is on (PDFKit and WinUI defaults may fill it in — clear it).
- Do not install a global low-level keyboard hook (WH_KEYBOARD_LL) for the spacebar feature. See M8.
- Keep answers to the user short; put details in PROGRESS.md.

## Where things are
| Path | What |
|---|---|
| `macos/Sources/PreviewCore` | Platform-neutral algorithms (Swift) — the code to port first |
| `macos/Sources/OpenPreview` | macOS AppKit app — behaviour reference for each window/panel |
| `macos/Tests` | Unit tests to port; `macos/Tests/Fixtures` sample files (read-only) |
| `reference/current/behavior-spec.md` | Observed Preview facts with addresses/evidence |
| `reference/compare/*.md` | Per-area comparison: what matches Preview, what is still missing |
| `reference/current/mainmenu-structure.txt` | Exact menu tree and shortcuts |
| `reference/current/toolbar-items.txt` | Toolbar items and symbols |
| `reference/quicklook/quicklook-spec.md` | Spacebar preview behaviour |
| `REVERSE_ENGINEERING.md` | Architecture of Preview |
| `tools/` | Scripts used for the reverse engineering (macOS only) |
| `windows/` | The Windows solution (you create it in M0) |
