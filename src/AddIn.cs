// AddIn.cs - the NX side: menu commands, part events and the right-click menu.
//
// Threading rule: NX Open is only called on NX's own thread (inside menu callbacks and
// part events). Everything that talks to Kenesto Drive runs on the Notifier thread.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using NXOpen;
using NXOpen.Assemblies;
using NXOpen.MenuBar;
using NXOpen.UF;

namespace KenestoNX
{
    internal class Target
    {
        public string Path;
        public string Name;
        public BasePart Part;   // null if the component is not loaded
        public bool Modified;
    }

    public static class AddIn
    {
        private static Session _s;
        private static UI _ui;
        private static bool _started;

        // NX keeps only native pointers to these delegates, so we must keep them alive.
        private static readonly List<Delegate> _keepAlive = new List<Delegate>();

        // When each part's file was loaded into NX (to know what needs reloading).
        private static readonly Dictionary<string, DateTime> _loadedFileTime = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, DateTime> _openedAt = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> _modifyChecked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> _pendingOpen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> _pendingModify = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> _loggedMenus = new HashSet<string>();

        // Kenesto parts open in NX right now (read by the background newer-version check).
        internal static readonly HashSet<string> OpenKenestoParts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // The last Assembly Navigator right-click, so commands picked from it act on the right part.
        private static DateTime _lastNavMenuAt = DateTime.MinValue;
        private static string _lastNavMenuContext = "";
        private static int _lastNavMenuComponents;

        private static readonly string[] ComponentMenuButtons = {
            "KNX_CHECK_OUT", "KNX_CHECK_IN", "KNX_CHECK_IN_COMMENT", "KNX_UNDO_CHECK_OUT",
            "-", "KNX_REFRESH", "KNX_STATUS", "KNX_VERSIONS", "KNX_HISTORY", "KNX_EXPLORER"
        };

        // ------------------------------------------------------------------ entry points

        /// Called by NX at start-up when this DLL is in a "startup" folder.
        public static int Startup()
        {
            if (_started) return 0;
            _started = true;
            try
            {
                EnsureSession();
                // NX may load this DLL a second time in the same session; register only once per process.
                if (Environment.GetEnvironmentVariable("KENESTONX_STARTED") == "1")
                {
                    Log.Info("Add-in already running in this NX session; second load ignored.");
                    return 0;
                }
                Environment.SetEnvironmentVariable("KENESTONX_STARTED", "1");
                Log.Info("==== Kenesto add-in starting (" + System.Reflection.Assembly.GetExecutingAssembly().Location + ")");
                RegisterActions();
                RegisterPartEvents();
                RegisterContextMenu();
                // Reminder for check-outs left over from earlier sessions, and the newer-version check.
                if (Config.CheckOutReminder) Notifier.Debounce("startup-reminder", 60000, delegate { Reminder.Show(false); });
                Notifier.Post(VersionWatch.Start);
                Log.Info("Kenesto add-in ready. Settings: " + Config.FilePath);
            }
            catch (Exception ex)
            {
                Log.Error("Start-up failed", ex);
            }
            return 0;
        }

        /// For testing without installing: File > Execute > NX Open runs this.
        /// (Ribbon and menu buttons only appear when installed in a startup folder.)
        public static void Main(string[] args)
        {
            Startup();
            EnsureSession();
            Guard("Status", CmdStatus);
        }

        private static void EnsureSession()
        {
            if (_s == null) _s = Session.GetSession();
            if (_ui == null) _ui = UI.GetUI();
        }

        public static int GetUnloadOption(string arg)
        {
            // Stay loaded: NX calls back into this DLL for menu clicks and part events.
            return (int)Session.LibraryUnloadOption.AtTermination;
        }

        // ------------------------------------------------------------------ registration

        private static void RegisterActions()
        {
            MenuBarManager mbm = _ui.MenuBarManager;
            Action("KNX_CHECK_OUT", "Check Out", delegate { CmdCheckOut(false); });
            Action("KNX_CHECK_IN", "Check In", delegate { CmdCheckIn(false, false); });
            Action("KNX_CHECK_IN_COMMENT", "Check In With Comment", delegate { CmdCheckIn(false, true); });
            Action("KNX_UNDO_CHECK_OUT", "Undo Check Out", CmdUndoCheckOut);
            Action("KNX_CHECK_OUT_ASSY", "Check Out Assembly", delegate { CmdCheckOut(true); });
            Action("KNX_CHECK_IN_ASSY", "Check In Assembly", delegate { CmdCheckIn(true, false); });
            Action("KNX_REFRESH", "Refresh to Latest", delegate { CmdRefresh(false); });
            Action("KNX_REFRESH_ASSY", "Refresh Assembly to Latest", delegate { CmdRefresh(true); });
            Action("KNX_FORCE_REFRESH_ALL", "Force Refresh All", CmdForceRefreshAll);
            Action("KNX_HEALTH", "Health Check", delegate { HealthDialog.Run(_s); });
            Action("KNX_REMINDER", "My Check-Outs", delegate { Notifier.Post(delegate { Reminder.Show(true); }); });
            Action("KNX_STATUS", "Status", CmdStatus);
            Action("KNX_USER", "Kenesto User", CmdUser);
            Action("KNX_BOM", "Bill of Materials", delegate { Bom.Run(_s); });
            Action("KNX_TUBES", "Tube Cut List and Bends", delegate { Bom.RunTubes(_s); });
            Action("KNX_TUBE_MAT", "Tube Materials", delegate { TubeMaterials.Run(_s, _ui); });
            Action("KNX_LIB_ADD", "Add to Library", delegate { LibraryCommands.AddToLibrary(_s); });
            Action("KNX_LIB_SHEETS", "Update Library Spreadsheets", delegate { LibraryCommands.UpdateSheets(_s); });
            Action("KNX_LIB_SYNC", "Sync Library Attributes", delegate { LibraryCommands.SyncAttributes(_s); });
            Action("KNX_SYSTEMS", "Vehicles and Systems", delegate { LibraryCommands.OpenSystems(); });
            Action("KNX_VERSIONS", "Versions", delegate { CmdDriveWindow("Versions"); });
            Action("KNX_HISTORY", "History", delegate { CmdDriveWindow("History"); });
            Action("KNX_EXPLORER", "Show in Explorer", CmdExplorer);
            Action("KNX_SETTINGS", "Settings", delegate { OpenInNotepad(Config.FilePath); });
            Action("KNX_LOG", "Log", delegate { OpenInNotepad(Log.FilePath); });
        }

        private static void Action(string name, string title, System.Action body)
        {
            MenuBarManager.ActionCallback cb = delegate (MenuButtonEvent e)
            {
                try
                {
                    string[] anc = e.GetMenuAncestors();
                    Log.Info("Clicked '" + title + "' from menu bar '" + e.MenuBarName + "' via [" + string.Join(" > ", anc ?? new string[0]) + "]");
                }
                catch { }
                Guard(title, body);
                return MenuBarManager.CallbackStatus.Continue;
            };
            _keepAlive.Add(cb);
            _ui.MenuBarManager.AddMenuAction(name, cb);
        }

        private static void Guard(string title, System.Action body)
        {
            Config.Reload();
            Log.Info("Command: " + title);
            try { body(); }
            catch (Exception ex)
            {
                Log.Error("Command '" + title + "' failed", ex);
                Error(title, "Something went wrong:\n" + ex.Message + "\n\nDetails are in the log:\n" + Log.FilePath);
            }
        }

        private static void RegisterPartEvents()
        {
            PartCollection.PartOpenedHandler opened = OnPartOpened;
            PartCollection.PartModifiedHandler modified = OnPartModified;
            PartCollection.PartSavedHandler saved = OnPartSaved;
            PartCollection.PartClosedHandler closed = OnPartClosed;
            _keepAlive.Add(opened); _keepAlive.Add(modified); _keepAlive.Add(saved); _keepAlive.Add(closed);
            _s.Parts.AddPartOpenedHandler(opened);
            _s.Parts.AddPartModifiedHandler(modified);
            _s.Parts.AddPartSavedHandler(saved);
            _s.Parts.AddPartClosedHandler(closed);
            PartCollection.WorkPartChangedHandler work = delegate (BasePart p) { UpdateStatusLine(false); };
            _keepAlive.Add(work);
            _s.Parts.AddWorkPartChangedHandler(work);
        }

        private static void RegisterContextMenu()
        {
            MenuBarManager.ConfigureContextMenu cb = ConfigureContextMenu;
            _keepAlive.Add(cb);
            _ui.MenuBarManager.RegisterConfigureContextMenuCallback("KenestoNX", "Adds Kenesto commands for selected components", cb);
        }

        // ------------------------------------------------------------------ right-click menu

        private static int ConfigureContextMenu(ContextMenu menu, ContextMenuProperties props)
        {
            try
            {
                string context = props.Context ?? "", location = props.Location ?? "";
                int components = 0;
                Selection sel = _ui.SelectionManager;
                int n = sel.GetNumSelectedObjects();
                for (int i = 0; i < n; i++)
                    if (sel.GetSelectedTaggedObject(i) is Component) components++;

                if (Config.LogContextMenus)
                {
                    string key = context + "|" + location + "|" + (components > 0);
                    if (_loggedMenus.Add(key))
                        Log.Info("Right-click menu: context='" + context + "' location='" + location + "' selected components=" + components);
                }
                bool navigator = string.Equals(location, "ANT", StringComparison.OrdinalIgnoreCase);
                if (navigator)
                {
                    _lastNavMenuAt = DateTime.Now;
                    _lastNavMenuContext = context;
                    _lastNavMenuComponents = components;
                }
                if (components == 0 && !navigator) return 0;

                MenuBarManager mbm = _ui.MenuBarManager;
                menu.AddSeparator(-1);
                ContextMenu sub = menu.AddSubmenu("Kenesto", -1);
                foreach (string b in ComponentMenuButtons)
                {
                    if (b == "-") { sub.AddSeparator(-1); continue; }
                    MenuButton btn = mbm.GetButtonFromName(b);
                    if (btn != null) sub.AddMenuButton(btn, -1);
                }
            }
            catch (Exception ex)
            {
                Log.Error("Right-click menu setup failed", ex);
            }
            return 0;
        }

        // ------------------------------------------------------------------ part events

        private static void OnPartOpened(BasePart part)
        {
            try
            {
                string path = part.FullPath;
                RememberFileTime(path);
                if (Drive.IsOnKenestoDrive(path)) lock (OpenKenestoParts) OpenKenestoParts.Add(path);
                try { LibraryStore.DetectRootFrom(path); } catch { }
                // Components loaded together with an assembly may not each get their own event.
                foreach (BasePart p in _s.Parts)
                {
                    try
                    {
                        string pp = p.FullPath;
                        bool have; lock (_loadedFileTime) have = _loadedFileTime.ContainsKey(pp);
                        if (!string.IsNullOrEmpty(pp) && !have) RememberFileTime(pp);
                    }
                    catch { }
                }
                if (!Config.WarnOnOpen || !Drive.IsOnKenestoDrive(path)) return;
                lock (_pendingOpen) _pendingOpen.Add(path);
                Notifier.Debounce("open", 2500, CheckOpenedParts);
            }
            catch (Exception ex) { Log.Error("Part-opened handler failed", ex); }
        }

        private static void OnPartModified(BasePart part)
        {
            try
            {
                if (!Config.WarnOnModify) return;
                string path = part.FullPath;
                if (!Drive.IsOnKenestoDrive(path)) return;
                DateTime opened;
                // NX also reports "modified" while it is still loading/updating a part; ignore that.
                if (_openedAt.TryGetValue(path, out opened) && (DateTime.Now - opened).TotalSeconds < 8) return;
                if (!_modifyChecked.Add(path)) return;
                lock (_pendingModify) _pendingModify.Add(path);
                Notifier.Debounce("modify", 1500, CheckModifiedParts);
            }
            catch (Exception ex) { Log.Error("Part-modified handler failed", ex); }
        }

        private static void OnPartSaved(BasePart part)
        {
            try { RememberFileTime(part.FullPath); } catch { }
        }

        private static void OnPartClosed(BasePart part)
        {
            try
            {
                string p = part.FullPath;
                lock (_loadedFileTime) _loadedFileTime.Remove(p);
                _openedAt.Remove(p); _modifyChecked.Remove(p);
                bool last;
                lock (OpenKenestoParts) { OpenKenestoParts.Remove(p); last = OpenKenestoParts.Count == 0; }
                // Closed the last Kenesto part: remind about anything still checked out.
                if (last && Drive.IsOnKenestoDrive(p) && Config.CheckOutReminder)
                    Notifier.Debounce("reminder", 3000, delegate { Reminder.Show(false); });
            }
            catch { }
        }

        // ------------------------------------------------------------------ status bar

        /// Shows the work part's Kenesto status in NX's status bar (bottom of the window).
        internal static void UpdateStatusLine(bool fresh)
        {
            try
            {
                if (!Config.StatusLine) return;
                BasePart work = _s.Parts.BaseWork;
                if (work == null) return;
                string path = work.FullPath;
                if (!Drive.IsOnKenestoDrive(path)) { UFSession.GetUFSession().Ui.SetStatus(""); return; }
                DriveStatus st = fresh ? null : Drive.Cached(path, 30);
                if (st == null) st = Notifier.Invoke(delegate { return Drive.GetStatus(path); });
                UFSession.GetUFSession().Ui.SetStatus(StatusText(work.Leaf, st, work.IsModified));
            }
            catch (Exception ex) { Log.Error("Status bar update failed", ex); }
        }

        internal static string StatusText(string name, DriveStatus st, bool modified)
        {
            if (!st.Available) return "Kenesto:  " + name + "  -  no answer from Kenesto Drive";
            string who = !st.IsCheckedOut ? "not checked out (read-only)"
                       : st.CheckedOutByMe ? "checked out by you"
                       : "checked out by " + st.CheckedOutBy + " (read-only)";
            string ver = st.Version.Length > 0 ? "version " + st.Version : "";
            return "Kenesto:  " + name + "   |   " + ver + "   |   " + who + (modified ? "   |   unsaved changes" : "");
        }

        private static void RememberFileTime(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            _openedAt[path] = DateTime.Now;
            try { DateTime t = File.GetLastWriteTimeUtc(path); lock (_loadedFileTime) _loadedFileTime[path] = t; } catch { }
        }

        // Runs on the Notifier thread.
        private static void CheckOpenedParts()
        {
            List<string> paths;
            lock (_pendingOpen) { paths = new List<string>(_pendingOpen); _pendingOpen.Clear(); }
            List<string> others = new List<string>(), stale = new List<string>();
            foreach (string p in paths)
            {
                DriveStatus st = Drive.GetStatus(p);
                if (!st.Available) continue;
                if (st.CheckedOutByOther) others.Add(Path.GetFileName(p) + "  -  checked out by " + st.CheckedOutBy);
                if (st.IsLatest == false) stale.Add(Path.GetFileName(p) + "  -  you have version " + st.Version);
            }
            if (others.Count == 0 && stale.Count == 0) return;
            StringBuilder sb = new StringBuilder();
            if (others.Count > 0)
            {
                sb.AppendLine("These parts are checked out by someone else. You can look, but your changes cannot be checked in:");
                foreach (string o in others) sb.AppendLine("   " + o);
                sb.AppendLine();
            }
            if (stale.Count > 0)
            {
                sb.AppendLine("Kenesto has a newer version of these parts. Use Kenesto > Refresh to Latest to load it:");
                foreach (string o in stale) sb.AppendLine("   " + o);
            }
            new WarningForm("Opened parts", sb.ToString(), null).Show();
        }

        // Runs on the Notifier thread.
        private static void CheckModifiedParts()
        {
            List<string> paths;
            lock (_pendingModify) { paths = new List<string>(_pendingModify); _pendingModify.Clear(); }
            List<string> notOut = new List<string>(), others = new List<string>();
            foreach (string p in paths)
            {
                DriveStatus st = Drive.GetStatus(p);
                if (!st.Available) continue;
                if (!st.IsCheckedOut) notOut.Add(p);
                else if (st.CheckedOutByOther) others.Add(Path.GetFileName(p) + "  -  checked out by " + st.CheckedOutBy);
            }
            if (notOut.Count == 0 && others.Count == 0) return;
            StringBuilder sb = new StringBuilder();
            if (notOut.Count > 0)
            {
                sb.AppendLine("You are changing parts that are not checked out to you:");
                foreach (string p in notOut) sb.AppendLine("   " + Path.GetFileName(p));
                sb.AppendLine();
                sb.AppendLine("Check them out before saving, so nobody else edits them at the same time.");
                sb.AppendLine();
            }
            if (others.Count > 0)
            {
                sb.AppendLine("You are changing parts that someone else has checked out. Your changes cannot be checked in:");
                foreach (string o in others) sb.AppendLine("   " + o);
            }
            List<KeyValuePair<string, System.Action>> actions = new List<KeyValuePair<string, System.Action>>();
            if (notOut.Count > 0)
            {
                List<string> toCheckOut = notOut;
                actions.Add(new KeyValuePair<string, System.Action>("Check them out now", delegate
                {
                    string report = DoCheckOut(Targets(toCheckOut), "Check Out");
                    new WarningForm("Check Out", report, null).Show();
                }));
            }
            new WarningForm("Editing without check-out", sb.ToString(), actions).Show();
        }

        private static List<Target> Targets(List<string> paths)
        {
            List<Target> list = new List<Target>();
            foreach (string p in paths) { Target t = new Target(); t.Path = p; t.Name = Path.GetFileName(p); list.Add(t); }
            return list;
        }

        // ------------------------------------------------------------------ choosing parts

        /// The parts a command acts on: selected components, else the work part.
        /// With wholeAssembly: the displayed part and every component under it.
        private static List<Target> GetTargets(bool wholeAssembly, out string scope)
        {
            Dictionary<string, Target> found = new Dictionary<string, Target>(StringComparer.OrdinalIgnoreCase);
            List<Target> ordered = new List<Target>();

            if (wholeAssembly)
            {
                BasePart display = _s.Parts.BaseDisplay;
                if (display == null) { scope = "no part is open"; return ordered; }
                AddPart(display, found, ordered);
                ComponentAssembly ca = display.ComponentAssembly;
                if (ca != null && ca.RootComponent != null) AddChildren(ca.RootComponent, found, ordered);
                scope = "the whole assembly " + display.Leaf + " (" + ordered.Count + " parts)";
                return ordered;
            }

            Selection sel = _ui.SelectionManager;
            int n = sel.GetNumSelectedObjects();
            for (int i = 0; i < n; i++)
            {
                Component c = sel.GetSelectedTaggedObject(i) as Component;
                if (c != null) AddComponent(c, found, ordered);
            }
            if (ordered.Count > 0)
            {
                scope = ordered.Count == 1 ? "the selected component" : "the " + ordered.Count + " selected components";
                return ordered;
            }

            // Picked from the Assembly Navigator right-click menu with nothing selected?
            bool fromNavigator = (DateTime.Now - _lastNavMenuAt).TotalSeconds < 120;
            string navContext = _lastNavMenuContext;
            _lastNavMenuAt = DateTime.MinValue;
            if (fromNavigator && _lastNavMenuComponents == 0)
            {
                if (navContext.IndexOf("ComponentAssembly", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    // Right-click on the top node = the displayed assembly itself.
                    BasePart disp = _s.Parts.BaseDisplay;
                    if (disp != null) { AddPart(disp, found, ordered); scope = "the assembly " + disp.Leaf; return ordered; }
                }
                else
                {
                    Log.Warn("Navigator command with no component selected (context '" + navContext + "')");
                    scope = "NAVIGATOR_NO_SELECTION";
                    return ordered;
                }
            }

            BasePart work = _s.Parts.BaseWork;
            if (work == null) { scope = "no part is open"; return ordered; }
            AddPart(work, found, ordered);
            scope = "the work part " + work.Leaf;
            return ordered;
        }

        private static void AddChildren(Component c, Dictionary<string, Target> found, List<Target> ordered)
        {
            foreach (Component child in c.GetChildren())
            {
                if (child.IsSuppressed) continue;
                AddComponent(child, found, ordered);
                AddChildren(child, found, ordered);
            }
        }

        private static void AddComponent(Component c, Dictionary<string, Target> found, List<Target> ordered)
        {
            BasePart part = c.Prototype as BasePart;
            if (part != null) { AddPart(part, found, ordered); return; }
            try
            {
                // Component not loaded: ask NX for its file name.
                string partName, refset, instance;
                double[] origin = new double[3], csys = new double[9];
                double[,] transform = new double[4, 4];
                UFSession.GetUFSession().Assem.AskComponentData(c.Tag, out partName, out refset, out instance, origin, csys, transform);
                if (!string.IsNullOrEmpty(partName) && !found.ContainsKey(partName))
                {
                    Target t = new Target();
                    t.Path = partName; t.Name = Path.GetFileName(partName);
                    found[partName] = t; ordered.Add(t);
                }
            }
            catch (Exception ex) { Log.Error("Could not get the file of component " + c.DisplayName, ex); }
        }

        private static void AddPart(BasePart part, Dictionary<string, Target> found, List<Target> ordered)
        {
            string path = part.FullPath;
            if (string.IsNullOrEmpty(path) || found.ContainsKey(path)) return;
            Target t = new Target();
            t.Path = path; t.Name = part.Leaf; t.Part = part; t.Modified = part.IsModified;
            found[path] = t; ordered.Add(t);
        }

        /// Keeps only parts on Kenesto Drive; returns false (after telling the user) if none are left.
        private static bool NavigatorNoSelection(string scope, string title)
        {
            if (scope != "NAVIGATOR_NO_SELECTION") return false;
            Info(title, "NX didn't report which component you right-clicked.\n\nLeft-click the component in the Assembly Navigator first (so it is highlighted), then right-click it and choose the Kenesto command again.");
            return true;
        }

        private static bool KeepKenesto(List<Target> targets, string title)
        {
            List<string> skipped = new List<string>();
            for (int i = targets.Count - 1; i >= 0; i--)
                if (!Drive.IsOnKenestoDrive(targets[i].Path)) { skipped.Add(targets[i].Name); targets.RemoveAt(i); }
            if (targets.Count == 0)
            {
                Info(title, skipped.Count > 0
                    ? "None of these parts are on Kenesto Drive:\n" + string.Join("\n", skipped.ToArray())
                    : "Nothing to do: no part is open or selected.");
                return false;
            }
            if (skipped.Count > 0) Log.Info(title + ": skipping parts not on Kenesto Drive: " + string.Join(", ", skipped.ToArray()));
            return true;
        }

        // ------------------------------------------------------------------ commands

        private static void CmdCheckOut(bool wholeAssembly)
        {
            string scope;
            List<Target> targets = GetTargets(wholeAssembly, out scope);
            if (NavigatorNoSelection(scope, "Check Out")) return;
            RunCheckOut(targets);
        }

        /// Checks out without the report window; returns the report text. NX thread.
        internal static string CheckOutQuiet(List<Target> targets)
        {
            string report = Notifier.Invoke(delegate { return DoCheckOut(targets, "Check Out"); });
            RefreshWriteState(targets);
            ReloadIfNewerOnDisk(targets, "Check Out");
            return report;
        }

        internal static List<Target> Targets(string scopeTitle, out string scope)
        {
            List<Target> t = GetTargets(false, out scope);
            if (NavigatorNoSelection(scope, scopeTitle)) return null;
            return t;
        }

        internal static Target TargetFor(BasePart part)
        {
            Target t = new Target();
            t.Path = part.FullPath; t.Name = part.Leaf; t.Part = part; t.Modified = part.IsModified;
            return t;
        }

        internal static void RunCheckOut(List<Target> targets)
        {
            if (!KeepKenesto(targets, "Check Out")) return;
            string report = Notifier.Invoke(delegate { return DoCheckOut(targets, "Check Out"); });
            RefreshWriteState(targets);
            Info("Check Out", report);
            ReloadIfNewerOnDisk(targets, "Check Out");
            UpdateStatusLine(true);
        }

        /// When the file on K: changed after NX loaded it (Drive often downloads a fresh copy at check-out),
        /// NX refuses to save over it. Reload such parts now: silently if NX has no unsaved changes,
        /// otherwise after asking.
        private static void ReloadIfNewerOnDisk(List<Target> targets, string title)
        {
            List<Target> clean = new List<Target>(), dirty = new List<Target>();
            foreach (Target t in targets)
            {
                if (t.Part == null || !FileKnownChangedSinceLoad(t.Path)) continue;
                bool modified = false;
                try { modified = t.Part.IsModified; } catch { continue; }
                if (modified) dirty.Add(t); else clean.Add(t);
            }
            StringBuilder done = new StringBuilder();
            foreach (Target t in clean) if (Reopen(t, false)) done.AppendLine("   " + t.Name);
            if (dirty.Count > 0)
            {
                List<string> names = new List<string>();
                foreach (Target t in dirty) names.Add(t.Name);
                bool reload = Ask(title,
                    "Kenesto Drive put a newer copy of these parts on K: after NX opened them:\n   " + string.Join("\n   ", names.ToArray()) +
                    "\n\nNX won't save over a newer file, so changes to the copy you have open can't be saved." +
                    "\n\nReload them now? Unsaved changes in NX to these parts will be lost." +
                    "\n(Choose No to keep working, e.g. to use File > Save As first.)");
                if (reload) foreach (Target t in dirty) if (Reopen(t, true)) done.AppendLine("   " + t.Name);
            }
            if (done.Length > 0)
            {
                RefreshWriteState(targets);
                Log.Info(title + ": reloaded parts that were newer on disk:\n" + done);
                Info(title, "Reloaded the newest copy from Kenesto Drive, so you can save your changes:\n" + done);
            }
        }

        // Runs on the Notifier thread. progressTitle null = no progress window.
        private static string DoCheckOut(List<Target> targets, string progressTitle)
        {
            ProgressForm pf = progressTitle != null ? new ProgressForm(progressTitle) : null;
            if (pf != null) pf.Show();
            IntPtr owner = pf != null ? pf.Handle : IntPtr.Zero;
            StringBuilder ok = new StringBuilder(), skipped = new StringBuilder(), failed = new StringBuilder();
            try
            {
                for (int i = 0; i < targets.Count; i++)
                {
                    Target t = targets[i];
                    if (pf != null) { if (pf.Cancelled) { skipped.AppendLine("   " + t.Name + "  -  cancelled"); continue; } pf.Step("Checking out " + t.Name + "...", i, targets.Count); }
                    DriveStatus before = Drive.GetStatus(t.Path);
                    if (before.IsCheckedOut)
                    {
                        bool? mine = IsMine(before, pf);
                        if (mine == true) skipped.AppendLine("   " + t.Name + "  -  already checked out to you");
                        else skipped.AppendLine("   " + t.Name + "  -  checked out by " + before.CheckedOutBy);
                        continue;
                    }
                    string err;
                    string used = Drive.InvokeKenestoItem(t.Path, owner, out err, "Check Out");
                    if (used == null) { failed.AppendLine("   " + t.Name + "  -  " + err); continue; }
                    DriveStatus after = WaitFor(t.Path, pf, delegate (DriveStatus s) { return s.IsCheckedOut; });
                    if (after.IsCheckedOut)
                    {
                        // We just checked it out, so whoever Kenesto shows is the account Kenesto Drive is signed in as
                        // right now (it changes after Impersonate or signing in as someone else).
                        if (!string.Equals(Config.MyKenestoName, after.CheckedOutBy, StringComparison.OrdinalIgnoreCase) && after.CheckedOutBy.Length > 0)
                        {
                            string was = Config.MyKenestoName;
                            Config.Set("MyKenestoName", after.CheckedOutBy);
                            Log.Info(was.Length == 0 ? "Learned Kenesto user name: " + after.CheckedOutBy
                                                     : "Kenesto Drive is now signed in as " + after.CheckedOutBy + " (was " + was + "); updated");
                            if (was.Length > 0) skipped.AppendLine("   (Kenesto Drive is signed in as " + after.CheckedOutBy + " now, not " + was + ". The add-in follows that.)");
                        }
                        if (!after.CheckedOutByOther) CheckoutLog.Add(t.Path);
                        ok.AppendLine("   " + t.Name + (after.CheckedOutByOther ? "  -  but Kenesto shows it checked out by " + after.CheckedOutBy : ""));
                    }
                    else failed.AppendLine("   " + t.Name + "  -  Drive accepted the request but the file still shows as not checked out after " + Config.ConfirmSeconds + " s. Check it in Explorer.");
                }
            }
            finally { if (pf != null) pf.Close(); }
            return Report("Checked out", ok, skipped, failed);
        }

        /// Which Kenesto account the add-in treats as "you". It's learned from your check-outs and follows Kenesto
        /// Drive automatically (e.g. after Impersonate); this lets you see it and reset it.
        private static void CmdUser()
        {
            string me = Config.MyKenestoName;
            if (me.Length == 0) { Info("Kenesto User", "The add-in doesn't know your Kenesto name yet. It learns it the next time you check something out."); return; }
            if (Ask("Kenesto User", "The add-in treats files checked out by '" + me + "' as yours.\n\n" +
                    "It learns this from your check-outs and switches automatically when Kenesto Drive is signed in as someone else " +
                    "(for example after Impersonate in Kenesto).\n\nForget '" + me + "' now? The add-in learns the name again at your next check-out."))
            {
                Config.Set("MyKenestoName", "");
                Log.Info("Kenesto user name cleared (was " + me + ")");
                Info("Kenesto User", "Done. Check out any file and the add-in picks up the account Kenesto Drive is signed in as.");
            }
        }

        private static void CmdCheckIn(bool wholeAssembly, bool withComment)
        {
            string title = withComment ? "Check In With Comment" : "Check In";
            string scope;
            List<Target> targets = GetTargets(wholeAssembly, out scope);
            if (NavigatorNoSelection(scope, title)) return;
            RunCheckIn(targets, withComment, scope);
        }

        internal static void RunCheckIn(List<Target> targets, bool withComment, string scope)
        {
            string title = withComment ? "Check In With Comment" : "Check In";
            if (!KeepKenesto(targets, title)) return;

            // 1. Which of these are checked out to me? (Drive side)
            Dictionary<string, DriveStatus> before = Notifier.Invoke(delegate
            {
                Dictionary<string, DriveStatus> d = new Dictionary<string, DriveStatus>(StringComparer.OrdinalIgnoreCase);
                foreach (Target t in targets) d[t.Path] = Drive.GetStatus(t.Path);
                return d;
            });
            StringBuilder skipped = new StringBuilder();
            List<Target> mine = new List<Target>();
            List<Target> unknown = new List<Target>();
            foreach (Target t in targets)
            {
                DriveStatus st = before[t.Path];
                if (!st.Available) { skipped.AppendLine("   " + t.Name + "  -  no answer from Kenesto Drive"); continue; }
                if (!st.IsCheckedOut) { skipped.AppendLine("   " + t.Name + "  -  not checked out"); continue; }
                if (st.CheckedOutByOther) { skipped.AppendLine("   " + t.Name + "  -  checked out by " + st.CheckedOutBy); continue; }
                if (st.CheckedOutByMe) mine.Add(t); else unknown.Add(t);
            }
            if (mine.Count == 0 && unknown.Count == 0 && Config.MyKenestoName.Length > 0)
            {
                // Nothing is "mine", but maybe Kenesto Drive is signed in as someone else now (Impersonate).
                string who = null; bool same = true;
                foreach (Target t in targets)
                {
                    DriveStatus st = before[t.Path];
                    if (!st.CheckedOutByOther) continue;
                    if (who == null) who = st.CheckedOutBy; else if (!string.Equals(who, st.CheckedOutBy, StringComparison.OrdinalIgnoreCase)) same = false;
                }
                if (who != null && same && Ask(title, "Kenesto shows " + (targets.Count == 1 ? targets[0].Name : "these parts") + " checked out by '" + who + "', but the add-in thinks you are '" +
                        Config.MyKenestoName + "'.\n\nIs Kenesto Drive signed in as " + who + " right now (for example after Impersonate)?\n\nYes = switch the add-in to " + who + " and check in."))
                {
                    Log.Info("Kenesto user switched from " + Config.MyKenestoName + " to " + who + " (confirmed at check-in)");
                    Config.Set("MyKenestoName", who);
                    skipped = new StringBuilder();
                    foreach (Target t in targets)
                    {
                        DriveStatus st = before[t.Path];
                        if (!st.Available) skipped.AppendLine("   " + t.Name + "  -  no answer from Kenesto Drive");
                        else if (!st.IsCheckedOut) skipped.AppendLine("   " + t.Name + "  -  not checked out");
                        else if (st.CheckedOutByMe) mine.Add(t);
                        else skipped.AppendLine("   " + t.Name + "  -  checked out by " + st.CheckedOutBy);
                    }
                }
            }
            if (unknown.Count > 0)
            {
                // We don't know the user's Kenesto name yet: ask once.
                string who = before[unknown[0].Path].CheckedOutBy;
                if (Ask(title, "Kenesto shows " + unknown[0].Name + " checked out by '" + who + "'.\n\nIs that you?"))
                {
                    Config.Set("MyKenestoName", who);
                    foreach (Target t in unknown)
                        if (string.Equals(before[t.Path].CheckedOutBy, who, StringComparison.OrdinalIgnoreCase)) mine.Add(t);
                        else skipped.AppendLine("   " + t.Name + "  -  checked out by " + before[t.Path].CheckedOutBy);
                }
                else foreach (Target t in unknown) skipped.AppendLine("   " + t.Name + "  -  checked out by " + before[t.Path].CheckedOutBy);
            }
            if (mine.Count == 0)
            {
                Info(title, "Nothing to check in for " + scope + ".\n\n" + skipped);
                return;
            }

            // 2. Save parts that have unsaved changes (NX side).
            List<Target> saved = new List<Target>();
            StringBuilder failed = new StringBuilder();
            for (int i = mine.Count - 1; i >= 0; i--)
            {
                Target t = mine[i];
                if (t.Part == null || !t.Part.IsModified) continue;
                if (FileKnownChangedSinceLoad(t.Path))
                {
                    failed.AppendLine("   " + t.Name + "  -  not checked in: Kenesto Drive put a newer copy on K: after NX opened it, " +
                                      "so NX can't save your changes over it. Use File > Save As to keep them, or Refresh to Latest to drop them.");
                    mine.RemoveAt(i);
                    continue;
                }
                try
                {
                    PartSaveStatus ss = t.Part.Save(BasePart.SaveComponents.False, BasePart.CloseAfterSave.False);
                    int unsaved = ss.NumberUnsavedParts;
                    ss.Dispose();
                    if (unsaved > 0) { failed.AppendLine("   " + t.Name + "  -  NX could not save it, so it was not checked in"); mine.RemoveAt(i); continue; }
                    saved.Add(t);
                    Log.Info("Saved " + t.Path + " before check-in");
                }
                catch (Exception ex)
                {
                    Log.Error("Save failed for " + t.Path, ex);
                    failed.AppendLine("   " + t.Name + "  -  save failed: " + ex.Message);
                    mine.RemoveAt(i);
                }
            }

            // 3. Wait for Drive to pick up the saves, then check in (Drive side).
            string report = Notifier.Invoke(delegate
            {
                return DoCheckIn(title, mine, saved, before, withComment, skipped, failed);
            });
            RefreshWriteState(mine);
            Info(title, report);
            UpdateStatusLine(true);
        }

        // Runs on the Notifier thread.
        private static string DoCheckIn(string title, List<Target> mine, List<Target> saved, Dictionary<string, DriveStatus> before,
                                        bool withComment, StringBuilder skipped, StringBuilder failed)
        {
            ProgressForm pf = new ProgressForm(title);
            pf.Show();
            StringBuilder ok = new StringBuilder();
            try
            {
                int wait = Config.WaitForUploadSeconds;
                if (saved.Count > 0 && wait > 0)
                {
                    pf.ShowSkip(true, "Check in now");
                    List<Target> pending = new List<Target>(saved);
                    DateTime end = DateTime.Now.AddSeconds(wait);
                    while (pending.Count > 0 && DateTime.Now < end && !pf.SkipRequested && !pf.Cancelled)
                    {
                        pf.Step("Waiting for Kenesto Drive to upload " + pending.Count + " saved part(s)... (" +
                                (int)(end - DateTime.Now).TotalSeconds + " s left)\n" + pending[0].Name, wait - (int)(end - DateTime.Now).TotalSeconds, wait);
                        for (int i = pending.Count - 1; i >= 0; i--)
                        {
                            DriveStatus now = Drive.GetStatus(pending[i].Path);
                            int was = before[pending[i].Path].VersionNumber;
                            if (now.VersionNumber > was && was >= 0) pending.RemoveAt(i);
                        }
                        Pause(pf, 1000);
                    }
                    pf.ShowSkip(false, "");
                    if (pf.Cancelled) return "Cancelled. Your parts were saved but nothing was checked in.";
                    if (pending.Count > 0 && !pf.SkipRequested)
                    {
                        List<string> names = new List<string>();
                        foreach (Target t in pending) names.Add(t.Name);
                        System.Windows.Forms.DialogResult r = System.Windows.Forms.MessageBox.Show(pf,
                            "Kenesto Drive has not shown a new version yet for:\n\n   " + string.Join("\n   ", names.ToArray()) +
                            "\n\nIt may still be uploading. If you check in now, Kenesto might keep the previous version.\n\n" +
                            "Check in anyway?\n\n(If this happens every time, Drive may only create versions at check-in: set WaitForUploadSeconds=0 in Kenesto > Settings.)",
                            "Kenesto - " + title, System.Windows.Forms.MessageBoxButtons.YesNo, System.Windows.Forms.MessageBoxIcon.Warning);
                        if (r != System.Windows.Forms.DialogResult.Yes)
                        {
                            foreach (Target t in pending) { skipped.AppendLine("   " + t.Name + "  -  not checked in (upload not confirmed)"); mine.Remove(t); }
                        }
                    }
                }

                string label = withComment ? "Check In With Comment" : "Check In";
                for (int i = 0; i < mine.Count; i++)
                {
                    Target t = mine[i];
                    if (pf.Cancelled) { skipped.AppendLine("   " + t.Name + "  -  cancelled"); continue; }
                    pf.Step("Checking in " + t.Name + "...", i, mine.Count);
                    string err;
                    string used = Drive.InvokeKenestoItem(t.Path, pf.Handle, out err, label);
                    if (used == null) { failed.AppendLine("   " + t.Name + "  -  " + err); continue; }
                    // Typing a comment in Drive's window can take a while, so allow longer for that.
                    int confirm = withComment ? Math.Max(Config.ConfirmSeconds, 300) : Config.ConfirmSeconds;
                    if (withComment) pf.Step("Waiting for you to finish Kenesto's comment window for " + t.Name + "...", i, mine.Count);
                    DriveStatus after = WaitFor(t.Path, pf, delegate (DriveStatus s) { return !s.IsCheckedOut; }, confirm);
                    if (!after.IsCheckedOut) { CheckoutLog.Remove(t.Path); ok.AppendLine("   " + t.Name + (after.Version.Length > 0 ? "  -  now version " + after.Version : "")); }
                    else failed.AppendLine("   " + t.Name + "  -  still shows as checked out after " + confirm +
                                           " s" + (withComment ? " (was the comment window cancelled?)" : "") + ". Check it in Explorer.");
                }
            }
            finally { pf.Close(); }
            return Report("Checked in", ok, skipped, failed);
        }

        private static void CmdUndoCheckOut()
        {
            string scope;
            List<Target> targets = GetTargets(false, out scope);
            if (NavigatorNoSelection(scope, "Undo Check Out")) return;
            RunUndoCheckOut(targets, scope);
        }

        internal static void RunUndoCheckOut(List<Target> targets, string scope)
        {
            const string title = "Undo Check Out";
            if (!KeepKenesto(targets, title)) return;
            if (!Ask(title, "Undo the check-out of " + scope + "?\n\nAny changes made since checking out will be thrown away, " +
                            "and the part(s) will be reloaded in NX from Kenesto's latest version.")) return;

            List<string> undone = new List<string>();
            string report = Notifier.Invoke(delegate
            {
                ProgressForm pf = new ProgressForm(title);
                pf.Show();
                StringBuilder ok = new StringBuilder(), skipped = new StringBuilder(), failed = new StringBuilder();
                try
                {
                    for (int i = 0; i < targets.Count; i++)
                    {
                        Target t = targets[i];
                        pf.Step("Undoing check-out of " + t.Name + "...", i, targets.Count);
                        DriveStatus st = Drive.GetStatus(t.Path);
                        if (!st.IsCheckedOut) { skipped.AppendLine("   " + t.Name + "  -  not checked out"); continue; }
                        if (st.CheckedOutByOther) { skipped.AppendLine("   " + t.Name + "  -  checked out by " + st.CheckedOutBy); continue; }
                        string err;
                        string used = Drive.InvokeKenestoItem(t.Path, pf.Handle, out err,
                            "Undo Check Out", "Discard Check Out", "Cancel Check Out", "Undo Checkout", "Discard Checkout", "Release Check Out");
                        if (used == null) { failed.AppendLine("   " + t.Name + "  -  " + err); continue; }
                        DriveStatus after = WaitFor(t.Path, pf, delegate (DriveStatus s) { return !s.IsCheckedOut; });
                        if (after.IsCheckedOut) { failed.AppendLine("   " + t.Name + "  -  still checked out after " + Config.ConfirmSeconds + " s"); continue; }
                        ok.AppendLine("   " + t.Name);
                        undone.Add(t.Path);
                        CheckoutLog.Remove(t.Path);
                    }
                    if (undone.Count > 0)
                    {
                        pf.Step("Getting Kenesto's latest version...", 0, 1);
                        Drive.RefreshFolders(undone);
                        Pause(pf, 2000);
                    }
                }
                finally { pf.Close(); }
                return Report("Check-out undone", ok, skipped, failed);
            });

            // Reload the parts in NX, discarding NX-side changes (the user confirmed above).
            StringBuilder reloaded = new StringBuilder();
            foreach (Target t in targets)
            {
                if (t.Part == null || !undone.Contains(t.Path)) continue;
                if (Reopen(t, true)) reloaded.AppendLine("   " + t.Name);
            }
            RefreshWriteState(targets);
            Info(title, report + (reloaded.Length > 0 ? "\nReloaded in NX:\n" + reloaded : ""));
            UpdateStatusLine(true);
        }

        private static void CmdRefresh(bool wholeAssembly)
        {
            string scope;
            List<Target> targets = GetTargets(wholeAssembly, out scope);
            if (NavigatorNoSelection(scope, "Refresh to Latest")) return;
            // Whole assembly: only parts whose file changed. A part you picked: always reload it.
            RunRefresh(targets, !wholeAssembly);
        }

        /// Reloads every part open in NX that lives on Kenesto Drive, changed or not.
        private static void CmdForceRefreshAll()
        {
            const string title = "Force Refresh All";
            Dictionary<string, Target> found = new Dictionary<string, Target>(StringComparer.OrdinalIgnoreCase);
            List<Target> targets = new List<Target>();
            foreach (BasePart p in _s.Parts)
            {
                try { if (Drive.IsOnKenestoDrive(p.FullPath)) AddPart(p, found, targets); }
                catch { }
            }
            if (targets.Count == 0) { Info(title, "No parts from Kenesto Drive are open in NX."); return; }
            int modified = 0;
            foreach (Target t in targets) if (t.Modified) modified++;
            if (!Ask(title, "Reload all " + targets.Count + " open parts from Kenesto Drive with their latest versions?\n\n" +
                            (modified > 0 ? modified + " of them have unsaved changes in NX. Changes to parts that aren't checked out to you will be dropped; " +
                                            "for parts checked out to you, you'll be asked first.\n\n" : "") +
                            "Large assemblies can take a minute.")) return;
            Log.Info(title + ": " + targets.Count + " open Kenesto parts");
            RunRefresh(targets, true);
        }

        /// Short list for message boxes: the first few names, then "and N more".
        private static string Summ(List<string> names, int max)
        {
            if (names.Count <= max) return string.Join("\n   ", names.ToArray());
            return string.Join("\n   ", names.GetRange(0, max).ToArray()) + "\n   ...and " + (names.Count - max) + " more (full list: Kenesto > Log)";
        }

        internal static void RunRefresh(List<Target> targets, bool force)
        {
            const string title = "Refresh to Latest";
            if (!KeepKenesto(targets, title)) return;

            List<string> paths = new List<string>();
            foreach (Target t in targets) paths.Add(t.Path);

            Dictionary<string, DriveStatus> after = Notifier.Invoke(delegate
            {
                ProgressForm pf = new ProgressForm(title);
                pf.Show();
                Dictionary<string, DriveStatus> d = new Dictionary<string, DriveStatus>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    pf.Step("Asking Kenesto Drive for the latest files...", 0, 1);
                    Drive.RefreshFolders(paths);
                    DateTime end = DateTime.Now.AddSeconds(Config.ConfirmSeconds);
                    while (true)
                    {
                        d = Drive.GetStatuses(paths, delegate (int done, int total) { pf.Step("Checking versions... " + done + " of " + total, done, total); });
                        bool allLatest = true;
                        foreach (DriveStatus st in d.Values) if (st.IsLatest == false) allLatest = false;
                        if (allLatest || DateTime.Now > end || pf.Cancelled) break;
                        Drive.RefreshFolders(paths);
                        Pause(pf, 1500);
                    }
                }
                finally { pf.Close(); }
                return d;
            });

            // Parts with unsaved NX changes: keep them only if they are checked out to you.
            // Anything else can't be saved back anyway (Drive keeps it read-only), so reload it.
            bool discardReadOnly = Config.RefreshDiscardsReadOnlyChanges;
            List<string> reloaded = new List<string>(), discarded = new List<string>(), keptMine = new List<string>(),
                         stillOld = new List<string>(), upToDate = new List<string>(), failedReopen = new List<string>();
            List<Target> askMine = new List<Target>();
            string topPath = "";
            try { if (_s.Parts.BaseDisplay != null) topPath = _s.Parts.BaseDisplay.FullPath; } catch { }
            Dictionary<string, string> outcome = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (Target t in targets)
            {
                DriveStatus st;
                after.TryGetValue(t.Path, out st);
                if (st != null && st.IsLatest == false) stillOld.Add(t.Name + "  (version " + st.Version + ")");
                if (t.Part == null) { outcome[t.Path] = "not loaded in NX"; continue; }
                bool modified = false;
                try { modified = t.Part.IsModified; } catch { }
                // A part you picked yourself is always reloaded; with "whole assembly" only changed files are.
                if (!force && !FileChangedSinceLoad(t.Path)) { upToDate.Add(t.Name); outcome[t.Path] = "already up to date (its file hasn't changed since NX loaded it)"; continue; }
                if (modified)
                {
                    bool mine = st == null || !st.Available || st.CheckedOutByMe;
                    if (mine && force) { askMine.Add(t); continue; }
                    if (mine || !discardReadOnly) { keptMine.Add(t.Name); outcome[t.Path] = "not reloaded, to keep your unsaved changes"; continue; }
                    if (Reopen(t, true)) { discarded.Add(t.Name); outcome[t.Path] = "reloaded (unsaved NX changes dropped; it isn't checked out to you)"; }
                    else { failedReopen.Add(t.Name); outcome[t.Path] = "NX couldn't reload it (see log)"; }
                    continue;
                }
                if (Reopen(t, false)) { reloaded.Add(t.Name); outcome[t.Path] = "reloaded"; }
                else { failedReopen.Add(t.Name); outcome[t.Path] = "NX couldn't reload it (see log)"; }
            }
            if (askMine.Count > 0)
            {
                List<string> names = new List<string>();
                foreach (Target t in askMine) names.Add(t.Name);
                bool drop = Ask(title, "These are checked out to you and have unsaved changes in NX:\n   " + Summ(names, 10) +
                                       "\n\nReload them anyway and lose those changes?");
                foreach (Target t in askMine)
                {
                    if (!drop) { keptMine.Add(t.Name); outcome[t.Path] = "not reloaded, to keep your unsaved changes"; continue; }
                    if (Reopen(t, true)) { discarded.Add(t.Name); outcome[t.Path] = "reloaded (your unsaved changes were dropped)"; }
                    else { failedReopen.Add(t.Name); outcome[t.Path] = "NX couldn't reload it (see log)"; }
                }
            }
            RefreshWriteState(targets);

            Log.Info(title + " result: reloaded " + reloaded.Count + ", reloaded dropping changes " + discarded.Count +
                     ", up to date " + upToDate.Count + ", kept " + keptMine.Count + ", failed " + failedReopen.Count);
            foreach (KeyValuePair<string, string> kv in outcome) Log.Info("   " + Path.GetFileName(kv.Key) + ": " + kv.Value);

            StringBuilder msg = new StringBuilder();
            string top;
            if (topPath.Length > 0 && outcome.TryGetValue(topPath, out top))
                msg.AppendLine(Path.GetFileNameWithoutExtension(topPath) + " (displayed part): " + top + ".\n");
            if (reloaded.Count > 0) msg.AppendLine("Reloaded with the latest version (" + reloaded.Count + "):\n   " + Summ(reloaded, 12) + "\n");
            if (discarded.Count > 0) msg.AppendLine("Reloaded, dropping unsaved NX changes (" + discarded.Count + "):\n   " + Summ(discarded, 8) + "\n");
            if (reloaded.Count == 0 && discarded.Count == 0) msg.AppendLine("No part needed reloading: NX already has the latest files.\n");
            if (upToDate.Count > 0) msg.AppendLine(upToDate.Count + " part(s) were already up to date.");
            if (keptMine.Count > 0) msg.AppendLine("Not reloaded, to keep your unsaved changes (" + keptMine.Count + "):\n   " + Summ(keptMine, 8));
            if (failedReopen.Count > 0) msg.AppendLine("NX couldn't reload (" + failedReopen.Count + "):\n   " + Summ(failedReopen, 8));
            if (stillOld.Count > 0) msg.AppendLine("\nKenesto Drive still reports a newer version for these; Drive may still be downloading, try again shortly:\n   " + Summ(stillOld, 8));
            if (!force) msg.AppendLine("\nTo force a reload of a part whose file hasn't changed, select it and use Refresh to Latest.");
            Info(title, msg.ToString());
            UpdateStatusLine(true);
        }

        /// Asks NX to re-check whether each loaded part's file is writable, so its read-only
        /// state (the lock icon) follows check-out / check-in without waiting for a save.
        internal static void RefreshWriteState(List<Target> targets)
        {
            UFSession uf = UFSession.GetUFSession();
            foreach (Target t in targets)
            {
                if (t.Part == null) continue;
                try
                {
                    bool before = t.Part.IsReadOnly;
                    uf.Part.EvaluateWriteState(t.Part.Tag);
                    bool now = t.Part.IsReadOnly;
                    if (before != now) Log.Info("Read-only state of " + t.Name + " is now " + (now ? "read-only" : "writable"));
                }
                catch (Exception ex) { Log.Error("Could not update the read-only state of " + t.Path, ex); }
            }
        }

        /// True only when we know when NX loaded the file and it has changed since.
        internal static bool KnownChangedSinceLoad(string path) { return FileKnownChangedSinceLoad(path); }

        private static bool FileKnownChangedSinceLoad(string path)
        {
            DateTime loaded;
            bool known;
            lock (_loadedFileTime) known = _loadedFileTime.TryGetValue(path, out loaded);
            if (!known) return false;
            try { return File.GetLastWriteTimeUtc(path) != loaded; } catch { return false; }
        }

        private static bool FileChangedSinceLoad(string path)
        {
            DateTime loaded;
            bool known;
            lock (_loadedFileTime) known = _loadedFileTime.TryGetValue(path, out loaded);
            if (!known) return true; // unknown: reload to be safe
            try { return File.GetLastWriteTimeUtc(path) != loaded; } catch { return false; }
        }

        private static bool Reopen(Target t, bool discardChanges)
        {
            try
            {
                PartReopenReport rep;
                BasePart fresh = t.Part.Reopen(BasePart.CloseWholeTree.False,
                              discardChanges ? BasePart.CloseModified.CloseModified : BasePart.CloseModified.DontCloseModified,
                              null, out rep);
                if (rep != null) rep.Dispose();
                // NX replaces the part object when it reopens a file; keep using the new one.
                if (fresh != null) t.Part = fresh;
                else t.Part = FindLoaded(t.Path);
                RememberFileTime(t.Path);
                Log.Info("Reopened " + t.Path);
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("Reopen failed for " + t.Path, ex);
                return false;
            }
        }

        private static BasePart FindLoaded(string path)
        {
            foreach (BasePart p in _s.Parts)
            {
                try { if (string.Equals(p.FullPath, path, StringComparison.OrdinalIgnoreCase)) return p; } catch { }
            }
            return null;
        }

        private static void CmdStatus()
        {
            string scope;
            List<Target> targets;
            // With nothing selected, show the whole displayed assembly instead of just the work part.
            if (_ui.SelectionManager.GetNumSelectedObjects() == 0) { _lastNavMenuAt = DateTime.MinValue; targets = GetTargets(true, out scope); }
            else targets = GetTargets(false, out scope);
            if (targets.Count == 0) { Info("Status", "No part is open."); return; }
            Log.Info("Status: showing " + targets.Count + " part(s) for " + scope);
            try
            {
                StatusDialog.Show(targets, scope);
                return;
            }
            catch (Exception ex)
            {
                Log.Error("NX Status dialog failed; using the simple window instead", ex);
            }
            List<StatusRow> rows = new List<StatusRow>();
            foreach (Target t in targets)
            {
                StatusRow r = new StatusRow();
                r.Path = t.Path; r.Name = t.Name; r.ModifiedInNx = t.Modified; r.OnKenesto = Drive.IsOnKenestoDrive(t.Path);
                rows.Add(r);
            }
            string s = scope;
            Notifier.Post(delegate
            {
                StatusForm f = new StatusForm(s, rows);
                f.Show();
                Log.Info("Status window opened");
            });
        }

        private static void CmdDriveWindow(string item)
        {
            string scope;
            List<Target> targets = GetTargets(false, out scope);
            if (NavigatorNoSelection(scope, item)) return;
            RunDriveWindow(targets, item);
        }

        internal static void RunDriveWindow(List<Target> targets, string item)
        {
            if (!KeepKenesto(targets, item)) return;
            Target t = targets[0];
            string err = Notifier.Invoke(delegate
            {
                string e;
                return Drive.InvokeKenestoItem(t.Path, IntPtr.Zero, out e, item) == null ? e : null;
            });
            if (err != null) Info(item, t.Name + ":\n" + err);
        }

        private static void CmdExplorer()
        {
            string scope;
            List<Target> targets = GetTargets(false, out scope);
            if (NavigatorNoSelection(scope, "Show in Explorer")) return;
            if (targets.Count == 0) { Info("Show in Explorer", "No part is open."); return; }
            Drive.ShowInExplorer(targets[0].Path);
        }

        // ------------------------------------------------------------------ helpers (Notifier thread)

        /// Is a checked-out file checked out to this user? Uses the saved name, else asks once.
        private static bool? IsMine(DriveStatus st, System.Windows.Forms.IWin32Window owner)
        {
            if (!st.IsCheckedOut) return false;
            if (Config.MyKenestoName.Length > 0) return st.CheckedOutByMe;
            System.Windows.Forms.DialogResult r = System.Windows.Forms.MessageBox.Show(owner,
                "Kenesto shows " + Path.GetFileName(st.Path) + " checked out by '" + st.CheckedOutBy + "'.\n\nIs that you?",
                "Kenesto", System.Windows.Forms.MessageBoxButtons.YesNo, System.Windows.Forms.MessageBoxIcon.Question);
            if (r == System.Windows.Forms.DialogResult.Yes) { Config.Set("MyKenestoName", st.CheckedOutBy); return true; }
            return null;
        }

        private static DriveStatus WaitFor(string path, ProgressForm pf, Func<DriveStatus, bool> done)
        {
            return WaitFor(path, pf, done, Config.ConfirmSeconds);
        }

        private static DriveStatus WaitFor(string path, ProgressForm pf, Func<DriveStatus, bool> done, int seconds)
        {
            DateTime end = DateTime.Now.AddSeconds(seconds);
            DriveStatus st = Drive.GetStatus(path);
            while (!done(st) && DateTime.Now < end)
            {
                Pause(pf, 700);
                st = Drive.GetStatus(path);
            }
            return st;
        }

        private static void Pause(ProgressForm pf, int ms)
        {
            DateTime end = DateTime.Now.AddMilliseconds(ms);
            while (DateTime.Now < end)
            {
                if (pf != null) pf.Pump(); else System.Windows.Forms.Application.DoEvents();
                System.Threading.Thread.Sleep(50);
            }
        }

        private static string Report(string okTitle, StringBuilder ok, StringBuilder skipped, StringBuilder failed)
        {
            StringBuilder sb = new StringBuilder();
            if (ok.Length > 0) sb.AppendLine(okTitle + ":\n" + ok);
            if (skipped.Length > 0) sb.AppendLine("Skipped:\n" + skipped);
            if (failed.Length > 0) sb.AppendLine("Problems:\n" + failed);
            if (sb.Length == 0) sb.AppendLine("Nothing was done.");
            return sb.ToString().TrimEnd();
        }

        // ------------------------------------------------------------------ helpers (NX thread)

        internal static void Info(string title, string text)
        {
            _ui.NXMessageBox.Show("Kenesto - " + title, NXMessageBox.DialogType.Information, Lines(text));
        }

        private static void Error(string title, string text)
        {
            _ui.NXMessageBox.Show("Kenesto - " + title, NXMessageBox.DialogType.Error, Lines(text));
        }

        internal static bool Ask(string title, string text)
        {
            return _ui.NXMessageBox.Show("Kenesto - " + title, NXMessageBox.DialogType.Question, Lines(text)) == 1;
        }

        private static string[] Lines(string text)
        {
            return text.Replace("\r", "").TrimEnd().Split('\n');
        }

        private static void OpenInNotepad(string file)
        {
            try { System.Diagnostics.Process.Start("notepad.exe", "\"" + file + "\""); }
            catch (Exception ex) { Log.Error("Could not open " + file, ex); }
        }
    }
}
