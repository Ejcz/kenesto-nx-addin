// TubeMaterialDialog.cs - "Tube Materials" as a native NX dialog (Block UI Styler). Layout: application\kenesto_tubemat.dlx
// Runs on NX's thread. Edits TmAssembly.NewDefault / TmTube.NewOverride; TubeMaterials applies them.

using System;
using System.Collections.Generic;
using System.IO;
using NXOpen;
using NXOpen.BlockStyler;

namespace KenestoNX
{
    internal class TubeMaterialDialog
    {
        public static string LayoutFile
        {
            get { return Path.Combine(Path.Combine(Config.AddInRoot, "application"), "kenesto_tubemat.dlx"); }
        }

        private const string Inherit = "(inherit)", UseDefault = "(assembly default)";
        private const int RedColor = 186;

        private readonly List<TmAssembly> _asm;
        private readonly List<TmTube> _tubes;
        private readonly Dictionary<string, TmAssembly> _byPath = new Dictionary<string, TmAssembly>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _mats = new List<string>();
        private readonly string[] _asmVal, _tubeVal;
        private readonly Node[] _asmNode, _tubeNode;
        private bool _ok;

        private BlockDialog _dlg;
        private readonly List<Delegate> _keep = new List<Delegate>();
        private Tree _ta, _tt;
        private NXOpen.BlockStyler.SelectObject _sel;
        private Enumeration _setMat;
        private UIBlock _btnSet;

        private TubeMaterialDialog(List<TmAssembly> asm, List<TmTube> tubes)
        {
            _asm = asm; _tubes = tubes;
            foreach (TmAssembly a in asm) _byPath[a.Path] = a;
            foreach (string[] m in LibraryRules.Materials) _mats.Add(m[0]);
            foreach (TmAssembly a in asm) if (a.Default.Length > 0 && !_mats.Contains(a.Default)) _mats.Add(a.Default);
            foreach (TmTube t in tubes) if (t.Override.Length > 0 && !_mats.Contains(t.Override)) _mats.Add(t.Override);
            _asmVal = new string[asm.Count]; _asmNode = new Node[asm.Count];
            _tubeVal = new string[tubes.Count]; _tubeNode = new Node[tubes.Count];
            for (int i = 0; i < asm.Count; i++) _asmVal[i] = asm[i].Default;
            for (int i = 0; i < tubes.Count; i++) _tubeVal[i] = tubes[i].Override;
        }

        /// True when the user pressed OK (NewDefault / NewOverride are filled in).
        public static bool Show(List<TmAssembly> asm, List<TmTube> tubes)
        {
            TubeMaterialDialog d = new TubeMaterialDialog(asm, tubes);
            d._dlg = UI.GetUI().CreateDialog(LayoutFile);
            BlockDialog.Initialize init = d.OnInitialize;
            BlockDialog.DialogShown shown = d.OnShown;
            BlockDialog.Update update = d.OnUpdate;
            BlockDialog.Ok ok = d.OnOk;
            d._keep.Add(init); d._keep.Add(shown); d._keep.Add(update); d._keep.Add(ok);
            d._dlg.AddInitializeHandler(init);
            d._dlg.AddDialogShownHandler(shown);
            d._dlg.AddUpdateHandler(update);
            d._dlg.AddOkHandler(ok);
            try { d._dlg.Launch(); }
            finally { d._dlg.Dispose(); d._dlg = null; }
            return d._ok;
        }

        private void OnInitialize()
        {
            try
            {
                CompositeBlock top = _dlg.TopBlock;
                _ta = (Tree)top.FindBlock("treeDefaults");
                _tt = (Tree)top.FindBlock("treeTubes");
                _sel = (NXOpen.BlockStyler.SelectObject)top.FindBlock("selTubes");
                _setMat = (Enumeration)top.FindBlock("enumSetMat");
                _btnSet = top.FindBlock("btnSetMat");
                List<string> m = new List<string>(_mats); m.Add(UseDefault);
                _setMat.SetEnumMembers(m.ToArray());

                Tree.AskEditControlCallback ask = OnAskEdit;
                Tree.OnEditOptionSelectedCallback picked = OnEditPicked;
                _keep.Add(ask); _keep.Add(picked);
                _ta.SetAskEditControlHandler(ask); _ta.SetOnEditOptionSelectedHandler(picked);
                _tt.SetAskEditControlHandler(ask); _tt.SetOnEditOptionSelectedHandler(picked);
            }
            catch (Exception ex) { Log.Error("Tube Materials dialog: initialize failed", ex); }
        }

        private void OnShown()
        {
            try
            {
                _ta.InsertColumn(0, "Assembly", 240);
                _ta.InsertColumn(1, "Tubes", 50);
                _ta.InsertColumn(2, "Default material", 130);
                _ta.InsertColumn(3, "In effect", 220);
                _ta.SetColumnResizePolicy(3, Tree.ColumnResizePolicy.ResizeWithTree);
                for (int i = 0; i < _asm.Count; i++)
                {
                    Node n = _ta.CreateNode(_asm[i].Name + (_asm[i].IsDisplay ? "  (top)" : ""));
                    _ta.InsertNode(n, null, null, Tree.NodeInsertOption.Last);
                    n.SetColumnDisplayText(1, _asm[i].Tubes > 0 ? _asm[i].Tubes.ToString() : "");
                    _asmNode[i] = n;
                }
                _tt.InsertColumn(0, "Tube", 50);
                _tt.InsertColumn(1, "Assembly", 170);
                _tt.InsertColumn(2, "Stock", 220);
                _tt.InsertColumn(3, "Length", 70);
                _tt.InsertColumn(4, "Material", 130);
                _tt.InsertColumn(5, "In effect", 120);
                _tt.SetColumnResizePolicy(5, Tree.ColumnResizePolicy.ResizeWithTree);
                for (int c = 0; c <= 5; c++) _tt.SetColumnSortable(c, false);
                List<Node> pre = new List<Node>();
                for (int i = 0; i < _tubes.Count; i++)
                {
                    TmTube t = _tubes[i];
                    Node n = _tt.CreateNode("T" + t.Id);
                    _tt.InsertNode(n, null, null, Tree.NodeInsertOption.Last);
                    n.SetColumnDisplayText(1, t.PartName);
                    n.SetColumnDisplayText(2, t.Name);
                    n.SetColumnDisplayText(3, t.Length.ToString("0.###"));
                    _tubeNode[i] = n;
                    if (t.Selected) pre.Add(n);
                }
                if (pre.Count > 0) _tt.SelectNodes(pre.ToArray(), true, false);
                Refresh();
            }
            catch (Exception ex) { Log.Error("Tube Materials dialog: filling it failed", ex); }
        }

        // ------------------------------------------------------------------ in-place editing

        private int IndexOf(Node[] nodes, Node n) { for (int i = 0; i < nodes.Length; i++) if (nodes[i] != null && nodes[i].Tag == n.Tag) return i; return -1; }

        private Tree.ControlType OnAskEdit(Tree tree, Node node, int col)
        {
            List<string> opts = new List<string>();
            int sel;
            if (tree.Name == _ta.Name)
            {
                int i = IndexOf(_asmNode, node);
                if (i < 0 || col != 2) return Tree.ControlType.None;
                opts.Add(Inherit); opts.AddRange(_mats);
                sel = Math.Max(0, opts.IndexOf(_asmVal[i].Length > 0 ? _asmVal[i] : Inherit));
            }
            else
            {
                int i = IndexOf(_tubeNode, node);
                if (i < 0 || col != 4) return Tree.ControlType.None;
                opts.Add(UseDefault); opts.AddRange(_mats);
                sel = Math.Max(0, opts.IndexOf(_tubeVal[i].Length > 0 ? _tubeVal[i] : UseDefault));
            }
            tree.SetEditOptions(opts.ToArray(), sel);
            return Tree.ControlType.ComboBox;
        }

        private Tree.EditControlOption OnEditPicked(Tree tree, Node node, int col, int index, string text, Tree.ControlType type)
        {
            try
            {
                string v = text == Inherit || text == UseDefault ? "" : (text ?? "");
                if (tree.Name == _ta.Name) { int i = IndexOf(_asmNode, node); if (i >= 0) _asmVal[i] = v; }
                else
                {
                    int i = IndexOf(_tubeNode, node);
                    if (i < 0) return Tree.EditControlOption.Reject;
                    // Editing one of several selected rows changes all of them.
                    bool inSelection = node.IsSelected;
                    if (inSelection) foreach (Node n in _tt.GetSelectedNodes()) { int k = IndexOf(_tubeNode, n); if (k >= 0) _tubeVal[k] = v; }
                    else _tubeVal[i] = v;
                }
                Refresh();
            }
            catch (Exception ex) { Log.Error("Tube Materials: edit", ex); }
            return Tree.EditControlOption.Accept;
        }

        // ------------------------------------------------------------------ selection and buttons

        private int OnUpdate(UIBlock block)
        {
            try
            {
                string bn = block != null ? block.Name : "";
                if (bn == _sel.Name)
                {
                    // Tubes picked in the graphics window: select their rows.
                    List<NXObject> objs = new List<NXObject>();
                    foreach (TaggedObject o in _sel.GetSelectedObjects()) if (o is NXObject) objs.Add((NXObject)o);
                    HashSet<string> keys = TubeMaterials.TubeKeys(objs);
                    List<Node> nodes = new List<Node>();
                    for (int i = 0; i < _tubes.Count; i++) if (keys.Contains(TubeMaterials.Key(_tubes[i].PartPath, _tubes[i].IndexInPart))) nodes.Add(_tubeNode[i]);
                    Node[] old = _tt.GetSelectedNodes();
                    if (old != null && old.Length > 0) _tt.SelectNodes(old, false, false);
                    if (nodes.Count > 0) { _tt.SelectNodes(nodes.ToArray(), true, false); nodes[0].ScrollTo(0, Node.Scroll.Center); }
                }
                else if (bn == _btnSet.Name)
                {
                    string v = _setMat.ValueAsString == UseDefault ? "" : _setMat.ValueAsString;
                    Node[] sel = _tt.GetSelectedNodes();
                    if (sel == null || sel.Length == 0) { AddIn.Info("Tube Materials", "Select tubes in the graphics window or in the Tubes list first."); return 0; }
                    foreach (Node n in sel) { int k = IndexOf(_tubeNode, n); if (k >= 0) _tubeVal[k] = v; }
                    Refresh();
                }
            }
            catch (Exception ex) { Log.Error("Tube Materials dialog: update failed", ex); }
            return 0;
        }

        // ------------------------------------------------------------------ display

        private string Effective(string path, out string from)
        {
            from = "";
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            TmAssembly a;
            while (path != null && _byPath.TryGetValue(path, out a) && seen.Add(path))
            {
                string v = _asmVal[_asm.IndexOf(a)];
                if (v.Length > 0) { from = a.Name; return v; }
                path = a.IsDisplay ? null : a.ParentPath;
            }
            return "";
        }

        private void Refresh()
        {
            for (int i = 0; i < _asm.Count; i++)
            {
                Node n = _asmNode[i];
                if (n == null) continue;
                string from, v = Effective(_asm[i].Path, out from);
                n.SetColumnDisplayText(2, _asmVal[i].Length > 0 ? _asmVal[i] : Inherit);
                n.SetColumnDisplayText(3, v.Length == 0 ? "not set" : v + (from != _asm[i].Name ? "  (from " + from + ")" : ""));
            }
            for (int i = 0; i < _tubes.Count; i++)
            {
                Node n = _tubeNode[i];
                if (n == null) continue;
                string from, v = _tubeVal[i].Length > 0 ? _tubeVal[i] : Effective(_tubes[i].PartPath, out from);
                n.SetColumnDisplayText(4, _tubeVal[i].Length > 0 ? _tubeVal[i] : UseDefault);
                n.SetColumnDisplayText(5, v.Length == 0 ? "not set" : v);
                try { n.ForegroundColor = v.Length == 0 ? RedColor : 0; } catch { }
            }
        }

        private int OnOk()
        {
            for (int i = 0; i < _asm.Count; i++) _asm[i].NewDefault = _asmVal[i];
            for (int i = 0; i < _tubes.Count; i++) _tubes[i].NewOverride = _tubeVal[i];
            _ok = true;
            return 0;
        }
    }
}
