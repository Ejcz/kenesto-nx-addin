// StatusDialog.cs - the Kenesto Status window as a native NX dialog (Block UI Styler tree list).
// Runs on NX's thread. Layout: application\kenesto_status.dlx

using System;
using System.Collections.Generic;
using System.IO;
using NXOpen;
using NXOpen.BlockStyler;

namespace KenestoNX
{
    internal class StatusDialog
    {
        private const int ColPart = 0, ColVersion = 1, ColLatest = 2, ColCheckedOut = 3, ColOwner = 4, ColFolder = 5;
        private const int MenuCheckOut = 1, MenuCheckIn = 2, MenuCheckInComment = 3, MenuUndo = 4,
                          MenuRefresh = 5, MenuVersions = 6, MenuHistory = 7, MenuExplorer = 8, MenuReread = 9;

        private readonly List<Target> _targets;
        private readonly string _scope;
        private Dictionary<string, DriveStatus> _status = new Dictionary<string, DriveStatus>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<Tag, Target> _byNode = new Dictionary<Tag, Target>();
        private readonly Dictionary<string, Node> _nodeByPath = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase);

        private BlockDialog _dlg;
        private Tree _tree;
        private UIBlock _btnOut, _btnIn, _btnRefresh;
        private readonly List<Delegate> _keep = new List<Delegate>();

        private StatusDialog(List<Target> targets, string scope)
        {
            _targets = targets;
            _scope = scope;
        }

        public static string LayoutFile
        {
            get { return Path.Combine(Path.Combine(Config.AddInRoot, "application"), "kenesto_status.dlx"); }
        }

        public static void Show(List<Target> targets, string scope)
        {
            if (!File.Exists(LayoutFile)) throw new FileNotFoundException("Dialog layout missing", LayoutFile);
            StatusDialog d = new StatusDialog(targets, scope);
            d.ReadStatus(targets);
            d.Run();
        }

        private void Run()
        {
            _dlg = UI.GetUI().CreateDialog(LayoutFile);
            BlockDialog.Initialize init = OnInitialize;
            BlockDialog.DialogShown shown = OnShown;
            BlockDialog.Update update = OnUpdate;
            _keep.Add(init); _keep.Add(shown); _keep.Add(update);
            _dlg.AddInitializeHandler(init);
            _dlg.AddDialogShownHandler(shown);
            _dlg.AddUpdateHandler(update);
            Log.Info("Status dialog for " + _scope + " (" + _targets.Count + " parts)");
            try { _dlg.Launch(); }
            finally { _dlg.Dispose(); _dlg = null; }
        }

        // ------------------------------------------------------------------ dialog callbacks

        private void OnInitialize()
        {
            try
            {
                CompositeBlock top = _dlg.TopBlock;
                _tree = (Tree)top.FindBlock("treeStatus");
                _btnOut = top.FindBlock("btnCheckOut");
                _btnIn = top.FindBlock("btnCheckIn");
                _btnRefresh = top.FindBlock("btnRefresh");

                Tree.OnMenuCallback menu = OnMenu;
                Tree.OnMenuSelectionCallback pick = OnMenuSelection;
                Tree.OnDefaultActionCallback dbl = OnDoubleClick;
                Tree.ToolTipTextCallback tip = OnToolTip;
                _keep.Add(menu); _keep.Add(pick); _keep.Add(dbl); _keep.Add(tip);
                _tree.SetOnMenuHandler(menu);
                _tree.SetOnMenuSelectionHandler(pick);
                _tree.SetOnDefaultActionHandler(dbl);
                _tree.SetToolTipTextHandler(tip);
            }
            catch (Exception ex) { Log.Error("Status dialog: initialize failed", ex); }
        }

        private void OnShown()
        {
            try
            {
                _tree.InsertColumn(ColPart, "Part", 230);
                _tree.InsertColumn(ColVersion, "Version", 90);
                _tree.InsertColumn(ColLatest, "Latest", 110);
                _tree.InsertColumn(ColCheckedOut, "Checked out by", 160);
                _tree.InsertColumn(ColOwner, "Owner", 140);
                _tree.InsertColumn(ColFolder, "Folder", 260);
                _tree.SetColumnResizePolicy(ColFolder, Tree.ColumnResizePolicy.ResizeWithTree);
                for (int c = ColPart; c <= ColFolder; c++) _tree.SetColumnSortable(c, true);

                foreach (Target t in _targets)
                {
                    Node n = _tree.CreateNode(t.Name);
                    _tree.InsertNode(n, null, null, Tree.NodeInsertOption.Last);
                    _byNode[n.Tag] = t;
                    _nodeByPath[t.Path] = n;
                    ApplyRow(n, t);
                }
            }
            catch (Exception ex) { Log.Error("Status dialog: filling the list failed", ex); }
        }

        private int OnUpdate(UIBlock block)
        {
            try
            {
                string name = block != null ? block.Name : "";
                if (name == _btnRefresh.Name) { ReadStatus(_targets); ApplyAll(); return 0; }
                List<Target> sel = SelectedTargets(null);
                if (name == _btnOut.Name || name == _btnIn.Name)
                {
                    if (sel.Count == 0) { AddIn.Info("Status", "Select one or more rows in the list first."); return 0; }
                    if (name == _btnOut.Name) AddIn.RunCheckOut(new List<Target>(sel));
                    else AddIn.RunCheckIn(new List<Target>(sel), false, sel.Count + " selected part(s)");
                    ReadStatus(sel); ApplyAll();
                }
            }
            catch (Exception ex)
            {
                Log.Error("Status dialog: button failed", ex);
                AddIn.Info("Status", "Something went wrong: " + ex.Message);
            }
            return 0;
        }

        private void OnMenu(Tree tree, Node node, int column)
        {
            try
            {
                if (node == null) return;
                Target t = TargetOf(node);
                DriveStatus st = t != null ? StatusOf(t) : null;
                TreeListMenu m = tree.CreateMenu();
                m.AddMenuItem(MenuCheckOut, "Check Out", "knx_check_out");
                m.AddMenuItem(MenuCheckIn, "Check In", "knx_check_in");
                m.AddMenuItem(MenuCheckInComment, "Check In With Comment", "knx_check_in_comment");
                m.AddMenuItem(MenuUndo, "Undo Check Out", "knx_undo_check_out");
                m.AddSeparator();
                m.AddMenuItem(MenuRefresh, "Refresh to Latest", "knx_refresh");
                m.AddSeparator();
                m.AddMenuItem(MenuVersions, "Versions", "knx_versions");
                m.AddMenuItem(MenuHistory, "History", "knx_history");
                m.AddMenuItem(MenuExplorer, "Show in Explorer", "knx_explorer");
                m.AddSeparator();
                m.AddMenuItem(MenuReread, "Re-read Status", "knx_status");
                if (st != null && st.Available && tree.GetSelectedNodes().Length <= 1)
                {
                    // Grey out what doesn't apply to this one row.
                    m.SetItemDisable(MenuCheckOut, st.IsCheckedOut);
                    m.SetItemDisable(MenuCheckIn, !st.IsCheckedOut || st.CheckedOutByOther);
                    m.SetItemDisable(MenuCheckInComment, !st.IsCheckedOut || st.CheckedOutByOther);
                    m.SetItemDisable(MenuUndo, !st.IsCheckedOut || st.CheckedOutByOther);
                }
                tree.SetMenu(m);
            }
            catch (Exception ex) { Log.Error("Status dialog: menu failed", ex); }
        }

        private void OnMenuSelection(Tree tree, Node node, int id)
        {
            try
            {
                List<Target> sel = SelectedTargets(node);
                if (sel.Count == 0) return;
                string scope = sel.Count == 1 ? sel[0].Name : sel.Count + " selected parts";
                switch (id)
                {
                    case MenuCheckOut: AddIn.RunCheckOut(new List<Target>(sel)); break;
                    case MenuCheckIn: AddIn.RunCheckIn(new List<Target>(sel), false, scope); break;
                    case MenuCheckInComment: AddIn.RunCheckIn(new List<Target>(sel), true, scope); break;
                    case MenuUndo: AddIn.RunUndoCheckOut(new List<Target>(sel), scope); break;
                    case MenuRefresh: AddIn.RunRefresh(new List<Target>(sel), true); break;
                    case MenuVersions: AddIn.RunDriveWindow(new List<Target>(sel.GetRange(0, 1)), "Versions"); return;
                    case MenuHistory: AddIn.RunDriveWindow(new List<Target>(sel.GetRange(0, 1)), "History"); return;
                    case MenuExplorer: Drive.ShowInExplorer(sel[0].Path); return;
                    case MenuReread: break;
                }
                ReadStatus(sel);
                ApplyAll();
            }
            catch (Exception ex)
            {
                Log.Error("Status dialog: menu action failed", ex);
                AddIn.Info("Status", "Something went wrong: " + ex.Message);
            }
        }

        private void OnDoubleClick(Tree tree, Node node, int column)
        {
            Target t = TargetOf(node);
            if (t != null) Drive.ShowInExplorer(t.Path);
        }

        private string OnToolTip(Tree tree, Node node, int column)
        {
            Target t = TargetOf(node);
            if (t == null) return "";
            DriveStatus st = StatusOf(t);
            string s = t.Path;
            if (st != null && st.Available) s += "\n" + st.Raw.Trim();
            return s + "\n\nRight-click for Kenesto commands. Double-click to show in Explorer.";
        }

        // ------------------------------------------------------------------ rows

        private Target TargetOf(Node node)
        {
            if (node == null) return null;
            Target t;
            return _byNode.TryGetValue(node.Tag, out t) ? t : null;
        }

        private DriveStatus StatusOf(Target t)
        {
            DriveStatus st;
            return _status.TryGetValue(t.Path, out st) ? st : null;
        }

        private List<Target> SelectedTargets(Node clicked)
        {
            List<Target> list = new List<Target>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Node n in _tree.GetSelectedNodes())
            {
                Target t = TargetOf(n);
                if (t != null && seen.Add(t.Path)) list.Add(t);
            }
            Target c = TargetOf(clicked);
            if (c != null && !seen.Contains(c.Path)) { list.Clear(); list.Add(c); }
            return list;
        }

        private void ReadStatus(List<Target> which)
        {
            List<string> paths = new List<string>();
            foreach (Target t in which) if (Drive.IsOnKenestoDrive(t.Path)) paths.Add(t.Path);
            if (paths.Count == 0) return;
            Dictionary<string, DriveStatus> fresh = Notifier.Invoke(delegate
            {
                ProgressForm pf = paths.Count > 2 ? new ProgressForm("Status") : null;
                if (pf != null) pf.Show();
                try
                {
                    return Drive.GetStatuses(paths, delegate (int done, int total)
                    {
                        if (pf != null) pf.Step("Reading Kenesto status... " + done + " of " + total, done, total);
                    });
                }
                finally { if (pf != null) pf.Close(); }
            });
            foreach (KeyValuePair<string, DriveStatus> kv in fresh) _status[kv.Key] = kv.Value;
        }

        private void ApplyAll()
        {
            foreach (Target t in _targets)
            {
                Node n;
                if (_nodeByPath.TryGetValue(t.Path, out n)) ApplyRow(n, t);
            }
        }

        private void ApplyRow(Node n, Target t)
        {
            bool modified = false;
            try { modified = t.Part != null && t.Part.IsModified; } catch { }
            DriveStatus st = StatusOf(t);
            string icon, version = "", latest = "", who = "", owner = "";
            if (!Drive.IsOnKenestoDrive(t.Path)) { icon = "knx_row_unknown"; who = "(not on Kenesto Drive)"; }
            else if (st == null || !st.Available) { icon = "knx_row_unknown"; who = "(no answer from Kenesto Drive)"; }
            else
            {
                version = st.Version;
                int paren = version.IndexOf('(');
                if (paren > 0) version = version.Substring(0, paren).Trim();
                latest = st.IsLatest == true ? "Yes" : st.IsLatest == false ? "No - newer exists" : "";
                who = !st.IsCheckedOut ? "-" : st.CheckedOutByMe ? "You" : st.CheckedOutBy;
                owner = st.Owner;
                icon = st.CheckedOutByOther ? "knx_row_other"
                     : st.IsLatest == false ? "knx_row_old"
                     : st.CheckedOutByMe ? "knx_row_mine"
                     : st.IsCheckedOut ? "knx_row_other"
                     : "knx_row_free";
            }
            n.DisplayIcon = icon;
            n.SelectedIcon = icon;
            n.SetColumnDisplayText(ColPart, t.Name + (modified ? "  (unsaved)" : ""));
            n.SetColumnDisplayText(ColVersion, version);
            n.SetColumnDisplayText(ColLatest, latest);
            n.SetColumnDisplayText(ColCheckedOut, who);
            n.SetColumnDisplayText(ColOwner, owner);
            n.SetColumnDisplayText(ColFolder, Path.GetDirectoryName(t.Path));
        }
    }
}
