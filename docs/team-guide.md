# Kenesto add-in for NX 2306 — team guide (version 1.5: BOM + Library)

Check files in and out of Kenesto, see who has what, get the latest versions, make BOMs and add parts to the library, without leaving NX.

## Before you install

- **NX 2306** (other NX versions need a different build of the add-in)
- **Kenesto Drive** installed, signed in, and showing your files on its drive (K:)
- Your NX license must allow in-house add-ins. If NX refuses to load it, tell whoever shared this with you.

## Install

1. **Close NX.**
2. Run **KenestoNX-Setup-1.5.exe** and click **Install**.
   - Windows may show *"Windows protected your PC"* because the installer isn't code-signed.
     Click **More info**, then **Run anyway**.
   - No admin rights are needed; it installs for your Windows user only.
3. Start NX. A **Kenesto** tab appears on the ribbon.
   If you don't see it, right-click an empty part of the ribbon and tick **Kenesto**.

**To update or switch versions:** close NX and run the other setup. Version 1.4 and 1.5 install to the same place, so the last one you ran is the one NX loads. Your settings are kept.
**To remove:** Windows Settings → Apps → *Kenesto add-in for NX* → Uninstall (or run the setup and click Uninstall).

## Daily use

| You want to… | Do this |
|---|---|
| Edit a part | Select it (or make it the work part) → **Check Out** |
| Save your work back to Kenesto | **Check In** (it saves first), or **Check In With Comment** |
| Give up your changes | **Undo Check Out** |
| Get everyone else's latest changes | **Refresh to Latest**, or **Refresh Assembly to Latest** for the whole assembly |
| Reload everything you have open, no matter what | **Force Refresh All** (asks before dropping changes to parts checked out to you) |
| See who has what | **Status** — green lock = yours, red = someone else's, yellow = newer version exists. Right-click rows for commands |
| Look at old versions | **Versions** or **History** (opens Kenesto Drive's windows) |
| Find desktop/local copies in an assembly | **Health Check** — lists every part, link and expression used from outside Kenesto Drive, shows where it's used, and replaces it with the Kenesto file you pick |
| See what you still have checked out | **My Check-Outs** — check in or undo several at once |

All commands are also on the **right-click menu** of components in the Assembly Navigator, under **Kenesto**.
The **status bar** at the bottom of NX shows the work part's version and who has it checked out.

### Health Check

1. Open the assembly and click **Health Check** (Team group).
2. Each row is a file used from outside Kenesto Drive (e.g. a copy on someone's desktop). Expand it to see where it's used:
   a component (with its place in the assembly), interpart expressions, or linked geometry.
3. The **Replace with** column shows the matching file on Kenesto Drive. If there are several, or none,
   right-click the row to pick one or browse for it.
4. Click **Fix Selected**. Components are replaced (keeping constraints) and expressions are repointed.
   The parts that change must be checked out to save the fix; right-click > *Check out the parts that need changing*.
5. Linked (WAVE) geometry can't always be redirected automatically; the Result column tells you if one needs a look.
   NX's **Undo** reverses a fix.

If the assembly has components NX didn't load (it shows a *"Warnings while opening"* list of files it couldn't find), Health Check offers to load them. Ones whose files still can't be found are listed as **NOT LOADED - file not found**, with their place in the assembly, so you can replace them with the Kenesto copy.

The first run lists the part files on Kenesto Drive, which can take a minute; after that the list is reused for a day
(**Search Drive Again** refreshes it).

### Reminders and alerts

- When NX starts, and when you close your last Kenesto part, the add-in lists anything still checked out to you, including the library spreadsheets and the vehicles/systems list. **My Check-Outs** from the menu also checks every library part.
- Files the add-in creates (new library spreadsheets, parts added to the library) are checked in for you, or offered for check-in.
- Every 15 minutes it checks whether teammates checked in newer versions of parts you have open.
  Change or turn off (0) with `NewVersionCheckMinutes` in **Kenesto > Settings**; turn the reminder off with `CheckOutReminder=false`.

### Good to know

- **The first check-out** teaches the add-in your name as Kenesto shows it. If it asks *"Is that you?"*, answer Yes for your own name.
- **Opening an assembly without checking out is fine.** Parts you haven't checked out are read-only.
- **Refresh to Latest** reloads parts that changed in Kenesto. If NX shows a part as modified but it isn't checked out to you,
  Refresh reloads it anyway (those changes couldn't be saved). Parts checked out to you with unsaved changes are never thrown away.
- Kenesto Drive's tooltip must show **Version** and **Checked out by** (Drive's tooltip settings) — the add-in reads them.

## Library and BOM (new in 1.5)

### Bill of Materials
Open the assembly and click **Bill of Materials**. You get an Excel file (saved in *Documents\Kenesto BOMs* by default) with these sheets:

- **Summary**: counts and total cost.
- **Library parts**: everything from the library folders (or named by the library rules), grouped by category. Shows vendor, MPN, alternate vendor/MPN, qty, unit price, line total, link and ports. Prices come from the library spreadsheets.
- **Custom parts**: your own parts and assemblies. Each name is checked against `PART_NAME-SUBSYSTEM-SYSTEM-VEHICLE`, `_ASSY` for assemblies and `INT-AxB-…` for interfaces, using the vehicles/systems list.
- **Tubing**: NX Routing stock (tube features in your assemblies; no need to make them models) as total length per tube size (OD × wall, material), with cost if the Stock spreadsheet has a price per ft/in/m.
- **Structure**: the indented assembly tree.

### Tube Cut List and Bends
Gives an Excel file with three sheets: cut length and number of bends per tube, plus a **Check** column (tube starts or ends in a bend, or a straight between bends shorter than the tube OD); every straight and bend in order; and the YBC bend table (feed, rotation, bend angle, radius). The bends are worked out from each tube's centreline, so every tube gets a table.

### Tube Materials
NX keeps only the tube's size, so the add-in names each tube from its OD and the wall it measures on the tube solid, e.g. `TUBE_05_012` (½" OD × 0.12" wall: the decimal point goes after the first digit). Tubes don't carry a material, and the same stock is used for different materials. **Tube Materials** (an NX dialog) sets it. You can pick tubes right in the graphics window:

- **Default per assembly**: the top grid lists the displayed assembly and every assembly with tubes. A sub-assembly set to *(inherit)* uses its parent's default. Stored as the `TUBE_MATERIAL` attribute of the assembly.
- **Override per tube**: the bottom grid lists every tube. Leave it on *(assembly default)* unless the tube is different. Stored on the tube itself (routing characteristic `MATERIAL`).
- Select tubes in NX before starting and they're pre-selected; **Set selected rows to…** changes them together.
- **Apply** checks out the assemblies that change if needed, and offers to save them. Check them in afterwards.

The BOM's Tubing sheet totals by tube and material, and the cut list shows each tube's material and where it came from. Prices for tubing go in the Stock spreadsheet: one row per tube name and material (e.g. `TUBE_05_012` + SS, `TUBE_05_012` + AL), or one row with no material to cover all of them.

### Add to Library
Select a part (or make it the work part) and click **Add to Library**. It opens as an NX dialog. Pick the category and fill in the fields; set ports in the Ports table by clicking a cell. The file name builds itself as you type, following the team rules. For example, SS + Tee + JICm-8, JICm-8, NPTm-8 + Brennan 2603-08-08-08-SS gives `SS_TEE_JICm-8_JICm-8_NPTm-8_BR2603-08-08-08-SS.prt`.

- If you pick Brennan, Titan is filled in as the alternate with the matching part number (check it).
- McMaster and Brennan parts get their link automatically. Parts imported from a vendor STEP and named after the part number (e.g. `3474-04-04-NWO`, `50715K831_…`) get the vendor and part number filled in.
- **Mass**: the weight from the vendor's site. It's saved as the MASS attribute and set as NX's asserted mass, so assembly weights use it.
- **Screws, stock and O-rings** keep a name you type. **Stock** only adds a spreadsheet row; no part file is copied.

Clicking **Add to Library** saves the part into `<library>\<category>\`, writes the fields as part attributes, and adds a row to that category's spreadsheet. Your original file stays where it was, and assemblies switch to the library copy when you save them. Check the new part in afterwards.

For a part that's already in the library, the same command updates its attributes and spreadsheet row. It offers to check the part out first.


**Customize** (bottom of the Add to Library dialog):
- **Use My Own File Name**: type the name yourself instead of the generated one.
- **Add to List / Remove From List**: add a vendor, type, material or port type code (e.g. vendor `SW` = Swagelok). It's saved in `Library Codes.xlsx` in the library folder, so everyone's add-in knows it (checked out and in for you).

### Library spreadsheets
Each category folder has its own Excel spreadsheet, for example `Fittings\Fittings Library.xlsx`. Part-number and port columns are formatted as text, so Excel won't turn numbers like 2403-02-02 into dates. (Version 1.5.0 used .csv files. Run **Update Library Spreadsheets** once to convert them; any part numbers Excel had already turned into dates are restored from the file names.) **The spreadsheet is the master copy.**

- **Update Library Spreadsheets** adds a row for every library file not listed yet, filled in from the file name, and lists names that don't follow the rules.
- **Sync Library Attributes** copies the spreadsheet values into the attributes of the library parts loaded in NX. It checks them out, saves, and offers to check them back in.
- Add prices, links and notes straight in the spreadsheet. Check it out in Kenesto first, then check it in.

### Vehicles and Systems
The list lives in `K:\rocket.illinois.edu\Liquid Rocketry at Illinois\Libraries\Organization\`. It's only used to check custom part names in the BOM; it doesn't rename anything.

**Vehicles and Systems** opens the list that custom names are checked against (vehicle, system, subsystem; one row each). Add new vehicles, test stands, systems or subsystems as rows. Check it out first, then check it in.

### Settings for the library (Kenesto > Settings)
- `LibraryRoots=`: the library folder. It's found automatically the first time you open a part from *LRI Libraries*. Change it when the libraries move to the organization folder; separate several folders with `|`.
- `LibraryVendors=`: extra supplier codes, e.g. `TD:Transducers Direct|SW:Swagelok`. Built in: MC, BR, TI, RA.
- `LibraryTypes=` and `LibraryMaterials=`: extra type and material codes in the same `CODE:Name` form.
- `SystemsFile=`: a different place for the vehicles/systems list. When empty it's `Libraries\Organization\Vehicles and Systems.csv` on Kenesto Drive.

## Impersonate and other Kenesto accounts
The add-in learns which Kenesto account is "you" from your check-outs. If Kenesto Drive is signed in as someone else, for example after **Impersonate** in Kenesto, the add-in notices at the next check-out and follows it. Check-in also asks: *"Is Kenesto Drive signed in as … right now?"* **Kenesto › Kenesto User** shows which name it's using and can reset it.

## If something goes wrong

- **Kenesto > Log** opens the add-in's log. Send it along with a description of what happened.
- **Kenesto > Settings** opens the settings file (each setting is explained inside).
