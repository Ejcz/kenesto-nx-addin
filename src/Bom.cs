// Bom.cs - bill of materials and tube cut list / bend report, written as Excel files.
// Collecting runs on NX's thread; the file dialog runs on the Notifier thread.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using NXOpen;
using NXOpen.Assemblies;
using NXOpen.Routing;
using System.Text;
using Path = System.IO.Path;

namespace KenestoNX
{
    internal class BomItem
    {
        public string Path;
        public string Name;
        public BasePart Part;
        public int Qty;
        public bool HasChildren;
    }

    internal class StructRow
    {
        public int Level;
        public string Name;
        public string Path;
        public int QtyInParent;
    }

    internal class TubeRun
    {
        public int Id;
        public string RoutePart;
        public string StockName;
        public string StockKey = "";
        public List<string> LookupNames = new List<string>();
        public string Material = "", PartNumber = "", Check = "";
        public string BaseName = "";          // stock name without material, e.g. "TUBE_05_012 (0.5 OD x 0.12 wall)"
        public string TubeName = "";          // the team's stock name, e.g. TUBE_05_012
        public string MaterialSource = "";    // "set on the tube" / "default of <assembly>" / ""
        public string PartPath = "";
        public int IndexInPart;
        public double Wall;
        public Dictionary<string, string> Characteristics = new Dictionary<string, string>();
        public double Diameter;       // display units
        public double Length;         // display units, one tube
        public int Multiplier;        // how many times the route part occurs
        public List<double[]> Segments = new List<double[]>();   // {isStraight 1/0, length, bendRadius, bendAngleDeg}
        public List<double[]> Ybc = new List<double[]>();        // {Y, B, C, radius}
    }

    internal static class Bom
    {
        // ------------------------------------------------------------------ collecting (NX thread)

        /// child file -> parent assembly file (first place it was seen), for inheriting tube materials.
        internal static Dictionary<string, string> ParentOf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        internal static void Walk(Component c, int level, Dictionary<string, BomItem> items, List<StructRow> structure,
                                 HashSet<string> skip, bool recordStructure)
        {
            string parentPath = "";
            try { BasePart pp = c.Prototype as BasePart; if (pp != null) parentPath = HealthCheck.SafePath(pp); } catch { }
            // Group children by file so the structure sheet shows "4 x fitting" instead of four rows.
            Dictionary<string, List<Component>> groups = new Dictionary<string, List<Component>>(StringComparer.OrdinalIgnoreCase);
            List<string> order = new List<string>();
            foreach (Component child in c.GetChildren())
            {
                if (child.IsSuppressed) continue;
                string p = HealthCheck.ComponentFile(child);
                if (p.Length == 0 || skip.Contains(p)) continue;
                List<Component> g;
                if (!groups.TryGetValue(p, out g)) { g = new List<Component>(); groups[p] = g; order.Add(p); }
                if (parentPath.Length > 0 && !ParentOf.ContainsKey(p)) ParentOf[p] = parentPath;
                g.Add(child);
            }
            foreach (string p in order)
            {
                List<Component> g = groups[p];
                BomItem it;
                if (!items.TryGetValue(p, out it))
                {
                    it = new BomItem();
                    it.Path = p;
                    it.Name = System.IO.Path.GetFileNameWithoutExtension(p);
                    it.Part = g[0].Prototype as BasePart;
                    items[p] = it;
                }
                if (g[0].GetChildren().Length > 0) it.HasChildren = true;
                if (recordStructure)
                {
                    StructRow sr = new StructRow();
                    sr.Level = level; sr.Name = it.Name; sr.Path = p; sr.QtyInParent = g.Count;
                    structure.Add(sr);
                }
                for (int i = 0; i < g.Count; i++)
                {
                    it.Qty++;
                    // Only list the sub-structure once per group in the structure sheet.
                    Walk(g[i], level + 1, items, structure, skip, recordStructure && i == 0);
                }
            }
        }

        private static double UnitFactor(BasePart from, BasePart to)
        {
            bool fi = from.PartUnits == BasePart.Units.Inches, ti = to.PartUnits == BasePart.Units.Inches;
            if (fi == ti) return 1.0;
            return fi ? 25.4 : 1.0 / 25.4;
        }

        /// Routed tubes in the given parts. multiplier = how often each part occurs in the assembly.
        private static List<TubeRun> CollectTubes(BasePart display, Dictionary<string, BomItem> items, HashSet<string> stockParts, bool withBends)
        {
            List<TubeRun> runs = new List<TubeRun>();
            List<KeyValuePair<BasePart, int>> parts = new List<KeyValuePair<BasePart, int>>();
            parts.Add(new KeyValuePair<BasePart, int>(display, 1));
            foreach (BomItem it in items.Values) if (it.Part != null && it.HasChildren) parts.Add(new KeyValuePair<BasePart, int>(it.Part, it.Qty));
            int id = 0;
            HashSet<string> loggedChars = new HashSet<string>();
            foreach (KeyValuePair<BasePart, int> kv in parts)
            {
                Part p = kv.Key as Part;
                if (p == null) continue;
                Stock[] stocks;
                try
                {
                    List<Stock> l = new List<Stock>();
                    foreach (Stock s in p.RouteManager.Stocks) l.Add(s);
                    stocks = l.ToArray();
                }
                catch { continue; }
                if (stocks.Length == 0) continue;
                double f = UnitFactor(p, display);
                int idx = -1;
                foreach (Stock s in stocks)
                {
                    idx++;
                    try
                    {
                        if (s.IsSpaceReservation()) continue;
                        TubeRun r = new TubeRun();
                        r.Id = ++id;
                        r.IndexInPart = idx;
                        r.PartPath = HealthCheck.SafePath(p);
                        r.RoutePart = p.Leaf;
                        r.Multiplier = kv.Value;
                        try { r.Diameter = s.Diameter * f; } catch { }
                        DescribeStock(s, r, f, loggedChars);
                        ResolveMaterial(r, p, display, items);
                        List<Curve> curves = new List<Curve>();
                        foreach (Curve c in s.GetSegments()) curves.Add(c);
                        foreach (Curve c in curves) r.Length += c.GetLength() * f;
                        try
                        {
                            Component sc = s.GetComponent();
                            BasePart sp = sc != null ? sc.Prototype as BasePart : null;
                            if (sp != null) stockParts.Add(HealthCheck.SafePath(sp));
                        }
                        catch { }
                        if (withBends)
                        {
                            string why;
                            if (!TubeGeometry.Analyse(curves, f, r, out why))
                            {
                                Log.Info("Tube T" + r.Id + " in " + p.Leaf + ": " + why + "; using NX's bend report");
                                r.Check = "path not made of lines and arcs only (" + why + ")";
                                NxBendReport(p, s, f, r);
                            }
                        }
                        runs.Add(r);
                    }
                    catch (Exception ex) { Log.Error("Reading a routed tube in " + p.Leaf + " failed", ex); }
                }
            }
            return runs;
        }

        public const string DefaultMaterialAttr = "TUBE_MATERIAL";

        /// Material of a tube: set on the tube itself (routing characteristic MATERIAL), else the TUBE_MATERIAL
        /// default of the assembly holding it, else of its parent assemblies up to the displayed one.
        internal static void ResolveMaterial(TubeRun r, BasePart routePart, BasePart display, Dictionary<string, BomItem> items)
        {
            if (r.Material.Length > 0) r.MaterialSource = "set on the tube";
            else
            {
                string displayPath = HealthCheck.SafePath(display);
                BasePart bp = routePart;
                string path = HealthCheck.SafePath(routePart);
                for (int guard = 0; bp != null && guard < 50; guard++)
                {
                    string m = LibraryAttributes.Get(bp, DefaultMaterialAttr);
                    if (m.Length > 0) { r.Material = m; r.MaterialSource = "default of " + bp.Leaf; break; }
                    if (string.Equals(path, displayPath, StringComparison.OrdinalIgnoreCase)) break;
                    string parent;
                    if (!ParentOf.TryGetValue(path, out parent)) parent = displayPath;
                    path = parent;
                    BomItem it;
                    bp = string.Equals(parent, displayPath, StringComparison.OrdinalIgnoreCase) ? display : (items.TryGetValue(parent, out it) ? it.Part : null);
                }
            }
            r.StockName = r.BaseName + (r.Material.Length > 0 ? ", " + r.Material : ", material not set");
            r.StockKey = r.StockName.ToUpperInvariant();
        }

        private static readonly System.Text.RegularExpressions.Regex TubeNameRx =
            new System.Text.RegularExpressions.Regex(@"\bTUBE_(\d+)_(\d+)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        /// The team's code: digits with the decimal point after the first digit. 05 = 0.5, 012 = 0.12, 1 = 1.0, 15 = 1.5
        internal static double CodeToInches(string digits)
        {
            if (string.IsNullOrEmpty(digits)) return 0;
            double v; string t = digits.Length == 1 ? digits : digits.Substring(0, 1) + "." + digits.Substring(1);
            return double.TryParse(t, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) ? v : 0;
        }

        internal static void DescribeStockPublic(Stock s, TubeRun r, HashSet<string> logged) { DescribeStock(s, r, 1.0, logged); }

        /// 0.5 -> "05", 0.12 -> "012", 0.25 -> "025", 1 -> "1", 1.5 -> "15" (the team's code: drop the decimal point).
        internal static string InchesToCode(double inches)
        {
            string t = Math.Round(inches, 4).ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
            return t.Replace(".", "");
        }

        /// Wall thickness from the tube body's cylindrical faces (outer radius - inner radius), in part units; 0 if solid/unknown.
        private static double WallFromBody(Stock s)
        {
            try
            {
                NXOpen.UF.UFSession uf = NXOpen.UF.UFSession.GetUFSession();
                List<double> radii = new List<double>();
                foreach (Body b in s.GetBodies())
                    foreach (Face fc in b.GetFaces())
                    {
                        if (fc.SolidFaceType != Face.FaceType.Cylindrical) continue;
                        int type, norm; double rad, radData;
                        double[] pt = new double[3], dir = new double[3], box = new double[6];
                        uf.Modl.AskFaceData(fc.Tag, out type, pt, dir, box, out rad, out radData, out norm);
                        bool seen = false;
                        foreach (double x in radii) if (Math.Abs(x - rad) < 1e-6) seen = true;
                        if (!seen) radii.Add(rad);
                    }
                if (radii.Count < 2) return 0;
                radii.Sort();
                return radii[radii.Count - 1] - radii[0];
            }
            catch (Exception ex) { Log.Info("Couldn't measure tube wall: " + ex.Message); return 0; }
        }

        /// Tube size and spec from the stock's routing characteristics (OD, wall, material, part number...).
        private static void DescribeStock(Stock s, TubeRun r, double f, HashSet<string> logged)
        {
            Dictionary<string, string> ch = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                CharacteristicList cl = s.GetCharacteristics();
                foreach (NXObject.AttributeType t in new[] { NXObject.AttributeType.String, NXObject.AttributeType.Real, NXObject.AttributeType.Integer })
                {
                    CharacteristicList.CharacteristicInformation[] infos = cl.GetCharacteristicTitlesByType(t);
                    if (infos == null) continue;
                    foreach (CharacteristicList.CharacteristicInformation ci in infos)
                    {
                        string v = "";
                        try
                        {
                            if (t == NXObject.AttributeType.String) v = cl.GetStringCharacteristic(ci.Name);
                            else if (t == NXObject.AttributeType.Real) v = cl.GetRealCharacteristic(ci.Name).ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
                            else v = cl.GetIntegerCharacteristic(ci.Name).ToString();
                        }
                        catch { }
                        if (!string.IsNullOrEmpty(v)) ch[ci.Name] = v;
                    }
                }
            }
            catch (Exception ex) { Log.Info("Stock characteristics not readable: " + ex.Message); }
            string sdName = "";
            try { StockData sd = s.GetStockData(); if (sd != null) sdName = sd.Name ?? ""; } catch { }
            List<string> nameCandidates = new List<string> { sdName };
            try { nameCandidates.Add(s.Name ?? ""); } catch { }
            try { Component sc = s.GetComponent(); if (sc != null) { nameCandidates.Add(sc.DisplayName ?? ""); nameCandidates.Add(sc.Name ?? ""); } } catch { }
            foreach (string v in ch.Values) nameCandidates.Add(v);
            string tubeName = "";
            System.Text.RegularExpressions.Match tm = null;
            foreach (string c in nameCandidates)
            {
                System.Text.RegularExpressions.Match m = TubeNameRx.Match(c ?? "");
                if (m.Success) { tubeName = m.Value.ToUpperInvariant(); tm = m; break; }
            }

            Func<string[], string> first = delegate (string[] keys) { foreach (string k in keys) { string v; if (ch.TryGetValue(k, out v) && v.Trim().Length > 0) return v.Trim(); } return ""; };
            string pn = first(new[] { "PART_NUMBER", "PART_NUM", "STOCK_ID", "PART_NAME", "MEMBER_NAME" });
            string mat = first(new[] { "MATERIAL", "MATL", "MAT" });
            string od = first(new[] { "OD", "OUTSIDE_DIAMETER", "OUTER_DIAMETER", "DIAMETER" });
            string wall = first(new[] { "WALL_THICKNESS", "WALL", "THICKNESS", "SCHEDULE" });
            double odv = r.Diameter;
            double d;
            if (od.Length > 0 && double.TryParse(od, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d) && odv <= 0) odv = d * f;
            if (wall.Length > 0 && double.TryParse(wall, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d)) { r.Wall = d * f; wall = ""; }
            if (tm != null)
            {
                // Sizes in the name are inches; convert if the assembly is metric (f already maps part -> display units).
                double inchToDisplay = f * (s.OwningPart is BasePart && ((BasePart)s.OwningPart).PartUnits == BasePart.Units.Millimeters ? 25.4 : 1.0);
                if (odv <= 0) odv = CodeToInches(tm.Groups[1].Value) * inchToDisplay;
                if (r.Wall <= 0) r.Wall = CodeToInches(tm.Groups[2].Value) * inchToDisplay;
            }
            // No name on the stock (NX keeps only the size): measure the wall from the tube's solid and build the
            // team's name from OD and wall, e.g. 0.5 OD x 0.12 wall -> TUBE_05_012.
            bool metric = s.OwningPart is BasePart && ((BasePart)s.OwningPart).PartUnits == BasePart.Units.Millimeters;
            double toInch = metric ? 1.0 / 25.4 : 1.0;
            if (r.Wall <= 0)
            {
                double w = WallFromBody(s);
                if (w > 0) r.Wall = w * f;
                if (w > 0 && tubeName.Length == 0 && odv > 0)
                    tubeName = "TUBE_" + InchesToCode(odv / f * toInch) + "_" + InchesToCode(w * toInch);
            }
            r.TubeName = tubeName;
            r.Material = mat;
            r.PartNumber = pn;
            r.Characteristics = ch;
            // Readable name: "Tube 0.5 OD x 0.035 wall, 316 SS (PN)"
            StringBuilder size = new StringBuilder(Fmt(odv) + " OD");
            if (r.Wall > 0) size.Append(" x " + Fmt(r.Wall) + " wall");
            else if (wall.Length > 0) size.Append(" " + wall);
            string label = tubeName.Length > 0 ? tubeName : (pn.Length > 0 ? pn : (sdName.Length > 0 && !sdName.Equals("Stock", StringComparison.OrdinalIgnoreCase) ? sdName : "Tube"));
            r.BaseName = label + " (" + size + ")";
            r.StockName = r.BaseName;
            r.StockKey = r.StockName.ToUpperInvariant();
            r.LookupNames = new List<string> { tubeName, pn, sdName, r.BaseName };
            if (logged.Add(r.StockKey))
            {
                List<string> l = new List<string>();
                foreach (KeyValuePair<string, string> kv in ch) l.Add(kv.Key + "=" + kv.Value);
                Log.Info("Tube stock '" + r.StockName + "' names: " + string.Join(" | ", nameCandidates.ToArray()) + "; characteristics: " + (l.Count > 0 ? string.Join("; ", l.ToArray()) : "(none)") + (sdName.Length > 0 ? "; stock data name=" + sdName : ""));
            }
        }

        private static string Fmt(double v) { return v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture); }

        /// Fallback when the path has splines etc.: NX's own bend report.
        private static void NxBendReport(Part p, Stock s, double f, TubeRun r)
        {
            try
            {
                BendReportManager bm = p.RouteManager.BendReportManager;
                BendReportManager.SegmentInformation[] info = bm.GetSegmentInformation(s);
                if (info == null || info.Length == 0) return;
                foreach (BendReportManager.SegmentInformation si in info)
                    r.Segments.Add(new double[] { si.IsStraight ? 1 : 0, si.Length * f, si.BendRadius * f, 0 });
                double total;
                BendReportManager.YbcReport[] ybc = bm.GenerateYbcReport(info, out total);
                foreach (BendReportManager.YbcReport y in ybc) r.Ybc.Add(new double[] { y.Y * f, y.B, y.C, y.Radius * f });
            }
            catch (Exception ex) { Log.Info("Bend report not available for a tube in " + p.Leaf + ": " + ex.Message); }
        }

        // ------------------------------------------------------------------ BOM command

        public static void Run(Session s)
        {
            BasePart display = s.Parts.BaseDisplay;
            if (display == null) { AddIn.Info("Bill of Materials", "Open an assembly first."); return; }
            Log.Info("BOM for " + display.Leaf);

            // Library folder may not be known yet: detect it from the parts in session.
            if (LibraryStore.Roots().Count == 0)
                foreach (BasePart bp in s.Parts) LibraryStore.DetectRootFrom(HealthCheck.SafePath(bp));

            ParentOf.Clear();
            Dictionary<string, BomItem> items = new Dictionary<string, BomItem>(StringComparer.OrdinalIgnoreCase);
            List<StructRow> structure = new List<StructRow>();
            HashSet<string> stockParts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // First pass to find assemblies (for routed stock), then collect tubes, then the real walk without stock parts.
            if (display.ComponentAssembly != null && display.ComponentAssembly.RootComponent != null)
                Walk(display.ComponentAssembly.RootComponent, 1, items, new List<StructRow>(), stockParts, false);
            List<TubeRun> tubes = CollectTubes(display, items, stockParts, false);
            items.Clear();
            if (display.ComponentAssembly != null && display.ComponentAssembly.RootComponent != null)
                Walk(display.ComponentAssembly.RootComponent, 1, items, structure, stockParts, true);
            if (items.Count == 0 && tubes.Count == 0) { AddIn.Info("Bill of Materials", display.Leaf + " has no components."); return; }

            bool inches = display.PartUnits == BasePart.Units.Inches;
            string unit = inches ? "in" : "mm";
            SystemsList systems = SystemsList.Load();
            Dictionary<string, Dictionary<string, LibraryEntry>> cache = new Dictionary<string, Dictionary<string, LibraryEntry>>(StringComparer.OrdinalIgnoreCase);

            List<BomItem> lib = new List<BomItem>(), custom = new List<BomItem>();
            Dictionary<string, LibraryEntry> libInfo = new Dictionary<string, LibraryEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (BomItem it in items.Values)
            {
                bool isLib = LibraryStore.IsLibraryPart(it.Path);
                LibraryEntry e = null;
                if (!isLib && !it.HasChildren)
                {
                    // A part that follows the library naming rules but lives elsewhere still counts as a library part.
                    LibraryEntry probe = new LibraryEntry(); probe.Category = "Fittings";
                    string prob;
                    if (LibraryRules.ParseName(it.Name, "Fittings", probe, out prob) && probe.Vendor.Length > 0)
                    {
                        isLib = true;
                        e = LibraryStore.Describe(it.Path, it.Part, cache);
                        e.Category = "(outside library folder)";
                    }
                }
                if (isLib)
                {
                    if (e == null) e = LibraryStore.Describe(it.Path, it.Part, cache);
                    if (e.Link.Length == 0) e.Link = LibraryRules.AutoLink(e);
                    libInfo[it.Path] = e;
                    lib.Add(it);
                }
                else custom.Add(it);
            }
            lib.Sort(delegate (BomItem a, BomItem b)
            {
                int c = string.Compare(libInfo[a.Path].Category, libInfo[b.Path].Category, StringComparison.OrdinalIgnoreCase);
                return c != 0 ? c : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });
            custom.Sort(delegate (BomItem a, BomItem b) { return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase); });

            // ---- Library sheet
            XSheet ls = new XSheet("Library parts");
            ls.Header("Category", "Part", "Description", "Vendor", "MPN", "Alt vendor", "Alt MPN", "Qty", "Unit price", "Line total",
                      "Link", "Material", "Ports / size", "Info from", "Folder");
            int missingPrice = 0;
            foreach (BomItem it in lib)
            {
                LibraryEntry e = libInfo[it.Path];
                int r = ls.Rows.Count + 1;
                double price = Num.Parse(e.Price);
                if (double.IsNaN(price)) missingPrice++;
                ls.Add(XCell.T(e.Category), XCell.T(it.Name), XCell.T(e.Description), XCell.T(e.Vendor), XCell.T(e.MPN),
                       XCell.T(e.AltVendor), XCell.T(e.AltMPN), XCell.N(it.Qty, 0),
                       double.IsNaN(price) ? XCell.T("") : XCell.N(price, 2),
                       XCell.F("IF(I" + r + "=\"\",\"\",H" + r + "*I" + r + ")", 2),
                       XCell.Link(e.Link, e.Link.Length > 0 ? "Open" : ""), XCell.T(LibraryRules.MaterialName(e.Material)),
                       XCell.T(e.PortsText.Length > 0 ? e.PortsText : e.Size), XCell.T(e.Source), XCell.T(System.IO.Path.GetDirectoryName(it.Path)));
            }
            int libLast = ls.Rows.Count;
            ls.Add(XCell.T(""), XCell.T("Total"), null, null, null, null, null,
                   XCell.F("SUM(H2:H" + libLast + ")", 4), null, XCell.F("SUM(J2:J" + libLast + ")", 5));
            ls.Widths = new double[] { 14, 44, 46, 16, 18, 14, 18, 6, 11, 11, 8, 16, 34, 12, 50 };
            ls.AutoFilter = lib.Count > 0;

            // ---- Custom sheet
            XSheet cs = new XSheet("Custom parts");
            cs.Header("Part name", "Kind", "Subsystem", "System", "Vehicle", "Qty", "Naming check", "File", "Folder");
            int badNames = 0;
            foreach (BomItem it in custom)
            {
                string pn, sub, sys, veh, kind;
                string problem = systems.CheckCustomName(it.Name, out pn, out sub, out sys, out veh, out kind);
                if (it.HasChildren && kind == "Part") { kind = "Assembly"; if (problem.Length == 0) problem = "assembly name should end in _ASSY"; }
                if (!it.HasChildren && kind == "Assembly" && problem.Length == 0) problem = "named _ASSY but has no components";
                if (problem.Length > 0) badNames++;
                cs.Add(XCell.T(pn), XCell.T(kind), XCell.T(sub), XCell.T(sys), XCell.T(veh), XCell.N(it.Qty, 0),
                       XCell.T(problem.Length == 0 ? "OK" : problem), XCell.T(it.Name + ".prt"), XCell.T(System.IO.Path.GetDirectoryName(it.Path)));
            }
            cs.Widths = new double[] { 34, 11, 18, 14, 12, 6, 50, 44, 50 };

            // ---- Tubing sheet (totals per stock)
            XSheet ts = new XSheet("Tubing");
            string bigUnit = inches ? "ft" : "m";
            double bigDiv = inches ? 12.0 : 1000.0;
            ts.Header("Stock", "Diameter (" + unit + ")", "Total length (" + unit + ")", "Total length (" + bigUnit + ")", "Tubes",
                      "Vendor", "MPN", "Price", "Price unit", "Cost", "Link");
            List<LibraryEntry> stockRows = new List<LibraryEntry>();
            foreach (string root in LibraryStore.Roots()) stockRows.AddRange(LibraryStore.ReadAll(LibraryStore.SheetPath(root, "Stock")));
            Dictionary<string, double[]> perStock = new Dictionary<string, double[]>(StringComparer.OrdinalIgnoreCase); // {length, count, diameter}
            List<string> stockOrder = new List<string>();
            Dictionary<string, TubeRun> sample = new Dictionary<string, TubeRun>(StringComparer.OrdinalIgnoreCase);
            foreach (TubeRun t in tubes)
            {
                double[] v;
                if (!perStock.TryGetValue(t.StockName, out v)) { v = new double[3]; perStock[t.StockName] = v; stockOrder.Add(t.StockName); sample[t.StockName] = t; }
                v[0] += t.Length * t.Multiplier; v[1] += t.Multiplier; v[2] = t.Diameter;
            }
            stockOrder.Sort(StringComparer.OrdinalIgnoreCase);
            foreach (string name in stockOrder)
            {
                double[] v = perStock[name];
                int r = ts.Rows.Count + 1;
                // Stock spreadsheet rows match by the stock's name (TUBE_05_012, part number...) and material;
                // a row with no material applies to every material.
                LibraryEntry se = null, anyMat = null;
                foreach (string ln in sample[name].LookupNames)
                {
                    if (string.IsNullOrEmpty(ln)) continue;
                    foreach (LibraryEntry e in stockRows)
                    {
                        if (!string.Equals(e.FileName, ln, StringComparison.OrdinalIgnoreCase)) continue;
                        if (string.Equals(e.Material, sample[name].Material, StringComparison.OrdinalIgnoreCase)) { se = e; break; }
                        if (e.Material.Length == 0 && anyMat == null) anyMat = e;
                    }
                    if (se != null) break;
                }
                if (se == null) se = anyMat;
                double price = se != null ? Num.Parse(se.Price) : double.NaN;
                string pu = se != null && se.PriceUnit.Length > 0 ? se.PriceUnit : "";
                // Cost formula depends on the price unit: per ft / per in / per m / per mm / each
                string cost = "\"\"";
                string pul = pu.ToLowerInvariant();
                if (!double.IsNaN(price))
                {
                    if (pul.Contains("ft") || pul.Contains("foot") || pul.Contains("feet")) cost = inches ? "C" + r + "/12*H" + r : "C" + r + "/304.8*H" + r;
                    else if (pul.Contains("in")) cost = inches ? "C" + r + "*H" + r : "C" + r + "/25.4*H" + r;
                    else if (pul.Contains("mm")) cost = inches ? "C" + r + "*25.4*H" + r : "C" + r + "*H" + r;
                    else if (pul.Contains("m")) cost = inches ? "C" + r + "*0.0254*H" + r : "C" + r + "/1000*H" + r;
                    else cost = "E" + r + "*H" + r;
                }
                ts.Add(XCell.T(name), XCell.N(Math.Round(v[2], 4), 6), XCell.N(Math.Round(v[0], 3), 6), XCell.N(Math.Round(v[0] / bigDiv, 3), 6),
                       XCell.N(v[1], 0), XCell.T(se != null ? se.Vendor : ""), XCell.T(se != null ? se.MPN : ""),
                       double.IsNaN(price) ? XCell.T("") : XCell.N(price, 2), XCell.T(pu), XCell.F(cost, 2),
                       XCell.Link(se != null ? se.Link : "", se != null && se.Link.Length > 0 ? "Open" : ""));
            }
            int tubeLast = ts.Rows.Count;
            ts.Add(XCell.T("Total"), null, null, null, XCell.F("SUM(E2:E" + tubeLast + ")", 4), null, null, null, null,
                   XCell.F("SUM(J2:J" + tubeLast + ")", 5));
            ts.Widths = new double[] { 30, 13, 18, 16, 8, 16, 18, 10, 11, 11, 8 };
            ts.AutoFilter = stockOrder.Count > 0;

            // ---- Structure sheet
            XSheet ss = new XSheet("Structure");
            ss.Header("Level", "Part", "Qty in parent", "Type", "File");
            foreach (StructRow sr in structure)
            {
                string type = libInfo.ContainsKey(sr.Path) ? "Library" : (items[sr.Path].HasChildren ? "Assembly" : "Custom");
                ss.Add(XCell.N(sr.Level, 0), XCell.T(new string(' ', (sr.Level - 1) * 4) + sr.Name), XCell.N(sr.QtyInParent, 0),
                       XCell.T(type), XCell.T(sr.Path));
            }
            ss.Widths = new double[] { 7, 60, 12, 10, 90 };
            ss.AutoFilter = false;

            // ---- Summary
            XSheet sum = new XSheet("Summary");
            sum.AutoFilter = false; sum.FreezeHeader = false;
            sum.Add(XCell.T("Bill of materials"), XCell.T(display.Leaf)); sum.Rows[0][0].Style = 4; sum.Rows[0][1].Style = 4;
            sum.Add(XCell.T("File"), XCell.T(HealthCheck.SafePath(display)));
            sum.Add(XCell.T("Created"), XCell.T(DateTime.Now.ToString("yyyy-MM-dd HH:mm") + " by " + (Config.MyKenestoName.Length > 0 ? Config.MyKenestoName : Environment.UserName)));
            sum.Add();
            sum.Add(XCell.T("Library parts (distinct)"), XCell.N(lib.Count, 0));
            sum.Add(XCell.T("Library parts (total qty)"), XCell.F("'Library parts'!H" + (libLast + 1), 0));
            sum.Add(XCell.T("Library parts cost"), XCell.F("'Library parts'!J" + (libLast + 1), 2));
            sum.Add(XCell.T("Library parts without a price"), XCell.N(missingPrice, 0));
            sum.Add(XCell.T("Custom parts and assemblies (distinct)"), XCell.N(custom.Count, 0));
            sum.Add(XCell.T("Custom names not following the convention"), XCell.N(badNames, 0));
            sum.Add(XCell.T("Tube stocks"), XCell.N(stockOrder.Count, 0));
            sum.Add(XCell.T("Tubing cost"), XCell.F("Tubing!J" + (tubeLast + 1), 2));
            sum.Add(XCell.T("Total cost (priced items)"), XCell.F("B7+B12", 5));
            sum.Add();
            sum.Add(XCell.T("Prices come from the library spreadsheets (Price column). Fill them in there to complete the totals."));
            if (systems.Empty) sum.Add(XCell.T("No vehicles/systems list found, so custom part names weren't checked. Use Kenesto > Vehicles & Systems."));
            sum.Widths = new double[] { 42, 80 };

            Save(new List<XSheet> { sum, ls, cs, ts, ss }, display.Leaf + " BOM " + DateTime.Now.ToString("yyyy-MM-dd"), "Bill of Materials");
        }

        // ------------------------------------------------------------------ tube cut list command

        public static void RunTubes(Session s)
        {
            BasePart display = s.Parts.BaseDisplay;
            if (display == null) { AddIn.Info("Tube Cut List", "Open an assembly first."); return; }
            ParentOf.Clear();
            Dictionary<string, BomItem> items = new Dictionary<string, BomItem>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> stockParts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (display.ComponentAssembly != null && display.ComponentAssembly.RootComponent != null)
                Walk(display.ComponentAssembly.RootComponent, 1, items, new List<StructRow>(), new HashSet<string>(), false);
            List<TubeRun> tubes = CollectTubes(display, items, stockParts, true);
            if (tubes.Count == 0) { AddIn.Info("Tube Cut List", "No routed tubes (NX Routing stock) found in " + display.Leaf + "."); return; }
            string unit = display.PartUnits == BasePart.Units.Inches ? "in" : "mm";

            XSheet cut = new XSheet("Cut list");
            cut.Header("Tube", "Route part", "Stock", "Diameter (" + unit + ")", "Cut length (" + unit + ")", "Bends", "Qty", "Total length (" + unit + ")", "Material", "Material from", "Check");
            XSheet bends = new XSheet("Bends (YBC)");
            bends.Header("Tube", "Step", "Feed Y (" + unit + ")", "Rotation B (deg)", "Bend C (deg)", "Radius (" + unit + ")");
            XSheet segs = new XSheet("Segments");
            segs.Header("Tube", "Segment", "Kind", "Length (" + unit + ")", "Bend radius (" + unit + ")", "Bend angle (deg)");
            foreach (TubeRun t in tubes)
            {
                int nb = 0;
                foreach (double[] sg in t.Segments) if (sg[0] == 0) nb++;
                int r = cut.Rows.Count + 1;
                cut.Add(XCell.T("T" + t.Id), XCell.T(t.RoutePart), XCell.T(t.BaseName), XCell.N(Math.Round(t.Diameter, 4), 6),
                        XCell.N(Math.Round(t.Length, 3), 6), XCell.N(nb, 0), XCell.N(t.Multiplier, 0), XCell.F("E" + r + "*G" + r, 6),
                        XCell.T(t.Material), XCell.T(t.MaterialSource),
                        XCell.T((t.Material.Length == 0 ? "material not set (Kenesto > Tube Materials)" + (t.Check.Length > 0 ? "; " : "") : "") + t.Check));
                for (int i = 0; i < t.Ybc.Count; i++)
                {
                    double[] y = t.Ybc[i];
                    bends.Add(XCell.T("T" + t.Id), XCell.N(i + 1, 0), XCell.N(Math.Round(y[0], 3), 6), XCell.N(Math.Round(y[1], 2), 6),
                              XCell.N(Math.Round(y[2], 2), 6), XCell.N(Math.Round(y[3], 3), 6));
                }
                for (int i = 0; i < t.Segments.Count; i++)
                {
                    double[] sg = t.Segments[i];
                    segs.Add(XCell.T("T" + t.Id), XCell.N(i + 1, 0), XCell.T(sg[0] == 1 ? "Straight" : "Bend"),
                             XCell.N(Math.Round(sg[1], 3), 6), sg[0] == 1 ? XCell.T("") : XCell.N(Math.Round(sg[2], 3), 6),
                             sg[0] == 1 || sg.Length < 4 || sg[3] == 0 ? XCell.T("") : XCell.N(Math.Round(sg[3], 2), 6));
                }
            }
            int last = cut.Rows.Count;
            cut.Add(XCell.T("Total"), null, null, null, null, null, XCell.F("SUM(G2:G" + last + ")", 4), XCell.F("SUM(H2:H" + last + ")", 4));
            cut.Widths = new double[] { 7, 34, 44, 14, 16, 7, 6, 18, 10, 30, 60 };
            bends.Widths = new double[] { 7, 6, 15, 16, 13, 13 };
            segs.Widths = new double[] { 7, 9, 10, 14, 18, 16 };
            bends.Add();
            bends.Add(XCell.T("Y = straight to feed before the bend, B = rotate the tube about its axis from the previous bend, C = bend angle. The last row of each tube is the final straight."));
            Save(new List<XSheet> { cut, bends, segs }, display.Leaf + " tube cut list " + DateTime.Now.ToString("yyyy-MM-dd"), "Tube Cut List");
        }

        // ------------------------------------------------------------------ saving

        internal static void Save(List<XSheet> sheets, string defaultName, string title)
        {
            string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Kenesto BOMs");
            string path = Notifier.Invoke(delegate
            {
                try { Directory.CreateDirectory(folder); } catch { }
                using (System.Windows.Forms.SaveFileDialog d = new System.Windows.Forms.SaveFileDialog())
                {
                    d.Title = "Save " + title;
                    d.Filter = "Excel workbook (*.xlsx)|*.xlsx";
                    d.InitialDirectory = folder;
                    d.FileName = Clean(defaultName) + ".xlsx";
                    return d.ShowDialog() == System.Windows.Forms.DialogResult.OK ? d.FileName : "";
                }
            });
            if (path.Length == 0) return;
            try
            {
                Xlsx.Save(path, sheets);
                Log.Info(title + " saved: " + path);
                try { Process.Start(path); } catch { AddIn.Info(title, "Saved:\n" + path); }
            }
            catch (IOException ex) { AddIn.Info(title, "Couldn't save the file (is it open in Excel?):\n" + ex.Message); }
        }

        private static string Clean(string s)
        {
            foreach (char c in Path.GetInvalidFileNameChars()) s = s.Replace(c, ' ');
            return s.Trim();
        }
    }
}
