# SE_HardwareInserter

[![CI](https://github.com/gabichuuuuu/SE_HardwareInserter/actions/workflows/ci.yml/badge.svg)](https://github.com/gabichuuuuu/SE_HardwareInserter/actions/workflows/ci.yml)
[![CodeQL](https://github.com/gabichuuuuu/SE_HardwareInserter/actions/workflows/codeql.yml/badge.svg)](https://github.com/gabichuuuuu/SE_HardwareInserter/actions/workflows/codeql.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

**Put screws, bolts and pins into a Solid Edge assembly in a few clicks.**
Pick a part or a hole feature, the add-in finds its holes, shows only the hardware that fits and
places one in every hole with the right relations.

[Español](README.es.md)

## Features

- **Hole detection**: click a hole wall (every hole of that feature) or a whole part. Holes are
  grouped by diameter and highlighted; holes that already hold hardware are skipped.
- **Only what fits**: your `.par` library is filtered by the nominal diameter of each file.
- **Placed and constrained**: axial and planar relations, with the head checked against its seat.
  If the add-in can't tell the faces apart, it asks you for two clicks.
- **Drag and drop**: drag any item onto the assembly to place it with Solid Edge's own command.
- **Replace**: swap placed parts for other hardware and keep their relations where possible.
- **Rename**: give placed hardware a new file name without breaking links or relations.
- **Tidy files**: every part used is copied once into a `Hardware` folder next to the assembly.
  Existing files are never overwritten.
- **Updates**: when a new version is out, the panel says so and installs it in one click when
  Solid Edge closes.

## Requirements

- Windows with Solid Edge 2022–2026 (64-bit)
- .NET Framework 4.8 (included in current Windows 10/11)

## Installation

1. Download `SE_HardwareInserterSetup-<version>.exe` from the [latest release](../../releases/latest).
   Releases are unsigned and tested on Solid Edge 2026 only: if Windows SmartScreen warns, click
   **More info** > **Run anyway**.
2. Close Solid Edge and run the installer. No administrator rights needed: it installs for your
   user only.
3. Open an assembly **saved to disk**. The **Insertar Hardware** button (a bolt with an orange
   **+**) is on the **Add Ins** tab of the assembly ribbon, in the **Hardware** group.

### Updates

When the first panel of each Solid Edge session opens, the add-in reads `latest.json` from the
[latest release](../../releases/latest) on GitHub. If a newer version exists, the panel shows
**Hay una versión nueva** with **Actualizar** (update) and **Novedades** (release notes). **Actualizar**
downloads the installer, checks that its SHA-256 matches the published one and leaves it waiting: it
installs by itself when Solid Edge closes.

The check is an anonymous HTTPS request to `github.com` with a generic User-Agent and no machine or
user data. Without network, or if it fails, nothing is shown. To turn it off, set
`"checkForUpdates": false` in `defaults.json` (see [Preparing the library](#preparing-the-library)).

## Quick start

The panel is in Spanish; the labels below are the ones it shows.

1. Click **Insertar Hardware**. The panel docks next to PathFinder and from then on opens by itself
   in every assembly, also after restarting Solid Edge. If you close it with its X, bring it back
   with **Insertar Hardware**.
2. Click **Carpeta...** and choose the root folder of your `.par` library (subfolders included).
   It is remembered.
3. Choose **Operación** or **Pieza**, click **Detectar agujeros** and click in the model.
   Right-click, Enter or Esc to finish.
4. Pick a diameter from the list, then the hardware in the tree. The tree starts with its folders
   closed and remembers the ones you open; it opens all of them while the filter or a detected hole
   narrows it down.
5. Click **Aceptar** (or double-click). Use **Invertir lado de entrada** to flip the side the head
   goes in.

Also in the panel:

- **Guardar como**: name of the copy in `Hardware` (defaults to the library name).
- **Reemplazar seleccionadas**: select placed parts in Solid Edge, pick new hardware, click.
- **Renombrar seleccionada**: select a placed part from `Hardware`, type the new name in
  **Guardar como**, click. A file in use can't be renamed in place, so the add-in saves a copy with
  the new name and switches every part of the assembly that used the old file to it, keeping
  positions and relations. Save the assembly afterwards. The old file stays in `Hardware` in case
  another assembly uses it.
- **Mostrar toda la librería**: also lists, dimmed, what doesn't fit or has no diameter.

## Preparing the library

Each `.par` needs its nominal diameter in a custom property named `d`. A part fits a hole when
its diameter is between 75 % and 100 % of the hole diameter.

To give every user the same library, place a `defaults.json` next to the installed DLLs
(`%LocalAppData%\SE_HardwareInserter\`):

```json
{
  "defaultRootPath": "%USERPROFILE%\\<library path>\\Hardware",
  "diameterPropertyNames": ["d"],
  "checkForUpdates": true
}
```

A folder chosen with **Carpeta...** takes precedence. `diameterPropertyNames` and `checkForUpdates`
are optional; `"checkForUpdates": false` turns the update notice off.

## Known limits

- Only parts placed directly in the active assembly, not inside subassemblies.
- Hardware needs a flat seat face: drag countersunk screws instead.
- A tapped hole modelled at tap-drill size is offered the smaller diameter. Use
  **Mostrar toda la librería**.

## Troubleshooting

| Problem | What to do |
| --- | --- |
| No button on the ribbon | Check that `HKEY_CURRENT_USER\Software\Solid Edge\Add-Ins\{DC87125A-6DBF-43A5-968B-2578CCBFC158}` exists; if not, reinstall. |
| "Guarde el ensamblaje…" | Save the assembly first (Ctrl+S). |
| "Windows no dejó crear la carpeta Hardware…" | Create the `Hardware` folder next to the assembly by hand in File Explorer and try again: the add-in copies into it. If you can't, work on a copy of the assembly in a folder you can write to. |
| "Windows no deja escribir en la carpeta Hardware…" | The add-in copies the hardware next to the assembly and has no write access to that folder (e.g. a read-only shared library). Work on a copy of the assembly in a folder you can write to. |
| A part is missing from the tree | It doesn't fit, has no `d` property or is a cloud-only file. Tick **Mostrar toda la librería**. |
| Anything else | Logs are in `%LocalAppData%\SE_HardwareInserter\logs`. |

## Development

Build, test, installer and release steps are in [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md).

## License

[MIT](LICENSE)
