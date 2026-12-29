---
paths:
  - "build/**"
  - ".github/**"
  - "**/Program.cs"
  - "**/App.axaml.cs"
  - "**/AppDatabasePaths*"
  - "**/FileAssociation*"
  - "docs/code-signing.md"
---

## Platforms & packaging

Windows and macOS are shipped; Linux runs from source only. On the `v<version>` tag GitHub Actions runs
`build/publish.ps1` (Windows, `.github/workflows/release-windows.yml`) and `build/publish-mac.sh` (macOS,
`release-macos.yml`); both pack with Velopack into one GitHub Release, each platform on its own channel (`win`,
`osx-arm64`, `osx-x64`; both uploads use `--merge`). The release is created first — by `/new-version` (or the
Windows workflow) with `gh release create`, the macOS workflow waits for it — so neither `vpk upload` ever creates
a draft of its own (two drafts for one tag = the second publish fails with `tag_name already_exists`). A local
`publish.ps1` builds the same package **unsigned** (`-Upload` = emergency fallback only). The macOS job runs on
`macos-latest` (arm64), whose free hosted runners are scarce: it may sit queued, and after ~15 min with no runner GitHub
cancels it with no step run («not acquired by Runner of type hosted… capacity constraints», 0.11.2 twice). Then build
macOS **on a Mac**: cancel the queued run first (`gh run cancel <id>`; a run waking up mid-upload would collide), then
`PATH="$HOME/.dotnet/tools:$PATH" GITHUB_TOKEN=$(gh auth token) bash build/publish-mac.sh <version> --upload` from the
tagged commit with a clean tree — one machine packs both `osx-arm64` and `osx-x64` (cross-publish), identical to CI
while the Apple signing secrets are unset (both then sign the `.app` ad hoc, `--signAppIdentity -`: macOS refuses
notifications of a bundle that is not sealed under its own id; the script verifies the packed app. An auto-update drops the
DLLs' signatures — they live in extended attributes — so `codesign --verify` fails on an updated copy; it still runs). Needs `vpk` (`dotnet tool install -g vpk`) and `zstd`
(`brew install zstd`; `vpk pack` dies with «Could not find 'zstd'» when building the delta, before any upload). **Windows code signing**
goes through the SignPath Foundation (free OSS certificate, publisher «SignPath Foundation»), which signs only
artifacts of a GitHub-hosted Actions run: the workflow packs twice (`build/signpath/vpk-sign-hook.ps1`
collects the files `vpk` would sign, request 1; the real pack swaps the signed copies in) and signs `Setup.exe`
after packing (request 2), then `build/installer.ps1` wraps the signed Setup.exe into `OrientPyx-win-Installer.exe` (Inno Setup,
`build/installer/OrientPyx.iss`: the folder page Velopack lacks; runs `Setup.exe --silent --installto`, registers nothing itself,
uploaded with `gh release upload`) and it is signed too (request 3); on for `secrets.SIGNPATH_API_TOKEN` + `vars.SIGNPATH_ORGANIZATION_ID`, unsigned
otherwise. Signed files must say product `OrientPyx` and product version = the release — keep
`src/Directory.Build.props` / `plugins/Directory.Build.props` on every project and list a new own binary in
`build/signpath/SigningRules.ps1` + `artifact-configuration.xml`. How-to and status: `docs/code-signing.md`.
Details and the optional Apple signing secrets: `build/README.md`. Keep the code portable:
anything Windows-only (GDI printing in `DataAccess/Printing` — macOS/Linux print through CUPS, `.claude/rules/printing.md`
—, `FileAssociation`, Explorer) must be guarded by `OperatingSystem.IsWindows()` and degrade gracefully (the print
services expose `IsSupported`); keyboard shortcuts go through `Presentation/Services/PlatformKeys` (Cmd on macOS);
monospace text uses the `MonoFont` resource (`App.axaml`); reveal/open
files through `Presentation/Services/FileReveal.cs`, never by launching `explorer.exe` directly. On macOS the
installed layout is the `.app` bundle with `UpdateMac` beside the exe (`Program.IsVelopackInstallLayout`) and
data goes to `~/Library/Application Support/OrientPyx/data-root`. The `.opyx` association on Windows (`FileAssociation`,
HKCU, one ProgID `OrientPyx.Archive` shared by every copy): the Velopack install hook takes it, an update doesn't; a launch
takes it only when `ArchiveAssociation.ClaimsOnLaunch` agrees (nothing opens `.opyx`, the handler is gone, or it is this
copy) — another existing copy keeps it until «Налаштування → Файли .opyx → Відкривати цією програмою». The `.opyx` association on macOS is the
bundle's `build/mac/Info.plist` (copied as-is by `vpk pack --plist`, so keep its standard keys complete) and the
file arrives as an `IActivatableLifetime` file activation handled in `App.axaml.cs`, not in `args`.
