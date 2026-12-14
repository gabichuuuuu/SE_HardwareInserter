# Development

SE_HardwareInserter is a COM add-in loaded by Solid Edge (.NET Framework 4.8, x64, C# 9), not a
standalone app.

| Project | Role |
| --- | --- |
| `SE_HardwareInserter.Core` | Domain, library scanning, settings and the local `Hardware` copy. No COM. |
| `SE_HardwareInserter.SolidEdge` | Hole detection, insertion and relations through the Solid Edge API. |
| `SE_HardwareInserter.AddIn` | COM lifecycle, WPF panel and the docked pane. |
| `SE_HardwareInserter.Core.Tests` | xUnit tests for the Core logic. |

## Build and test

```powershell
dotnet restore SE_HardwareInserter.slnx --locked-mode
dotnet build src/SE_HardwareInserter.AddIn/SE_HardwareInserter.AddIn.csproj -c Debug -p:Platform=x64 --no-restore
dotnet test tests/SE_HardwareInserter.Core.Tests/SE_HardwareInserter.Core.Tests.csproj --no-restore
```

`.\dev\check-prerequisites.ps1` checks the toolchain.

To load a local build in Solid Edge, register it for your user with `dev/register-addin.ps1`
(`-Config Release` optional) and remove it with `dev/unregister-addin.ps1`. Both edit
`HKEY_CURRENT_USER`. The COM keys are described in [COM-registration.md](COM-registration.md).

## Language

The panel, the ribbon button and the messages the user sees are in English, Spanish, Dutch and
Malay. Each text is written in all four languages where it is used:
`L10n.T("English", "Español", "Nederlands", "Bahasa Melayu")` in C#
(`SE_HardwareInserter.Core.Localization`) and `{local:Loc En='...', Es='...', Nl='...', Ms='...'}`
in XAML (a test checks that no XAML text misses one). Log messages
and internal argument checks stay in Spanish.

The language is fixed once per Solid Edge session, at the start of `OnConnection`. It is the one
chosen in the installer, which Inno Setup stores as `Inno Setup: Language` (`english`, `spanish`,
`dutch` or `malay`) in the per-user uninstall key (`InstallerLanguage`). Without that value, as in a
build registered with `dev/register-addin.ps1`, it follows the Windows display language when it is
Spanish, Dutch or Malay, and is English otherwise (Indonesian is not taken as Malay).

- A new visible text needs all four languages. Do not keep one in a constant or a static field: it
  would be resolved before the language is known.
- Tests must not set `L10n.Language`: it is process-wide and test classes run in parallel. Unset,
  it is English.
- The ribbon button text depends on the language, so `GuiVersion` has one value per language.
- The registry `Description` and `Summary` are in English in every installation: they are part of
  the registration contract.
- Messages of the installer's `[Code]` go in `[CustomMessages]`, one line per language.
- Inno Setup ships no Malay messages: `installer/Languages/Malay.isl` is our translation of the
  `Default.isl` of Inno Setup 6.7.3. When Inno Setup is upgraded, translate the messages its new
  `Default.isl` adds (ISCC warns about missing ones and shows them in English).

## Icon

The button, docked-pane and installer icons are drawn by `dev/New-IconImages.ps1` into
`src/SE_HardwareInserter.AddIn/Resources/Icons` (committed). At build time
`NativeResources.targets` packs those PNGs, the `.ico` and a `VERSIONINFO` with the build's version
into a Win32 `.res` that is embedded in the add-in DLL, where Solid Edge reads the icons. To change
the icon, edit the script, run it and commit the new images. If the icons or commands change, raise
`GuiVersion` in the add-in so Solid Edge drops the ribbon it has stored.

## Dependencies

The four `packages.lock.json` files are committed and every build restores in locked mode. Restore
without the lock only when updating a dependency on purpose, then review all four lock diffs.

## Installer

Requires [Inno Setup 6.7.3+](https://jrsoftware.org/isinfo.php).

```powershell
.\dev\check-prerequisites.ps1 -Profile Packaging
dotnet restore SE_HardwareInserter.slnx --locked-mode
dotnet build src\SE_HardwareInserter.AddIn\SE_HardwareInserter.AddIn.csproj -c Release -p:Platform=x64 --no-restore
ISCC.exe /DMyAppVersion=1.0.5 installer\SE_HardwareInserter.iss
.\dev\smoke-install.ps1 -InstallerPath .\installer\Output\SE_HardwareInserterSetup-1.0.5.exe
.\dev\smoke-uninstall.ps1
```

Every CI run also uploads an unsigned installer as the
`solid-edge-acceptance-candidate-<sha>` artifact, versioned with `APP_VERSION` from
`.github/workflows/ci.yml`, together with its `latest.json`. Raise `APP_VERSION` before publishing a
new manual release.

The installer accepts `/WAITFORSOLIDEDGE`: instead of asking to close Solid Edge, it waits until
no `Edge.exe` is left (up to 7 days) and then installs. The add-in's update notice starts it with
`/SILENT /SUPPRESSMSGBOXES /NORESTART /WAITFORSOLIDEDGE /LANG=<language>`, with the language the
panel is using, so an update keeps it. `SetupMutex` keeps a second copy from running at the same
time.

## Update notice

The panel reads `https://github.com/gabichuuuuu/SE_HardwareInserter/releases/latest/download/latest.json`
once per Solid Edge session (`UpdateNotifier`). If the version is newer than the installed file
version, it offers to download the installer. The installer URL is built from the manifest's tag,
always under this repository's releases, and the download is discarded unless its SHA-256 matches.
`"checkForUpdates": false` in `defaults.json` turns the check off.

`dev/New-UpdateManifest.ps1` writes `latest.json` (`version`, `tag`, `sha256`). **Every release must
attach it**: if the latest release has none, the check fails silently and nobody is told about the
update. After publishing, check the public file:

```powershell
.\dev\New-UpdateManifest.ps1 -InstallerPath .\SE_HardwareInserterSetup-1.0.5.exe -CheckPublished
```

`release.yml` writes and attaches it for signed releases, with the `v` tag.

## CI and releases

Pull requests and pushes to `main` run the Windows x64 build and tests and a CodeQL C# analysis.
Dependabot proposes NuGet and GitHub Actions updates every week.

Pushing a `vX.Y.Z` tag publishes a signed release. The workflow fails unless:

1. Azure Artifact Signing (Public Trust profile and OIDC federation) is set up. Signing
   credentials are never stored in the repository.
2. Real acceptance results `SE2022.json` to `SE2026.json` exist for one source commit, added in a
   single evidence-only commit, and the tag points at that commit. See
   [validation/solid-edge/README.md](../validation/solid-edge/README.md).

The release rebuilds from the locked sources, signs the installer and runs the install smoke test
before publishing it.

### Unsigned releases

Until signing and the full matrix are available, a CI candidate that was tested by hand can be
published by hand as a GitHub release (1.0.0 was the first). Use a tag without the `v` prefix,
such as `1.0.0`, so `release.yml` does not run. Point the tag at the candidate's source commit,
attach its installer and the artifact's `latest.json` after checking the SHA-256 against the CI
artifact, run the `-CheckPublished` check above, and say in the notes that it is unsigned and which
Solid Edge versions it was tested on.
