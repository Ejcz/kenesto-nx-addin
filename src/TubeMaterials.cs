// TubeMaterials.cs - "Tube Materials": a default tube material per assembly (inherited by sub-assemblies)
// and an override per tube. Defaults are the TUBE_MATERIAL attribute of the assembly; overrides are the
// routing characteristic MATERIAL on the tube's stock. The BOM and the cut list read both.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using NXOpen;
using NXOpen.Assemblies;
using NXOpen.Routing;
using Path = System.IO.Path;
using Point = System.Drawing.Point;
using Size = System.Drawing.Size;
using Font = System.Drawing.Font;
using Color = System.Drawing.Color;

namespace KenestoNX
{
    internal class TmAssembly
    {
        public string Path, Name, Default = "", NewDefault = "";
        public string ParentPath = "";
        public int Tubes;
        public bool IsDisplay;
    }

    internal class TmTube
    {
        public int Id;
        public string PartPath, PartName, Name, Override = "", NewOverride = "";
        public int IndexInPart;
        public double Length;
        public bool Selected;
    }

    internal static class TubeMaterials
    {
        public static void Run(Session s, UI ui)
        {
            const string title = "Tube Materials";
            BasePart display = s.Parts.BaseDisplay;
            if (display == null) { AddIn.Info(title, "Open the assembly with the tubes first."); return; }

            // Collect: assemblies, their parents and defaults; every tube with its own material.
            Bom.ParentOf.Clear();
            Dictionary<string, BomItem> items = new Dictionary<string, BomItem>(StringComparer.OrdinalIgnoreCase);
            if (display.ComponentAssembly != null && display.ComponentAssembly.RootComponent != null)
                Bom.Walk(display.ComponentAssembly.RootComponent, 1, items, new List<StructRow>(), new HashSet<string>(), false);
            HashSet<string> selected = SelectedTubeKeys(ui);

            List<TmTube> tubes = new List<TmTube>();
            Dictionary<string, TmAssembly> asm = new Dictionary<string, TmAssembly>(StringComparer.OrdinalIgnoreCase);
            string displayPath = HealthCheck.SafePath(display);
            Func<BasePart, TmAssembly> addAsm = null;
            addAsm = delegate (BasePart bp)
            {
                string p = HealthCheck.SafePath(bp);
                TmAssembly a;
                if (asm.TryGetValue(p, out a)) return a;
                a = new TmAssembly();
                a.Path = p; a.Name = bp.Leaf; a.IsDisplay = string.Equals(p, displayPath, StringComparison.OrdinalIgnoreCase);
                a.Default = a.NewDefault = LibraryAttributes.Get(bp, Bom.DefaultMaterialAttr);
                asm[p] = a;
                if (!a.IsDisplay)
                {
                    string parent;
                    a.ParentPath = Bom.ParentOf.TryGetValue(p, out parent) ? parent : displayPath;
                    BomItem it;
                    BasePart pb = string.Equals(a.ParentPath, displayPath, StringComparison.OrdinalIgnoreCase) ? display : (items.TryGetValue(a.ParentPath, out it) ? it.Part : null);
                    if (pb != null) addAsm(pb); else a.ParentPath = displayPath;
                }
                return a;
            };
            addAsm(display);
            List<BasePart> parts = new List<BasePart> { display };
            foreach (BomItem it in items.Values) if (it.Part != null && it.HasChildren) parts.Add(it.Part);
            int id = 0;
            HashSet<string> logged = new HashSet<string>();
            foreach (BasePart bp in parts)
            {
                Part p = bp as Part;
                if (p == null) continue;
                List<Stock> stocks = new List<Stock>();
                try { foreach (Stock st in p.RouteManager.Stocks) stocks.Add(st); } catch { continue; }
                if (stocks.Count == 0) continue;
                TmAssembly a = addAsm(bp);
                for (int i = 0; i < stocks.Count; i++)
                {
                    Stock st = stocks[i];
                    try { if (st.IsSpaceReservation()) continue; } catch { }
                    TmTube t = new TmTube();
                    t.Id = ++id; t.PartPath = a.Path; t.PartName = a.Name; t.IndexInPart = i;
                    TubeRun r = new TubeRun();
                    try { r.Diameter = st.Diameter; } catch { }
                    try { foreach (Curve c in st.GetSegments()) t.Length += c.GetLength(); } catch { }
                    Bom.DescribeStockPublic(st, r, logged);
                    t.Name = r.BaseName;
                    t.Override = t.NewOverride = r.Material;
                    t.Selected = selected.Contains(Key(a.Path, i));
                    tubes.Add(t);
                    a.Tubes++;
                }
            }
            if (tubes.Count == 0) { AddIn.Info(title, "No routed tubes (NX Routing stock) found in " + display.Leaf + "."); return; }
            List<TmAssembly> asmList = new List<TmAssembly>(asm.Values);
            asmList.Sort(delegate (TmAssembly x, TmAssembly y) { return x.IsDisplay ? -1 : y.IsDisplay ? 1 : string.Compare(x.Name, y.Name, StringComparison.OrdinalIgnoreCase); });
            string units = display.PartUnits == BasePart.Units.Inches ? "in" : "mm";

            bool ok = false;
            bool nxDialog = System.IO.File.Exists(TubeMaterialDialog.LayoutFile);
            if (nxDialog)
            {
                try { ok = TubeMaterialDialog.Show(asmList, tubes); }   // native NX dialog
                catch (Exception ex) { Log.Error("Tube Materials NX dialog failed; using the Windows version", ex); nxDialog = false; }
            }
            if (!nxDialog) ok = Notifier.Invoke(delegate
            {
                using (TubeMaterialForm f = new TubeMaterialForm(asmList, tubes, units))
                {
                    f.Shown += delegate { Front.Bring(f); };
                    return f.ShowDialog() == DialogResult.OK;
                }
            });
            if (!ok) return;

            // What changes, per part
            Dictionary<string, List<string>> changedParts = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            Action<string, string> note = delegate (string p, string what) { List<string> l; if (!changedParts.TryGetValue(p, out l)) { l = new List<string>(); changedParts[p] = l; } l.Add(what); };
            foreach (TmAssembly a in asmList) if (a.NewDefault != a.Default) note(a.Path, "default " + (a.NewDefault.Length > 0 ? a.NewDefault : "(inherit)"));
            foreach (TmTube t in tubes) if (t.NewOverride != t.Override) note(t.PartPath, "T" + t.Id + " " + (t.NewOverride.Length > 0 ? t.NewOverride : "(assembly default)"));
            if (changedParts.Count == 0) return;

            // Parts must be writable: check out the read-only ones on Kenesto Drive
            List<Target> toCheckOut = new List<Target>();
            foreach (string p in changedParts.Keys)
            {
                BasePart bp = Find(s, p);
                if (bp != null && bp.IsReadOnly && Drive.IsOnKenestoDrive(p)) toCheckOut.Add(AddIn.TargetFor(bp));
            }
            if (toCheckOut.Count > 0)
            {
                List<string> names = new List<string>(); foreach (Target t in toCheckOut) names.Add(t.Name);
                if (!AddIn.Ask(title, "These assemblies hold the changes and are read-only:\n   " + string.Join("\n   ", names.ToArray()) + "\n\nCheck them out now?")) return;
                AddIn.CheckOutQuiet(toCheckOut);
            }

            s.SetUndoMark(Session.MarkVisibility.Visible, "Tube materials");
            List<string> done = new List<string>(), failed = new List<string>();
            foreach (TmAssembly a in asmList)
            {
                if (a.NewDefault == a.Default) continue;
                BasePart bp = Find(s, a.Path);
                if (bp == null || bp.IsReadOnly) { failed.Add(a.Name + " (read-only)"); continue; }
                try
                {
                    if (a.NewDefault.Length > 0) bp.SetUserAttribute(Bom.DefaultMaterialAttr, -1, a.NewDefault, Update.Option.Later);
                    else bp.DeleteUserAttribute(NXObject.AttributeType.String, Bom.DefaultMaterialAttr, true, Update.Option.Later);
                    done.Add(a.Name + ": default " + (a.NewDefault.Length > 0 ? a.NewDefault : "(inherit)"));
                }
                catch (Exception ex) { failed.Add(a.Name + " (" + ex.Message + ")"); Log.Error("Tube material default " + a.Path, ex); }
            }
            foreach (TmTube t in tubes)
            {
                if (t.NewOverride == t.Override) continue;
                Part p = Find(s, t.PartPath) as Part;
                if (p == null || p.IsReadOnly) { failed.Add("T" + t.Id + " in " + t.PartName + " (read-only)"); continue; }
                try
                {
                    List<Stock> stocks = new List<Stock>();
                    foreach (Stock st in p.RouteManager.Stocks) stocks.Add(st);
                    if (t.IndexInPart >= stocks.Count) { failed.Add("T" + t.Id + " (tube not found any more)"); continue; }
                    stocks[t.IndexInPart].SetCharacteristic2("MATERIAL", t.NewOverride);   // "" = use the assembly default
                    done.Add("T" + t.Id + " in " + t.PartName + ": " + (t.NewOverride.Length > 0 ? t.NewOverride : "(assembly default)"));
                }
                catch (Exception ex) { failed.Add("T" + t.Id + " (" + ex.Message + ")"); Log.Error("Tube material T" + t.Id, ex); }
            }
            Log.Info(title + ":\n   " + string.Join("\n   ", done.ToArray()) + (failed.Count > 0 ? "\nFailed:\n   " + string.Join("\n   ", failed.ToArray()) : ""));
            List<string> partNames = new List<string>();
            foreach (string p in changedParts.Keys) partNames.Add(Path.GetFileNameWithoutExtension(p));
            string msg = "Updated " + done.Count + " setting(s)" + (failed.Count > 0 ? "; " + failed.Count + " failed:\n   " + string.Join("\n   ", failed.ToArray()) : ".") +
                         "\n\nChanged: " + string.Join(", ", partNames.ToArray()) + "\n\nSave them now? (Check them in afterwards so the team gets it.)";
            if (done.Count > 0 && AddIn.Ask(title, msg))
            {
                foreach (string p in changedParts.Keys)
                {
                    BasePart bp = Find(s, p);
                    if (bp == null || bp.IsReadOnly) continue;
                    try { PartSaveStatus st = bp.Save(BasePart.SaveComponents.False, BasePart.CloseAfterSave.False); if (st != null) st.Dispose(); }
                    catch (Exception ex) { AddIn.Info(title, "Couldn't save " + bp.Leaf + ":\n" + ex.Message); }
                }
            }
            else if (done.Count == 0) AddIn.Info(title, msg);
        }

        private static BasePart Find(Session s, string path)
        {
            foreach (BasePart bp in s.Parts) if (string.Equals(HealthCheck.SafePath(bp), path, StringComparison.OrdinalIgnoreCase)) return bp;
            return null;
        }

        /// Tubes picked in the graphics window or navigator before starting.
        private static HashSet<string> SelectedTubeKeys(UI ui)
        {
            List<NXObject> objs = new List<NXObject>();
            try
            {
                Selection sel = ui.SelectionManager;
                int n = sel.GetNumSelectedObjects();
                for (int i = 0; i < n; i++) { NXObject o = sel.GetSelectedTaggedObject(i) as NXObject; if (o != null) objs.Add(o); }
            }
            catch (Exception ex) { Log.Info("Tube Materials: reading the selection: " + ex.Message); }
            return TubeKeys(objs);
        }

        public static string Key(string partPath, int index) { return partPath.ToUpperInvariant() + "|" + index; }

        /// "partpath|index" of the tubes behind the given objects (tube segments, tube bodies or stock components,
        /// also when picked in the assembly).
        internal static HashSet<string> TubeKeys(IEnumerable<NXObject> picked)
        {
            HashSet<string> keys = new HashSet<string>();
            try
            {
                List<NXObject> objs = new List<NXObject>();
                foreach (NXObject o in picked)
                {
                    if (o == null) continue;
                    objs.Add(o);
                    try { if (o.IsOccurrence && o.Prototype is NXObject) objs.Add((NXObject)o.Prototype); } catch { }
                }
                List<Stock> stocks = new List<Stock>();
                foreach (NXObject o in objs)
                {
                    ISegment seg = o as ISegment;
                    if (seg != null) { try { stocks.AddRange(seg.GetSegmentStock()); } catch { } continue; }
                    Body b = o as Body;
                    Component c = o as Component;
                    if (b == null && c == null) continue;
                    Part owner = (c != null ? (c.Parent != null ? c.Parent.Prototype : null) : o.OwningPart) as Part;
                    if (owner == null) continue;
                    foreach (Stock st in owner.RouteManager.Stocks)
                    {
                        try
                        {
                            if (c != null) { Component sc = st.GetComponent(); if (sc != null && (sc.Tag == c.Tag || sc.Prototype == c.Prototype)) stocks.Add(st); continue; }
                            foreach (Body sb in st.GetBodies()) if (sb.Tag == b.Tag) stocks.Add(st);
                        }
                        catch { }
                    }
                }
                foreach (Stock st in stocks)
                {
                    Part owner = st.OwningPart as Part;
                    if (owner == null) continue;
                    int i = 0;
                    foreach (Stock x in owner.RouteManager.Stocks)
                    {
                        if (x.Tag == st.Tag) { keys.Add(Key(HealthCheck.SafePath(owner), i)); break; }
                        i++;
                    }
                }
            }
            catch (Exception ex) { Log.Info("Tube Materials: matching the selection: " + ex.Message); }
            return keys;
        }
    }

    internal class TubeMaterialForm : ScaledForm
    {
        private readonly List<TmAssembly> _asm;
        private readonly List<TmTube> _tubes;
        private readonly DataGridView _ga, _gt;
        private readonly Dictionary<string, TmAssembly> _byPath = new Dictionary<string, TmAssembly>(StringComparer.OrdinalIgnoreCase);
        private const string Inherit = "(inherit)", UseDefault = "(assembly default)";
        private bool _loading;

        public TubeMaterialForm(List<TmAssembly> asm, List<TmTube> tubes, string units)
        {
            _asm = asm; _tubes = tubes;
            foreach (TmAssembly a in asm) _byPath[a.Path] = a;
            Text = "Kenesto - Tube Materials";
            Font = new Font("Segoe UI", 9f);
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(900, 640);
            MinimizeBox = false;

            List<string> mats = new List<string>();
            foreach (string[] m in LibraryRules.Materials) mats.Add(m[0]);
            foreach (TmAssembly a in asm) if (a.Default.Length > 0 && !mats.Contains(a.Default)) mats.Add(a.Default);
            foreach (TmTube t in tubes) if (t.Override.Length > 0 && !mats.Contains(t.Override)) mats.Add(t.Override);

            Label h1 = new Label();
            h1.Text = "Default material per assembly. Sub-assemblies inherit it unless they have their own.";
            h1.Dock = DockStyle.Top; h1.Height = 26; h1.Padding = new Padding(8, 8, 0, 0);

            _ga = Grid();
            _ga.Dock = DockStyle.Top; _ga.Height = 170;
            _ga.Columns.Add(Text_("Assembly", 300));
            _ga.Columns.Add(Text_("Tubes", 60));
            _ga.Columns.Add(Combo("Default material", 160, Inherit, mats));
            _ga.Columns.Add(Text_("In effect", 220));
            foreach (TmAssembly a in asm) _ga.Rows.Add(a.Name + (a.IsDisplay ? "  (top)" : ""), a.Tubes > 0 ? a.Tubes.ToString() : "", a.Default.Length > 0 ? a.Default : Inherit, "");

            Label h2 = new Label();
            h2.Text = "Tubes. Pick a material only where a tube differs from its assembly's default. Tubes you selected in NX are highlighted. Select several rows (Ctrl/Shift-click) to set them together.";
            h2.Dock = DockStyle.Top; h2.Height = 30; h2.Padding = new Padding(8, 10, 0, 0);

            _gt = Grid();
            _gt.Dock = DockStyle.Fill;
            _gt.Columns.Add(Text_("Tube", 50));
            _gt.Columns.Add(Text_("Assembly", 220));
            _gt.Columns.Add(Text_("Stock", 220));
            _gt.Columns.Add(Text_("Length (" + units + ")", 90));
            _gt.Columns.Add(Combo("Material", 150, UseDefault, mats));
            _gt.Columns.Add(Text_("In effect", 140));
            foreach (TmTube t in tubes)
            {
                int r = _gt.Rows.Add("T" + t.Id, t.PartName, t.Name, t.Length.ToString("0.###"), t.Override.Length > 0 ? t.Override : UseDefault, "");
                if (t.Selected) _gt.Rows[r].DefaultCellStyle.BackColor = Color.FromArgb(255, 244, 200);
            }

            FlowLayoutPanel bar = new FlowLayoutPanel();
            bar.Dock = DockStyle.Bottom; bar.Height = 46; bar.FlowDirection = FlowDirection.RightToLeft; bar.Padding = new Padding(8);
            Button ok = new Button(); ok.Text = "Apply"; ok.Width = 110; ok.Height = 28;
            ok.Click += delegate { Commit(); DialogResult = DialogResult.OK; Close(); };
            Button cancel = new Button(); cancel.Text = "Cancel"; cancel.Width = 110; cancel.Height = 28; cancel.DialogResult = DialogResult.Cancel;
            Button setSel = new Button(); setSel.Text = "Set selected rows to..."; setSel.AutoSize = true; setSel.Height = 28;
            ContextMenuStrip pick = new ContextMenuStrip();
            foreach (string m in mats) { string mm = m; pick.Items.Add(mm, null, delegate { SetSelectedTubes(mm); }); }
            pick.Items.Add(UseDefault, null, delegate { SetSelectedTubes(UseDefault); });
            setSel.Click += delegate { pick.Show(setSel, new Point(0, setSel.Height)); };
            bar.Controls.Add(cancel); bar.Controls.Add(ok); bar.Controls.Add(setSel);
            CancelButton = cancel;

            Controls.Add(_gt); Controls.Add(h2); Controls.Add(_ga); Controls.Add(h1); Controls.Add(bar);
            _ga.CellValueChanged += delegate { Refresh_(); };
            _gt.CellValueChanged += delegate { Refresh_(); };
            _ga.CurrentCellDirtyStateChanged += delegate { if (_ga.IsCurrentCellDirty) _ga.CommitEdit(DataGridViewDataErrorContexts.Commit); };
            _gt.CurrentCellDirtyStateChanged += delegate { if (_gt.IsCurrentCellDirty) _gt.CommitEdit(DataGridViewDataErrorContexts.Commit); };
            Refresh_();
            // Start with the tubes picked in NX selected, so "Set selected rows to..." acts on them.
            Shown += delegate
            {
                _gt.ClearSelection(); _ga.ClearSelection();
                for (int i = 0; i < _tubes.Count; i++) if (_tubes[i].Selected) _gt.Rows[i].Selected = true;
            };
        }

        private static DataGridView Grid()
        {
            DataGridView g = new DataGridView();
            g.AllowUserToAddRows = false; g.AllowUserToDeleteRows = false; g.RowHeadersVisible = false;
            g.SelectionMode = DataGridViewSelectionMode.FullRowSelect; g.BackgroundColor = SystemColors.Window;
            g.EditMode = DataGridViewEditMode.EditOnEnter;
            g.DataError += delegate (object o, DataGridViewDataErrorEventArgs e) { e.ThrowException = false; };
            return g;
        }

        private static DataGridViewTextBoxColumn Text_(string h, int w)
        {
            DataGridViewTextBoxColumn c = new DataGridViewTextBoxColumn(); c.HeaderText = h; c.Width = w; c.ReadOnly = true; return c;
        }

        private static DataGridViewComboBoxColumn Combo(string h, int w, string first, List<string> mats)
        {
            DataGridViewComboBoxColumn c = new DataGridViewComboBoxColumn(); c.HeaderText = h; c.Width = w;
            c.Items.Add(first); foreach (string m in mats) c.Items.Add(m);
            c.FlatStyle = FlatStyle.Flat;
            return c;
        }

        private string Cell(DataGridView g, int r, int c) { object v = g.Rows[r].Cells[c].Value; return v == null ? "" : v.ToString(); }

        private void SetSelectedTubes(string m)
        {
            foreach (DataGridViewRow row in _gt.SelectedRows) row.Cells[4].Value = m;
            Refresh_();
        }

        private void Commit()
        {
            for (int i = 0; i < _asm.Count; i++) { string v = Cell(_ga, i, 2); _asm[i].NewDefault = v == Inherit ? "" : v; }
            for (int i = 0; i < _tubes.Count; i++) { string v = Cell(_gt, i, 4); _tubes[i].NewOverride = v == UseDefault ? "" : v; }
        }

        /// What each assembly and tube ends up with.
        private string Effective(string path, out string from)
        {
            from = "";
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            TmAssembly a;
            while (path != null && _byPath.TryGetValue(path, out a) && seen.Add(path))
            {
                int i = _asm.IndexOf(a);
                string v = Cell(_ga, i, 2);
                if (v.Length > 0 && v != Inherit) { from = a.Name; return v; }
                path = a.IsDisplay ? null : a.ParentPath;
            }
            return "";
        }

        private void Refresh_()
        {
            if (_loading || _gt == null || _ga == null) return;
            _loading = true;
            try
            {
                for (int i = 0; i < _asm.Count; i++)
                {
                    string from, v = Effective(_asm[i].Path, out from);
                    _ga.Rows[i].Cells[3].Value = v.Length == 0 ? "not set" : v + (from != _asm[i].Name ? "  (from " + from + ")" : "");
                }
                for (int i = 0; i < _tubes.Count; i++)
                {
                    string own = Cell(_gt, i, 4);
                    string from, v = own != UseDefault && own.Length > 0 ? own : Effective(_tubes[i].PartPath, out from);
                    _gt.Rows[i].Cells[5].Value = v.Length == 0 ? "not set" : v;
                    _gt.Rows[i].Cells[5].Style.ForeColor = v.Length == 0 ? Color.Firebrick : SystemColors.ControlText;
                }
            }
            finally { _loading = false; }
        }
    }
}
