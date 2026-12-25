# CLAUDE.md: Kenesto NX add-in

Notes for working on this repository. Read this before changing code. `README.md` is the user-facing overview, and `docs/team-guide.md` is the end-user guide, so keep both current when behaviour changes.

## What it is

An NX Open .NET add-in for **Siemens NX 2306** that brings **Kenesto PDM** into NX. There is **no Kenesto API key**, so everything goes through **Kenesto Drive**, a Windows virtual drive (usually `K:`, found by a volume label containing "kenesto"). The add-in:

- runs the commands on Drive's Explorer right-click **"Kenesto" submenu** (Check Out, Check In, Versions, History, ...) by their labels, through the shell `IContextMenu`;
- reads status (version, checked out by, newer version) from Drive's **Explorer tooltip** (`IQueryInfo`).

The users are a university rocketry team (Liquid Rocketry at Illinois). The repository is public; that's the owner's choice, and the team folder paths in the code are allowed.

## Branches, versions, releases

- `main`: version 1.5.x. Core features, plus the library and BOM tools, Tube Materials, and the NX dialogs for Add to Library and Tube Materials.
- `release-1.4`: version 1.4.x, the core features only. Fixes to shared code (Drive, HealthCheck, check in/out, Kenesto user) usually go to both branches.
- Version number: `public const string Version` in `setup/Setup.cs`, the only place it lives. Bump it for every installer you hand out.
- Releases: tag `1.5.8` style (no `v`), and attach `KenestoNX-Setup-<version>.exe`. 1.4 and 1.5 install to the same folder, so whichever installer ran last wins.

## Build

```powershell
.\build.ps1 -NxManaged "C:\Program Files\Siemens\NX2306\NXBIN\managed"   # Windows, csc from .NET Framework 4.x
```
```bash
NX_MANAGED=/path/to/managed ./build.sh                                     # Mono mcs
```
- The output is `bin/KenestoNX.dll` and `bin/KenestoNX-Setup.exe`. The installer embeds the DLL, `nx/startup/*` and `nx/application/*` as resources named `payload/startup/<file>` and `payload/application/<file>`.
- **Never commit** `NXOpen*.dll` (they belong to Siemens). `lib/`, `bin/`, `*.dll` and `*.exe` are git-ignored.
- **The language level is C# 5**, because the Windows build uses the .NET Framework 4.x `csc`. That means: no `$""` interpolation, no `?.`, no `=>` members, no `nameof`, no tuples, no `out var`. Use anonymous `delegate` lambdas.
- The references are System.Windows.Forms, System.Drawing, System.IO.Compression and System.Xml, plus the four NX assemblies. Ambiguous names: alias `Path`, `Point`, `Size`, `Font` and `Color` where both NXOpen and System.Drawing are in scope, and use `NXOpen.BlockStyler.SelectObject` explicitly.
- While NX is running it locks the installed DLL, so close NX before you reinstall.

## Layout

```
src/            C# add-in
nx/startup/     kenesto_nx.men (MenuScript, VERSION 139), kenesto_nx.rtb (ribbon tab "Kenesto")
nx/application/ icons (24-bit BMP: name.bmp, .2l, .2s, .lc, .sc) + Block UI Styler dialogs (*.dlx)
setup/          Setup.cs (WinForms installer with embedded payload), kenesto.ico
tools/          make_icons.py (Pillow, writes nx/application), make_dialogs.py (generates dlx; see below)
docs/           team-guide.md
```

### Source files

| File | Responsibility |
|---|---|
| `AddIn.cs` | Entry point (`Startup()`, `GetUnloadOption` = AtTermination), registering actions (`Action("KNX_X", title, handler)`), menu and Assembly Navigator context menu, check in / check out / undo / refresh / force refresh, `Target`, `Info()`/`Ask()`, `CheckOutQuiet`, the Kenesto User command |
| `Drive.cs` | Kenesto Drive: finding the drive, `IContextMenu` invocation by label (`InvokeKenestoItem(path, owner, out err, params labels)`), `KenestoMenuItems`, tooltip status (`GetStatus`/`GetStatuses` with 4 STA threads), `DriveStatus` (IsCheckedOut, CheckedOutBy, CheckedOutByMe, Version, NewerAvailable, Available), SHChangeNotify refresh |
| `Support.cs` | `Config` (an ini next to the add-in; `Config.Get/Set`, default keys list), `Log` (`%LOCALAPPDATA%\KenestoNX\KenestoNX.log`), `Notifier` (an STA helper thread: `Invoke`, `Post`, `Debounce`) |
| `Forms.cs` | WinForms windows (progress, status, warning), `Front.Bring`, `ScaledForm` / `UiScale` (high-DPI scaling, see below) |
| `StatusDialog.cs` | Status NX dialog (`kenesto_status.dlx`) |
| `HealthCheck.cs` | Health Check (`kenesto_health.dlx`): components, WAVE links and interpart expressions outside K: or missing; replacing them with `ReplaceComponentBuilder` / `ChangeInterpartReferences` |
| `FileIndex.cs` | Finding files on K: by name for replacement candidates; `CheckoutLog` (files the add-in checked out) |
| `Team.cs` | My Check-Outs reminder, newer-version alerts (`VersionWatch`) |
| `Library.cs` | 1.5: `LibraryEntry`, `LibraryRules` (naming), `LibraryStore` (per-category spreadsheets), `LibraryAttributes`, `SharedCodes` (`Library Codes.xlsx`), `SystemsList`, `Csv`, `Num` |
| `LibraryCommands.cs` | 1.5: Add to Library flow, Update Library Spreadsheets, Sync Library Attributes, Vehicles & Systems, plus the WinForms fallback `LibraryForm` |
| `LibraryDialog.cs` | 1.5: Add to Library NX dialog (`kenesto_library.dlx`) |
| `Bom.cs` | 1.5: BOM and Tube Cut List to xlsx, tube stock description, tube material resolution |
| `TubeGeometry.cs` | 1.5: straights, bends and YBC from the tube centreline (lines + arcs) |
| `TubeMaterials.cs` / `TubeMaterialDialog.cs` | 1.5: Tube Materials (WinForms fallback / NX dialog `kenesto_tubemat.dlx`) |
| `Xlsx.cs` | 1.5: a minimal xlsx writer and reader (no Excel needed), styles 0 to 7 (7 = text `@`) |

## Rules that keep it working

1. **NX Open is touched only on NX's own thread.** NX shows "NX Open call happened while not on the main thread" if you break this (it happened once with `BasePart.Leaf`). Read every NX value *before* `Notifier.Invoke` and pass plain strings in.
2. **Kenesto Drive and shell work go on the `Notifier` thread**, which is STA. Use `Notifier.Invoke` from NX's thread. WinForms windows also run there, so `ShowDialog` inside `Notifier.Invoke`.
3. **NX Block Styler dialogs run on NX's thread.** Keep every callback delegate in a list for the life of the dialog (`_keep`), or the GC collects them. Compare blocks by `block.Name`, not by reference.
4. Releasing COM: guard `Marshal.ReleaseComObject` with `Marshal.IsComObject`, because Drive's shell extension is managed (SharpShell). `IQueryInfo` is called through the raw vtable (slot 3), since a managed cast fails.
5. `BasePart.Reopen` returns a **new** part object, and the old one is dead. Use the return value, or fall back to finding it again by path.
6. After a check-out, Drive may place a newer file on K:. `ReloadIfNewerOnDisk` reloads it, otherwise NX refuses to save ("newer version available").
7. A file name with no folder (for example `Rocket_LaunchRail_Assembly.prt`) usually means NX couldn't find the file. Check `BasePart.PartLoadState == NotLoaded` rather than trusting that the part exists.
8. **Kenesto user identity:** `Config.MyKenestoName` is learned from check-outs. Right after a successful check-out, whoever Drive shows as owner *is* the current Drive account, so the add-in switches automatically (this handles Kenesto's Impersonate). Check-in asks before switching. Keep that behaviour.
9. New files the add-in creates on K: (spreadsheets, library parts) start out "checked out" in Kenesto Drive. Check them in with `LibraryStore.CheckInNew`, or add them to `CheckoutLog` so My Check-Outs shows them.

## Kenesto Drive menu labels

Labels are matched by name, normalized to lower case without spaces or punctuation. Known labels: `Check Out`, `Check In`, `Versions`, `History`. Undo check-out tries several labels: "Undo Check Out", "Discard Check Out", "Cancel Check Out", "Undo Checkout", "Discard Checkout", "Release Check Out", and **the real one hasn't been confirmed**. With `LogContextMenus=true`, every menu found is written to the log, so read the log when a label changes after a Drive update.

## NX UI files

- **Icons:** 24-bit BMPs in `nx/application`, with the sizes `.bmp`, `.2l`, `.2s`, `.lc`, `.sc` (PNGs show up as stars in NX). Generate them with `tools/make_icons.py`, and add new icons by appending to that script.
- **Menu and ribbon:** a new command needs (a) `Action("KNX_...")` in `AddIn.RegisterActions`, (b) a `BUTTON` in `kenesto_nx.men` with `ACTIONS` set to the same name, (c) optionally a ribbon entry in `kenesto_nx.rtb`, (d) an icon.
- **Dialogs (`*.dlx`) are generated, not drawn.** `tools/make_dialogs.py` copies blocks out of two NX sample dialogs (`AECAssemblyReport.dlx`, `Simcenter_AirRegion_Dialog.dlx`; they're Siemens', aren't in the repo, and are passed as arguments). Templates: group, tree, button, string, enum, selection from AEC; double, toggle from Simcenter. Attachments are reset to default (vertical stacking). Enum members are set at runtime with `SetEnumMembers`. Tree cells are edited through `SetAskEditControlHandler` (return `ControlType.ComboBox` after `SetEditOptions`) plus `SetOnEditOptionSelectedHandler`. `kenesto_status.dlx` and `kenesto_health.dlx` came from older generator scripts that aren't in the repo; edit those dlx files carefully by hand.
- If an NX dialog fails to open, Add to Library and Tube Materials fall back to their WinForms versions and log it.
- **High DPI:** NX draws text at the real screen DPI while WinForms lays out at 96 dpi. Every WinForms window derives from `ScaledForm`, which measures the text size and scales the layout in `OnLoad`. Don't add `AutoScaleMode` on top of it.

## Library and naming rules (1.5)

- The library root is detected from paths containing `\LRI Libraries\` (setting `LibraryRoots=`, `|`-separated). The category is the first folder below the root: Fittings, Valves, Components, Screws, Stock, O-Rings.
- File name: `MATERIAL_TYPE_PORT1_PORT2..._VENDORCODE+PN.prt`, for example `SS_TEE_JICm-8_JICm-8_NPTm-8_MC50695K385.prt`, `SS_AD_JICm-2_JICm-2_TISS-2403-02-02.prt`.
  - Materials: SS, CS, AL. PT and PG have no material.
  - Types: TEE (side ports first), AD, RD, NT, SL, SW, CR, EL90, EL45, MAN-n (inlet first), PL, PT, PG, BV.
  - Port = TYPE + gender (m/f) + `-` + dash (n/16 inch), for example `JICm-12`, `ORBf-8`. Ports are joined with `_` (the old style used `x`, which is still parsed and flagged).
  - Vendor codes: MC McMaster, BR Brennan, TI Titan Fittings, RA Racetronix, TD Transducers Direct. Brennan and Titan are interchangeable (the CAD comes from Brennan): `SuggestTitanFromBrennan`. Links are built for McMaster (`mcmaster.com/<PN>/`) and Brennan (`brennaninc.com/<pn-lowercase>/`).
  - Screws, Stock and O-Rings use free-form names plus Size.
- Spreadsheets: `<root>\<Category>\<Category> Library.xlsx`, **the master copy**. Cells are text-formatted so Excel can't turn `2403-02-02` into a date; `RepairDates` restores mangled part numbers from the file name. 1.5.0 wrote `.csv`, which is still read when no `.xlsx` exists. The Stock sheet is keyed by name + Material.
- Attributes on library parts: CATEGORY, TYPE, **LIB_MATERIAL** (not MATERIAL, because NX resets that to the assigned NX material), PORTS, SIZE, DESCRIPTION, VENDOR, MPN, ALT_VENDOR, ALT_MPN, LINK, PRICE, PRICE_UNIT, MASS, MASS_UNIT. Asserted mass is set through `UFWeight.AssertPartProps`.
- Team-added codes go in `Library Codes.xlsx` in the library root (lists LibraryVendors / LibraryTypes / LibraryMaterials / LibraryPortTypes), merged with the built-in codes and local settings.
- Custom part names: `PART_NAME-SUBSYSTEM-SYSTEM-VEHICLE` (`_ASSY` suffix for assemblies), interfaces `INT-AxB-LEVEL-...-VEHICLE`, checked against `Vehicles and Systems.csv`. That file defaults to `K:\rocket.illinois.edu\Liquid Rocketry at Illinois\Libraries\Organization\` (`SystemsFile=` overrides it). The vehicles/systems list only checks names; it doesn't rename anything.

## Tubing (1.5)

- Tubes are NX Routing **stock features** in assemblies (`part.RouteManager.Stocks`). NX keeps no stock name, only the OD. The add-in names a tube `TUBE_<OD>_<WALL>` using the team's code: digits with the decimal point after the first digit, so `05` = 0.5 in and `012` = 0.12 in. The wall is measured from the tube body's cylindrical faces (`UFModl.AskFaceData`).
- Material: the routing characteristic `MATERIAL` on the stock (per-tube override), otherwise the `TUBE_MATERIAL` attribute of the assembly that holds the tube, otherwise of its parents up to the displayed part (`Bom.ParentOf`).
- The bend table comes from `TubeGeometry` (lines + arcs chained end to end). NX's `BendReportManager` is the fallback for paths with splines. The Check column flags tubes that start or end in a bend, and straights shorter than the OD.

## User preferences, already decided

- Health Check **always shows matches** and lets the user confirm each replacement (no silent auto-fix).
- Newer-version alerts must be possible to turn off (`NewVersionCheckMinutes`).
- The "modifying a part that isn't checked out" warning is **off** (`WarnOnModify=false`): the team opens assemblies read-only all the time.
- Refresh reloads modified parts that aren't checked out to you, and discards those changes (`RefreshDiscardsReadOnlyChanges=true`).
- **Release is out of scope** for now.
- BOM tubing shows totals only; per-segment detail goes in the separate cut list.

## Testing

Nothing here can run inside NX, so the user tests and sends screenshots and the log. Before handing out an installer:
1. Build both branches if shared code changed.
2. Check that the installer extracts everything (`/install /quiet` installs silently; `/uninstall` removes it).
3. Say clearly what was tested outside NX and what still needs testing in NX.

**Still unconfirmed in NX:** the two generated dialogs (Add to Library, Tube Materials), asserted mass, the measured tube wall and the `TUBE_` names, the DPI scaling, the Undo Check Out label, and the Impersonate auto-switch.

## Commits

End commit messages with:
```
Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>
```
