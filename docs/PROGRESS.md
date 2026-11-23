# Windows port — progress

Plan: `docs/WINDOWS_PLAN.md`. Update this file at the end of every milestone, then commit `M<n>: <summary>`.

## Milestones
- [x] M0 — Environment and skeleton
- [ ] M1 — PreviewCore port (algorithms + tests)
- [ ] M2 — Image codecs (WIC)
- [ ] M3 — Image window
- [ ] M4 — Panels
- [ ] M5 — PDF engine (MuPDF)
- [ ] M6 — PDF window
- [ ] M7 — Sidebar, documents, grouping, menus
- [ ] M8 — Spacebar preview (OpenPreview.Peek)
- [ ] M9 — Explorer integration
- [ ] M10 — Packaging
- [ ] M11 — Parity pass

## Next step
M1: port `macos/Tests/PreviewCoreTests` and `macos/Sources/PreviewCore` to `windows/tests/PreviewCore.Tests` and
`windows/src/PreviewCore`, in the order listed in the plan.

## Decisions
| Date | Decision | Why |
|---|---|---|
| 2026-11-23 | Target .NET 10 LTS (`net10.0`, `net10.0-windows10.0.22621.0`) instead of .NET 8 | .NET 8 left support on 2026-11-10; .NET 10 is supported until Nov 2028. Chosen by the user. TFMs live in `windows/Directory.Build.props`; `global.json` pins SDK 10.0.x. |
| 2026-11-23 | Dev builds of `OpenPreview.App` run unpackaged (`WindowsPackageType=None`) with the Windows App SDK self-contained | Runs with plain `dotnet build` + exe, no Windows App Runtime install and no Developer Mode. `EnableMsixTooling` is already on; MSIX is switched on in M9/M10 (needs Developer Mode or a signing certificate on the PC). |
| 2026-11-23 | Namespaces: `PreviewCore` (core), `OpenPreview` (app), `OpenPreview.Pdf`, `OpenPreview.Peek`, `OpenPreview.ShellExt` | Mirrors the Swift module names. |
| 2026-11-23 | New git repo created on the PC (no history came from the Mac). Repo-local identity is a generic placeholder | Privacy rule: no user names/emails in commits. `macos/build*/` and `reference/re/Preview-x86_64` (Apple binary) are git-ignored. |

## Toolchain (checked 2026-11-23)
| Item | State |
|---|---|
| .NET SDK | 10.0.404 (installed with `winget install Microsoft.DotNet.SDK.10`). Runtimes 8.0.x and 10.0.15 present |
| Windows App SDK | NuGet `Microsoft.WindowsAppSDK` 2.7.0, `Microsoft.Windows.SDK.BuildTools` 10.0.28000.2957 |
| Visual Studio / Windows SDK | Not installed, not needed so far (projections and build tools come from NuGet) |
| Developer Mode | Off. Needed later only to register the MSIX in M9/M10 — the user must switch it on |
| Git | 2.56 |
| Machine | Windows 11 Pro 10.0.26300, x64 |

## How to build, test and run
```powershell
cd windows
dotnet build OpenPreview.sln
dotnet test OpenPreview.sln
.\src\OpenPreview.App\bin\x64\Debug\net10.0-windows10.0.22621.0\OpenPreview.exe
```
ARM64: `dotnet build src\OpenPreview.App\OpenPreview.App.csproj -p:Platform=ARM64`.

## Layout
| Path | What |
|---|---|
| `windows/OpenPreview.sln` | Solution |
| `windows/src/PreviewCore` | Ported algorithms (net10.0, no UI) |
| `windows/src/OpenPreview.Pdf` | MuPDF wrapper (M5), empty |
| `windows/src/OpenPreview.App` | WinUI 3 app, exe name `OpenPreview.exe` |
| `windows/src/OpenPreview.Peek` | Spacebar helper (M8), empty WinExe |
| `windows/src/OpenPreview.ShellExt` | Preview handler + thumbnail provider (M9), empty |
| `windows/tests/PreviewCore.Tests` | xUnit tests; fixtures are copied to the output dir under `Fixtures/` |
| `windows/tests/Fixtures` | Copy of `macos/Tests/Fixtures` (same SHA-256), read-only attribute set. Tests copy before writing |

## Milestone log

### M0 — Environment and skeleton (done 2026-11-23)
Verified on the PC:
- `dotnet build OpenPreview.sln`: 6 projects, 0 warnings, 0 errors (x64 Debug).
- `dotnet build ... -p:Platform=ARM64` for the app: 0 warnings, 0 errors (built only; no ARM64 device to run it).
- `dotnet test OpenPreview.sln`: exit code 0, zero tests (expected for M0).
- App launch: started `OpenPreview.exe`; a window titled "OpenPreview" appeared, `Responding=True`, closed via
  `CloseMainWindow`, exit code 0. Not a click-through, just a launch check.
- Fixtures copied; SHA-256 identical to `macos/Tests/Fixtures`.

## Known problems / open items
- MSIX packaging not exercised yet (see Decisions).
- Cross-check of the colour pipeline against a macOS reference PNG (M1) needs the user to run snapshot mode on the Mac.
