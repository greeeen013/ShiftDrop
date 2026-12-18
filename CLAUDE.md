# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this repository is

ShiftDrop is a Windows file converter (drag a file, tap a trigger key, drop it on a wheel wedge). It is a fork of
OpenShelf, a macOS app. **Only `windows/` is built and shipped.** `Sources/`, `Tests/`, `Makefile`, `Package.swift` and
`CHANGELOG.md` are the original Swift app; they are not built here and serve only as the reference for behaviour, constants
and copy, together with `docs/SPEC.md`. `windows/PLAN.md` holds the Windows architecture and verification status.
`SHIFTDROP.md` holds the fork's notes, known limits and version history.

Project and namespace names still say `OpenShelf.*` on purpose, so changes from upstream stay easy to merge. Don't rename them.

## Commands

You need the .NET 10 SDK on Windows (C#, WPF, `net10.0-windows10.0.19041.0`). If it isn't installed globally, use a local
SDK in `.dotnet\` (gitignored), installed with `dotnet-install.ps1 -Channel 10.0 -InstallDir .dotnet`, and call
`.dotnet\dotnet.exe`. Put `.dotnet` first on `PATH`. For `package.ps1` also set `DOTNET_ROOT` to it, or `vpk.exe` fails with
"You must install or update .NET".

```powershell
dotnet build windows\OpenShelf.sln
dotnet test  windows\OpenShelf.sln
dotnet test  windows\OpenShelf.Wheel.Tests                                            # one test project
dotnet test  windows\OpenShelf.Wheel.Tests --filter "FullyQualifiedName~PasteRulesTests"  # one class or test
dotnet run   --project windows\OpenShelf.App
.\windows\scripts\package.ps1 -Version 0.1.0                                         # installer into windows\.artifacts\release
```

- CI runs `dotnet build windows/OpenShelf.sln -c Release --artifacts-path windows/.artifacts/ci`, then `dotnet test` with
  `--no-build` and the same arguments. Run it that way before you push.
- Tests that need ffmpeg, LibreOffice, calibre or the network skip themselves when those are missing.
  `OPENSHELF_NETWORK_TESTS=1` turns on the download-link checks.
- If you build only some projects at the same time, give each its own `--artifacts-path windows/.artifacts/<name>` so the
  builds don't collide.
- The app is single-instance (a named mutex). If ShiftDrop is already running, a second launch only asks that copy to show
  Settings.

## Architecture

- **Seams:** `OpenShelf.Core/Contracts.cs` defines the service interfaces (`IWheelService`, `IShelfService`, `IToastService`,
  `IProgressService`, `IPreferences`, `ISettingsWindow`, `AppCommands`). Feature projects depend on Core and never on each
  other. `OpenShelf.App/AppHost.cs` is the only composition root: it builds every service, registers conversion engines, and
  starts and stops everything.
- **Core** has UI-free logic only (no WPF, no P/Invoke).
- **Wheel** has the parts that use global input or Explorer:
  - mid-drag detection: it polls the mouse and modifier keys, and when a trigger chord is held it shows a nearly invisible
    OLE drop-target probe window that turns into the wheel when `DragEnter` brings files;
  - wheel windows and low-level keyboard hooks;
  - Explorer access through `Shell.Application` COM (`ExplorerSelection`, `Paste/ExplorerFolder`).
- **Shelf** has the shelves, tray icon, toasts and progress cards.
- **Settings** has `PreferencesStore` (JSON in `%APPDATA%\ShiftDrop\preferences.json`) and the settings window. Panes are built
  in code in `Panes.cs` from the `Kit` helpers, with no XAML.
- **Conversion** is headless and engine-based: `OpenShelf.Convert` holds the catalog, runner and built-in engines, and
  `.Markdown`, `.Documents`, `.Media` and `.Models` add engines that `AppHost` registers. Read `windows/OpenShelf.Convert/README.md`
  before touching engines. Its temp-file rule says an engine never picks a final name; the runner moves results in with
  `OutputNaming.UniquePath`.
- **Tools** has the image editors. `.PdfEditors`, `.MediaEditors` and `.VisionEditors` are the other tools wheels, and
  `OpenShelf.App/ToolRegistration.cs` registers them.
- **Other projects:**
  - `Install` downloads and verifies extra tools (ffmpeg, LibreOffice, Pandoc, …);
  - `Update` wraps Velopack;
  - `Automation` has the command line, the named pipe for a second launch, the Explorer context-menu entry and watched folders;
  - `Tour` is the guided tour;
  - `Ui` has the theme, motion and Lucide icons.
- **Demos and the harness:** the `*.Demo` executables put a UI into fixed states for screenshots without the mouse.
  `OpenShelf.DragHarness` performs real synthetic drags. Only one thing may drive the real mouse at a time.

### Conventions that span projects

- **New settings:** add them as extension methods in `OpenShelf.Core/AppOptions.cs` over `GetJson`/`SetJson`. Store
  nothing for the default; a default-on switch stores `"false"` only when it is off. Don't add members to `IPreferences`:
  hand-written fakes implement it in `Shelf.Demo`, `Wheel.Demo`, `Tour.Demo` and `Tour.Tests`.
- **Language:** code holds English text, and `L.T()` translates it at display time. `Kit`, `SettingRow` and `ToastService`
  already call `L.T`. Add every new user-visible string to `OpenShelf.Core/L.Czech.cs`. Entries with `{0}` become patterns, so
  `"{0} saved"` also translates `"photo.png saved"`. Tests are in `OpenShelf.App.Tests` (`LanguageTests`).
- **Screen coordinates:** service boundaries use physical screen pixels (`ScreenPoint`). Convert to WPF DIPs only inside a
  window. The app is Per-Monitor-V2 DPI aware.
- **Results:** results never overwrite anything (`OutputNaming`). A drop target never answers Move, because Explorer would
  delete the source.
- **Overlay windows:** the wheel, shelf and toast never take focus (`WS_EX_NOACTIVATE`).
- **Logging:** errors are logged to `%LOCALAPPDATA%\ShiftDrop\logs\openshelf.log` through each project's small `Log`
  class. No message boxes.
- **Icons:** all icons are Lucide, embedded in `OpenShelf.Ui/Lucide.g.cs` and regenerated with
  `windows/scripts/gen-lucide.mjs`. Never add Segoe glyphs.

## Git and releases

- Work on `main`. `origin` is greeeen013/ShiftDrop. A remote named `upstream`, if present, is the original project: read
  only, never push there.
- **Never `git push --tags`**, because the clone also holds upstream's tags.
- To release: add the version to "Versions" in `SHIFTDROP.md`, commit, then run
  `git tag -a shiftdrop-vX.Y.Z -m "ShiftDrop X.Y.Z"` and `git push origin main shiftdrop-vX.Y.Z`.
  `windows-release.yml` tests, packs and publishes the release, and every installed copy updates itself, so tag only when
  asked.
- `windows-ci.yml` runs on pushes and PRs that touch `windows/**`: a Release build and test, then an unsigned installer
  pack. Failed tests are named on the run page (`windows/scripts/failed-tests.ps1`).
