# Kenesto add-in for NX 2306 — team guide

Check files in and out of Kenesto, see who has what, and get the latest versions, without leaving NX.

## Before you install

- **NX 2306** (other NX versions need a different build of the add-in)
- **Kenesto Drive** installed, signed in, and showing your files on its drive (K:)
- Your NX license must allow in-house add-ins. If NX refuses to load it, tell whoever shared this with you.

## Install

1. **Close NX.**
2. Run **KenestoNX-Setup.exe** and click **Install**.
   - Windows may show *"Windows protected your PC"* because the installer isn't code-signed.
     Click **More info**, then **Run anyway**.
   - No admin rights are needed; it installs for your Windows user only.
3. Start NX. A **Kenesto** tab appears on the ribbon.
   If you don't see it, right-click an empty part of the ribbon and tick **Kenesto**.

**To update:** close NX and run the new KenestoNX-Setup.exe. Your settings are kept.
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

- When NX starts, and when you close your last Kenesto part, the add-in lists anything still checked out to you.
- Every 15 minutes it checks whether teammates checked in newer versions of parts you have open.
  Change or turn off (0) with `NewVersionCheckMinutes` in **Kenesto > Settings**; turn the reminder off with `CheckOutReminder=false`.

### Good to know

- **The first check-out** teaches the add-in your name as Kenesto shows it. If it asks *"Is that you?"*, answer Yes for your own name.
- **Opening an assembly without checking out is fine.** Parts you haven't checked out are read-only.
- **Refresh to Latest** reloads parts that changed in Kenesto. If NX shows a part as modified but it isn't checked out to you,
  Refresh reloads it anyway (those changes couldn't be saved). Parts checked out to you with unsaved changes are never thrown away.
- Kenesto Drive's tooltip must show **Version** and **Checked out by** (Drive's tooltip settings) — the add-in reads them.

## Impersonate and other Kenesto accounts
The add-in learns which Kenesto account is "you" from your check-outs. If Kenesto Drive is signed in as someone else, for example after **Impersonate** in Kenesto, the add-in notices at the next check-out and follows it. Check-in also asks: *"Is Kenesto Drive signed in as … right now?"* **Kenesto › Kenesto User** shows which name it's using and can reset it.

## If something goes wrong

- **Kenesto > Log** opens the add-in's log. Send it along with a description of what happened.
- **Kenesto > Settings** opens the settings file (each setting is explained inside).
