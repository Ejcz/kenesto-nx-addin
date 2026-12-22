// LibraryDialog.cs - "Add to Library" as a native NX dialog (Block UI Styler). Layout: application\kenesto_library.dlx
// Runs on NX's thread. Fills in a LibraryEntry; LibraryCommands does the saving.

using System;
using System.Collections.Generic;
using System.IO;
using NXOpen;
using NXOpen.BlockStyler;

namespace KenestoNX
{
    internal class LibraryDialog
    {
        public static string LayoutFile
        {
            get { return Path.Combine(Path.Combine(Config.AddInRoot, "application"), "kenesto_library.dlx"); }
        }

        private const string None = "(none)";
        private static readonly string[] Genders = { "m", "f" };
        private static readonly string[] Dashes = { "", "2", "3", "4", "5", "6", "8", "10", "12", "16", "20", "24", "32" };
        private static readonly string[] ListKinds = { "Vendor", "Type", "Material", "Port type" };

        private readonly LibraryEntry _start;
        private readonly string _leaf, _root;
        private LibraryEntry _result;
        private BlockDialog _dlg;
        private readonly List<Delegate> _keep = new List<Delegate>();

        private Enumeration _cat, _mat, _type, _outlets, _vendor, _alt, _priceUnit, _massUnit, _listKind;
        private StringBlock _name, _size, _mpn, _altMpn, _desc, _link, _notes, _fileName, _folder, _check, _customName, _code, _codeName;
        private DoubleBlock _price, _mass;
        private Toggle _custom;
        private Tree _ports;
        private UIBlock _grpPorts, _btnAdd, _btnRemove;
        private readonly Node[] _portNodes = new Node[6];
        private readonly string[,] _portVals = new string[6, 3];   // type, gender, dash
        private string _autoDesc = "", _autoLink = "", _autoAltMpn = "";

        private LibraryDialog(LibraryEntry start, string leaf, string root) { _start = start.Clone(); _leaf = leaf; _root = root; }

        /// Shows the dialog; returns the filled-in entry (FileName set), or null if cancelled.
        public static LibraryEntry Show(LibraryEntry start, string leaf, string root)
        {
            LibraryDialog d = new LibraryDialog(start, leaf, root);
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
            return d._result;
        }

        // ------------------------------------------------------------------ setup

        private void OnInitialize()
        {
            try
            {
                CompositeBlock top = _dlg.TopBlock;
                Func<string, UIBlock> f = delegate (string n) { return top.FindBlock(n); };
                _cat = (Enumeration)f("enumCategory"); _mat = (Enumeration)f("enumMaterial"); _type = (Enumeration)f("enumType");
                _outlets = (Enumeration)f("enumOutlets"); _vendor = (Enumeration)f("enumVendor"); _alt = (Enumeration)f("enumAltVendor");
                _priceUnit = (Enumeration)f("enumPriceUnit"); _massUnit = (Enumeration)f("enumMassUnit"); _listKind = (Enumeration)f("enumListKind");
                _name = (StringBlock)f("strName"); _size = (StringBlock)f("strSize"); _mpn = (StringBlock)f("strMPN");
                _altMpn = (StringBlock)f("strAltMPN"); _desc = (StringBlock)f("strDesc"); _link = (StringBlock)f("strLink");
                _notes = (StringBlock)f("strNotes"); _fileName = (StringBlock)f("strFileName"); _folder = (StringBlock)f("strFolder");
                _check = (StringBlock)f("strCheck"); _customName = (StringBlock)f("strCustomName");
                _code = (StringBlock)f("strCode"); _codeName = (StringBlock)f("strCodeName");
                _price = (DoubleBlock)f("dblPrice"); _mass = (DoubleBlock)f("dblMass");
                _custom = (Toggle)f("togCustomName");
                _ports = (Tree)f("treePorts");
                _grpPorts = f("grpPorts"); _btnAdd = f("btnAddCode"); _btnRemove = f("btnRemoveCode");

                _cat.SetEnumMembers(LibraryRules.Categories);
                _outlets.SetEnumMembers(new[] { "2", "3", "4", "5", "6", "7", "8", "10", "12" });
                _priceUnit.SetEnumMembers(new[] { "each", "ft", "in", "m", "pack" });
                _massUnit.SetEnumMembers(new[] { "lb", "kg", "g", "oz" });
                _listKind.SetEnumMembers(ListKinds);
                FillLists();

                Tree.AskEditControlCallback ask = OnAskEdit;
                Tree.OnEditOptionSelectedCallback picked = OnEditPicked;
                _keep.Add(ask); _keep.Add(picked);
                _ports.SetAskEditControlHandler(ask);
                _ports.SetOnEditOptionSelectedHandler(picked);
            }
            catch (Exception ex) { Log.Error("Add to Library dialog: initialize failed", ex); }
        }

        /// Vendor / type / material lists (built-in + the team's added codes).
        private void FillLists()
        {
            List<string> m = new List<string> { None };
            foreach (string[] x in LibraryRules.Materials) m.Add(x[0] + " - " + x[1]);
            _mat.SetEnumMembers(m.ToArray());
            List<string> t = new List<string>();
            foreach (string[] x in LibraryRules.Types) t.Add(x[0] + " - " + x[1]);
            _type.SetEnumMembers(t.ToArray());
            List<string> v = new List<string> { None };
            foreach (string[] x in LibraryRules.Vendors) v.Add(x[1]);
            _vendor.SetEnumMembers(v.ToArray());
            _alt.SetEnumMembers(v.ToArray());
        }

        private void OnShown()
        {
            try
            {
                _ports.InsertColumn(0, "Port", 60);
                _ports.InsertColumn(1, "Type", 90);
                _ports.InsertColumn(2, "Gender", 70);
                _ports.InsertColumn(3, "Dash", 70);
                _ports.InsertColumn(4, "Means", 240);
                _ports.SetColumnResizePolicy(4, Tree.ColumnResizePolicy.ResizeWithTree);
                for (int i = 0; i < 6; i++)
                {
                    Node n = _ports.CreateNode("Port " + (i + 1));
                    _ports.InsertNode(n, null, null, Tree.NodeInsertOption.Last);
                    _portNodes[i] = n;
                    _portVals[i, 0] = ""; _portVals[i, 1] = "m"; _portVals[i, 2] = "";
                    System.Text.RegularExpressions.Match pm = System.Text.RegularExpressions.Regex.Match(_start.Ports[i] ?? "", @"^([A-Za-z]+?)([mf])-(\d+)$");
                    if (pm.Success) { _portVals[i, 0] = pm.Groups[1].Value.ToUpperInvariant(); _portVals[i, 1] = pm.Groups[2].Value; _portVals[i, 2] = pm.Groups[3].Value; }
                    ShowPort(i);
                }
                Load(_start);
                UpdateUi();
            }
            catch (Exception ex) { Log.Error("Add to Library dialog: filling it failed", ex); }
        }

        private void Load(LibraryEntry s)
        {
            Pick(_cat, s.Category);
            Pick(_mat, s.Material.Length > 0 ? s.Material : None);
            string tb = LibraryRules.TypeBase(s.Type);
            Pick(_type, tb.Length > 0 ? tb : "AD");
            if (tb == "MAN" && s.Type.Length > 4) Pick(_outlets, s.Type.Substring(4));
            _name.Value = s.FileName; _size.Value = s.Size;
            Pick(_vendor, s.Vendor.Length > 0 ? LibraryRules.VendorName(LibraryRules.VendorCode(s.Vendor)) : None);
            Pick(_alt, s.AltVendor.Length > 0 ? LibraryRules.VendorName(LibraryRules.VendorCode(s.AltVendor)) : None);
            _mpn.Value = s.MPN; _altMpn.Value = s.AltMPN;
            _desc.Value = s.Description; _link.Value = s.Link; _notes.Value = s.Notes;
            double v = Num.Parse(s.Price); _price.Value = double.IsNaN(v) ? 0 : v;
            v = Num.Parse(s.Mass); _mass.Value = double.IsNaN(v) ? 0 : v;
            Pick(_priceUnit, s.PriceUnit.Length > 0 ? s.PriceUnit : "each");
            Pick(_massUnit, s.MassUnit.Length > 0 ? s.MassUnit : "lb");
            _autoDesc = s.Description.Length > 0 && s.Description != LibraryRules.AutoDescription(s) ? "\u0001" : s.Description;   // \u0001 = typed by hand
            _autoLink = s.Link.Length > 0 && s.Link != LibraryRules.AutoLink(s) ? "\u0001" : s.Link;
            _autoAltMpn = s.AltMPN;
        }

        private static void Pick(Enumeration e, string value)
        {
            foreach (string m in e.GetEnumMembers())
                if (m == value || m.StartsWith(value + " - ")) { e.ValueAsString = m; return; }
        }

        private static string Code(Enumeration e)
        {
            string v = e.ValueAsString ?? "";
            if (v == None) return "";
            int d = v.IndexOf(" - ");
            return d > 0 ? v.Substring(0, d) : v;
        }

        // ------------------------------------------------------------------ ports table

        private int PortIndex(Node n) { for (int i = 0; i < 6; i++) if (_portNodes[i] != null && _portNodes[i].Tag == n.Tag) return i; return -1; }

        private Tree.ControlType OnAskEdit(Tree tree, Node node, int col)
        {
            int i = PortIndex(node);
            if (i < 0 || col < 1 || col > 3) return Tree.ControlType.None;
            List<string> opts = new List<string>();
            if (col == 1) { opts.Add(""); opts.AddRange(LibraryRules.PortTypes); }
            else if (col == 2) opts.AddRange(Genders);
            else opts.AddRange(Dashes);
            int sel = Math.Max(0, opts.IndexOf(_portVals[i, col - 1]));
            tree.SetEditOptions(opts.ToArray(), sel);
            return Tree.ControlType.ComboBox;
        }

        private Tree.EditControlOption OnEditPicked(Tree tree, Node node, int col, int index, string text, Tree.ControlType type)
        {
            try
            {
                int i = PortIndex(node);
                if (i < 0 || col < 1 || col > 3) return Tree.EditControlOption.Reject;
                _portVals[i, col - 1] = text ?? "";
                ShowPort(i);
                UpdateUi();
            }
            catch (Exception ex) { Log.Error("Add to Library: port edit", ex); }
            return Tree.EditControlOption.Accept;
        }

        private void ShowPort(int i)
        {
            Node n = _portNodes[i];
            string t = _portVals[i, 0], g = _portVals[i, 1], d = _portVals[i, 2];
            n.SetColumnDisplayText(1, t.Length > 0 ? t : "-");
            n.SetColumnDisplayText(2, t.Length > 0 ? g : "");
            n.SetColumnDisplayText(3, t.Length > 0 ? (d.Length > 0 ? d : "?") : "");
            int dash;
            n.SetColumnDisplayText(4, t.Length > 0 && int.TryParse(d, out dash) ? LibraryRules.DescribePort(t + g + "-" + dash) : (t.Length > 0 ? "pick a dash size" : "click Type to set this port"));
        }

        // ------------------------------------------------------------------ live update

        private int OnUpdate(UIBlock block)
        {
            try
            {
                string bn = block != null ? block.Name : "";
                if (bn == _btnAdd.Name || bn == _btnRemove.Name) { CustomizeList(bn == _btnAdd.Name); return 0; }
                if (bn == _desc.Name) _autoDesc = "\u0001";
                if (bn == _link.Name) _autoLink = "\u0001";
                UpdateUi();
            }
            catch (Exception ex) { Log.Error("Add to Library dialog: update failed", ex); }
            return 0;
        }

        private LibraryEntry Gather()
        {
            LibraryEntry e = _start.Clone();
            e.Category = _cat.ValueAsString;
            bool ports = LibraryRules.HasPortNaming(e.Category);
            e.Material = Code(_mat);
            string t = ports ? Code(_type) : "";
            if (t == "MAN") t = "MAN-" + _outlets.ValueAsString;
            e.Type = t;
            for (int i = 0; i < 6; i++)
            {
                string pt = ports ? _portVals[i, 0] : "", pd = _portVals[i, 2];
                e.Ports[i] = pt.Length == 0 ? "" : pt + _portVals[i, 1] + "-" + (pd.Length > 0 ? pd : "?");
            }
            if (!ports) e.FileName = (_name.Value ?? "").Trim();
            e.Size = (_size.Value ?? "").Trim();
            e.Vendor = _vendor.ValueAsString == None ? "" : _vendor.ValueAsString;
            e.AltVendor = _alt.ValueAsString == None ? "" : _alt.ValueAsString;
            e.MPN = (_mpn.Value ?? "").Trim(); e.AltMPN = (_altMpn.Value ?? "").Trim();
            e.Description = (_desc.Value ?? "").Trim(); e.Link = (_link.Value ?? "").Trim(); e.Notes = (_notes.Value ?? "").Trim();
            e.Price = _price.Value > 0 ? _price.Value.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) : "";
            e.PriceUnit = _priceUnit.ValueAsString;
            e.Mass = _mass.Value > 0 ? _mass.Value.ToString("0.#####", System.Globalization.CultureInfo.InvariantCulture) : "";
            e.MassUnit = _massUnit.ValueAsString;
            return e;
        }

        /// Name, problems, visibility and the automatic fields.
        private string UpdateUi()
        {
            string cat = _cat.ValueAsString;
            bool ports = LibraryRules.HasPortNaming(cat);
            _grpPorts.Show = ports;
            _type.Show = ports;
            _outlets.Show = ports && Code(_type) == "MAN";
            _name.Show = !ports; _size.Show = !ports;
            bool noMat = ports && Array.IndexOf(LibraryRules.NoMaterialTypes, Code(_type)) >= 0;
            _mat.Enable = !noMat;
            if (noMat) Pick(_mat, None);
            _customName.Show = _custom.Value;

            // Brennan -> Titan as the alternate (same parts; Brennan has the CAD)
            if (LibraryRules.VendorCode(_vendor.ValueAsString) == "BR" && (_mpn.Value ?? "").Trim().Length > 0)
            {
                if (_alt.ValueAsString == None) Pick(_alt, LibraryRules.VendorName("TI"));
                if (LibraryRules.VendorCode(_alt.ValueAsString) == "TI" && ((_altMpn.Value ?? "") == "" || _altMpn.Value == _autoAltMpn))
                {
                    _autoAltMpn = LibraryRules.SuggestTitanFromBrennan(_mpn.Value.Trim());
                    _altMpn.Value = _autoAltMpn;
                }
            }

            LibraryEntry e = Gather();
            if (_autoDesc != "\u0001" && ports) { _autoDesc = LibraryRules.AutoDescription(e); _desc.Value = _autoDesc; e.Description = _autoDesc; }
            if (_autoLink != "\u0001") { _autoLink = LibraryRules.AutoLink(e); _link.Value = _autoLink; e.Link = _autoLink; }

            string problem;
            string name = Name(e, out problem);
            _fileName.Value = name.Length > 0 ? name + (cat == "Stock" ? "" : ".prt") : "";
            _folder.Value = cat == "Stock" ? "Stock spreadsheet only (no part file is copied)" : LibraryStore.CategoryFolder(_root, cat);
            _check.Value = problem.Length > 0 ? problem : "OK";
            return problem;
        }

        private string Name(LibraryEntry e, out string problem)
        {
            if (_custom.Value)
            {
                string own = Path.GetFileNameWithoutExtension((_customName.Value ?? "").Trim());
                problem = own.Length == 0 ? "Type your own file name (Customize)."
                        : own.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ? "The file name has characters Windows doesn't allow." : "";
                return own;
            }
            string name = LibraryRules.BuildName(e, out problem);
            if (problem.Length == 0 && name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) problem = "The name has characters Windows doesn't allow in file names.";
            return name;
        }

        // ------------------------------------------------------------------ customize: team lists

        private void CustomizeList(bool add)
        {
            string kind = _listKind.ValueAsString;
            string code = (_code.Value ?? "").Trim().ToUpperInvariant(), name = (_codeName.Value ?? "").Trim();
            if (code.Length == 0) { AddIn.Info("Customize", "Type the code first (e.g. SW for Swagelok)."); return; }
            string err = Notifier.Invoke(delegate { return add ? LibraryRules.AddCustom(kind, code, name) : LibraryRules.RemoveCustom(kind, code); });
            if (err.Length > 0) { AddIn.Info("Customize", err); return; }
            // keep current choices while the lists are rebuilt
            string m = _mat.ValueAsString, t = _type.ValueAsString, v = _vendor.ValueAsString, a = _alt.ValueAsString;
            FillLists();
            Pick(_mat, m.Split(' ')[0]); Pick(_type, t.Split(' ')[0]); Pick(_vendor, v); Pick(_alt, a);
            if (add)
            {
                if (kind == "Vendor") Pick(_vendor, name.Length > 0 ? name : code);
                if (kind == "Type") Pick(_type, code);
                if (kind == "Material") Pick(_mat, code);
            }
            _code.Value = ""; _codeName.Value = "";
            UpdateUi();
            string where = SharedCodes.PathFor().Length > 0 ? "the team's Library Codes spreadsheet" : "this computer's settings";
            AddIn.Info("Customize", (add ? "Added " : "Removed ") + kind.ToLowerInvariant() + " " + code + (add && name.Length > 0 ? " (" + name + ")" : "") + " in " + where + ".");
        }

        // ------------------------------------------------------------------ OK

        private int OnOk()
        {
            try
            {
                string problem = UpdateUi();
                if (problem.Length > 0) { AddIn.Info("Add to Library", problem); return 1; }
                LibraryEntry e = Gather();
                string p;
                e.FileName = Name(e, out p);
                if (e.Description.Length == 0) e.Description = LibraryRules.AutoDescription(e);
                e.Source = "spreadsheet";
                _result = e;
                return 0;
            }
            catch (Exception ex)
            {
                Log.Error("Add to Library dialog: OK failed", ex);
                AddIn.Info("Add to Library", "Something went wrong: " + ex.Message);
                return 1;
            }
        }
    }
}
