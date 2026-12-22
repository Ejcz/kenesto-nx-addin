# Kenesto NX add-in

Kenesto PDM inside Siemens NX 2306: check in, check out, see who has what, get the latest versions and keep assemblies healthy, without leaving NX.

It works through **Kenesto Drive**, so no Kenesto API key is needed. The add-in calls the Kenesto commands on Drive's Explorer right-click menu and reads Drive's status tooltip, the same things you'd click by hand.

## Features

- **Check In / Check Out / Undo Check Out**, for a part or a whole assembly, from the Kenesto ribbon tab, the menu, or right-click in the Assembly Navigator. Check In With Comment opens Kenesto's comment window.
- **Status** (an NX dialog): version, who has it checked out, and whether a newer version exists, for every part in the assembly. The status bar shows the work part's status.
- **Refresh to Latest / Refresh Assembly / Force Refresh All**: reload parts that changed on Kenesto, including read-only parts you've modified.
- **Versions, History, Show in Explorer**: open Kenesto Drive's own windows for a part.
- **Health Check** (an NX dialog): finds components, linked geometry and interpart expressions that point outside Kenesto Drive or at files that can't be found (for example a copy on someone's desktop), and replaces them with the Kenesto file.
- **My Check-Outs**: a reminder at startup of what's still checked out to you.
- **Newer-version alerts** while you work (can be turned off).
- **Kenesto User**: the add-in follows whichever account Kenesto Drive is signed in as, including after Impersonate.

## Requirements

- Windows, Siemens NX 2306 (NX Open .NET, .NET Framework 4.x)
- Kenesto Drive installed and signed in

## Install

Run `KenestoNX-Setup.exe` (from this repository's Releases, or build it yourself). No administrator rights are needed. It installs to `%LOCALAPPDATA%\Programs\KenestoNX`, registers the add-in in NX's `custom_dirs.dat`, and adds an entry to Windows › Apps for uninstalling. Restart NX afterwards. Settings and the log are under **Kenesto › Settings** and **Kenesto › Log**.

See [docs/team-guide.md](docs/team-guide.md) for how to use it.

## Build

The NX Open assemblies (`NXOpen.dll`, `NXOpenUI.dll`, `NXOpen.UF.dll`, `NXOpen.Utilities.dll`) belong to Siemens and aren't in this repository. They come with NX in `NXBIN\managed`.

Windows (PowerShell, uses the C# compiler that ships with Windows):

```powershell
.\build.ps1 -NxManaged "C:\Program Files\Siemens\NX2306\NXBIN\managed"
```

Linux/macOS with Mono, copying the four NX assemblies into a folder first:

```bash
NX_MANAGED=/path/to/managed ./build.sh
```

Both produce `bin/KenestoNX.dll` and `bin/KenestoNX-Setup.exe`; the installer carries the DLL, menus, icons and dialogs inside it.

## Repository layout

| Folder | Contents |
|---|---|
| `src/` | The add-in (C#, NX Open .NET) |
| `nx/startup/` | NX menu (`.men`) and ribbon (`.rtb`) files |
| `nx/application/` | Icons (`.bmp`) and NX dialog layouts (`.dlx`) |
| `setup/` | The installer |
| `tools/` | Scripts that generate the icons and dialog layouts |
| `docs/` | Team guide |

## Versions

- `main` holds the latest version. Each release is tagged (`v1.4.5`, `v1.5.8`, …).
- `release-1.4` is the version without the library and BOM tools.
- 1.4 and 1.5 install to the same place, so the last installer run is the one NX loads.

## Limitations

Kenesto Drive has no programming interface, so the add-in depends on the wording of Drive's right-click menu and status tooltip. If a Kenesto Drive update renames them, the matching labels in `src/Drive.cs` need updating.
