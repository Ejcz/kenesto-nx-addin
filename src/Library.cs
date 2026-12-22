// Library.cs - library naming rules, library spreadsheets (one CSV per category), and the
// vehicles/systems list. Pure logic plus file access; no NX Open here except attribute helpers.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using NXOpen;

namespace KenestoNX
{
    /// One library part as described by its spreadsheet row / attributes / name.
    internal class LibraryEntry
    {
        public string FileName = "";      // without .prt (for Stock: the NX stock name)
        public string Category = "";
        public string Type = "";
        public string Material = "";
        public string[] Ports = new string[6] { "", "", "", "", "", "" };
        public string Size = "";
        public string Description = "";
        public string Vendor = "";        // full vendor name
        public string MPN = "";
        public string AltVendor = "";
        public string AltMPN = "";
        public string Link = "";
        public string Price = "";
        public string PriceUnit = "each";
        public string Mass = "";          // asserted mass (from the vendor's site)
        public string MassUnit = "lb";
        public string Notes = "";
        public string AddedBy = "";
        public string DateAdded = "";
        public string Source = "";        // where the data came from: spreadsheet / attributes / name

        public string PortsText
        {
            get
            {
                List<string> l = new List<string>();
                foreach (string p in Ports) if (!string.IsNullOrEmpty(p)) l.Add(p);
                return string.Join(", ", l.ToArray());
            }
        }

        public LibraryEntry Clone()
        {
            LibraryEntry e = (LibraryEntry)MemberwiseClone();
            e.Ports = (string[])Ports.Clone();
            return e;
        }
    }

    /// Codes the team added (vendors, types, materials, port types), kept in "Library Codes.xlsx" in the library
    /// folder so everyone's add-in knows them.
    internal static class SharedCodes
    {
        private static string _cachePath = "";
        private static DateTime _cacheStamp;
        private static List<string[]> _cache = new List<string[]>();
        private static readonly object _lock = new object();

        public static string PathFor()
        {
            List<string> roots = LibraryStore.Roots();
            return roots.Count > 0 ? Path.Combine(roots[0], "Library Codes.xlsx") : "";
        }

        /// {code, name} pairs for a list (by its settings key, e.g. LibraryVendors).
        public static List<string[]> For(string listKey)
        {
            List<string[]> result = new List<string[]>();
            try
            {
                string p = PathFor();
                if (p.Length == 0 || !File.Exists(p)) return result;
                lock (_lock)
                {
                    DateTime stamp = File.GetLastWriteTimeUtc(p);
                    if (p != _cachePath || stamp != _cacheStamp)
                    {
                        _cache = LibraryStore.ReadTable(p);
                        _cachePath = p; _cacheStamp = stamp;
                    }
                    for (int i = 1; i < _cache.Count; i++)
                    {
                        string[] r = _cache[i];
                        if (r.Length >= 3 && string.Equals(r[0].Trim(), listKey, StringComparison.OrdinalIgnoreCase) && r[1].Trim().Length > 0)
                            result.Add(new[] { r[1].Trim().ToUpperInvariant(), r[2].Trim().Length > 0 ? r[2].Trim() : r[1].Trim() });
                    }
                }
            }
            catch (Exception ex) { Log.Info("Library codes not readable: " + ex.Message); }
            return result;
        }

        /// Notifier thread.
        public static string Edit(string listKey, string code, string name, bool remove)
        {
            string p = PathFor();
            if (p.Length == 0) return "The library folder isn't known.";
            string err = LibraryStore.EditTable(p, delegate (List<string[]> rows)
            {
                if (rows.Count == 0) rows.Add(new[] { "List", "Code", "Name", "AddedBy", "DateAdded" });
                rows.RemoveAll(delegate (string[] r)
                {
                    return r != rows[0] && r.Length >= 2 && string.Equals(r[0].Trim(), listKey, StringComparison.OrdinalIgnoreCase)
                           && string.Equals(r[1].Trim(), code, StringComparison.OrdinalIgnoreCase);
                });
                if (!remove) rows.Add(new[] { listKey, code, name, Config.MyKenestoName.Length > 0 ? Config.MyKenestoName : Environment.UserName, DateTime.Now.ToString("yyyy-MM-dd") });
            });
            lock (_lock) { _cachePath = ""; }
            if (err == null) Log.Info((remove ? "Removed " : "Added ") + listKey + " code " + code + (remove ? "" : " = " + name) + " in " + p);
            return err;
        }
    }

    internal static class LibraryRules
    {
        public static readonly string[] Categories = { "Fittings", "Valves", "Components", "Screws", "Stock", "O-Rings" };

        /// Categories whose names follow MATERIAL_TYPE_PORTS_PARTnr.
        public static bool HasPortNaming(string category)
        {
            return category == "Fittings" || category == "Valves" || category == "Components";
        }

        /// Built-in codes plus any added in Settings as CODE:Name|CODE:Name.
        private static string[][] WithSettings(string[][] builtIn, string setting)
        {
            List<string[]> l = new List<string[]>(builtIn);
            foreach (string[] sc in SharedCodes.For(setting))
            {
                l.RemoveAll(delegate (string[] x) { return x[0] == sc[0]; });
                l.Add(sc);
            }
            foreach (string item in Config.Get(setting).Split('|'))
            {
                int c = item.IndexOf(':');
                if (c <= 0) continue;
                string code = item.Substring(0, c).Trim(), name = item.Substring(c + 1).Trim();
                l.RemoveAll(delegate (string[] x) { return x[0] == code; });
                l.Add(new[] { code, name });
            }
            return l.ToArray();
        }

        private static readonly string[][] BuiltInMaterials = {
            new[] { "SS", "Stainless steel" }, new[] { "CS", "Carbon steel" }, new[] { "AL", "Aluminum" } };
        public static string[][] Materials { get { return WithSettings(BuiltInMaterials, "LibraryMaterials"); } }

        public static string[][] Types { get { return WithSettings(BuiltInTypes, "LibraryTypes"); } }
        private static readonly string[][] BuiltInTypes = {
            new[] { "TEE", "Tee" }, new[] { "AD", "Adapter" }, new[] { "RD", "Reducer" }, new[] { "NT", "Nut" },
            new[] { "SL", "Nut sleeve" }, new[] { "SW", "Swivel" }, new[] { "CR", "Cross" }, new[] { "EL90", "Elbow 90" },
            new[] { "EL45", "Elbow 45" }, new[] { "MAN", "Manifold" }, new[] { "PL", "Plug" },
            new[] { "PT", "Pressure transducer" }, new[] { "PG", "Pressure gauge" }, new[] { "BV", "Ball valve" } };

        /// Types that don't take a material code.
        public static readonly string[] NoMaterialTypes = { "PT", "PG" };

        private static readonly string[][] BuiltInPortTypes = {
            new[] { "JIC", "JIC 37 deg flare" }, new[] { "ORB", "O-ring boss" }, new[] { "NPT", "NPT" }, new[] { "AN", "AN" },
            new[] { "BSPP", "BSPP" }, new[] { "BSPT", "BSPT" }, new[] { "SAE", "SAE" }, new[] { "UNF", "UNF" } };
        public static string[][] PortTypeList { get { return WithSettings(BuiltInPortTypes, "LibraryPortTypes"); } }
        public static string[] PortTypes
        {
            get { List<string> l = new List<string>(); foreach (string[] p in PortTypeList) l.Add(p[0]); return l.ToArray(); }
        }

        /// Settings key for a list the team can extend from the Add to Library dialog.
        public static string SettingFor(string kind)
        {
            switch (kind) { case "Vendor": return "LibraryVendors"; case "Type": return "LibraryTypes"; case "Material": return "LibraryMaterials"; default: return "LibraryPortTypes"; }
        }

        /// Adds (or renames) CODE:Name in a list: in the team's "Library Codes.xlsx" in the library folder (so everyone
        /// gets it), or in this computer's settings when the library folder isn't known. Notifier thread. Returns a problem or "".
        public static string AddCustom(string kind, string code, string name)
        {
            code = (code ?? "").Trim().ToUpperInvariant(); name = (name ?? "").Trim();
            if (code.Length == 0) return "Enter a code.";
            if (!System.Text.RegularExpressions.Regex.IsMatch(code, "^[A-Z0-9]{1,8}$")) return "Codes are letters and digits only (no spaces, _ or -), up to 8 characters.";
            if (name.Length == 0) name = code;
            if (name.IndexOfAny(new[] { '|', ':' }) >= 0) return "The name can't contain | or :.";
            string key = SettingFor(kind);
            if (SharedCodes.PathFor().Length > 0) return SharedCodes.Edit(key, code, name, false) ?? "";
            List<string> items = new List<string>();
            foreach (string it in Config.Get(key).Split('|'))
                if (it.Trim().Length > 0 && !it.Trim().StartsWith(code + ":", StringComparison.OrdinalIgnoreCase)) items.Add(it.Trim());
            items.Add(code + ":" + name);
            Config.Set(key, string.Join("|", items.ToArray()));
            return "";
        }

        /// Removes an added code (built-in codes stay). Notifier thread. Returns a problem or "".
        public static string RemoveCustom(string kind, string code)
        {
            code = (code ?? "").Trim().ToUpperInvariant();
            string key = SettingFor(kind);
            bool shared = false;
            foreach (string[] sc in SharedCodes.For(key)) if (sc[0] == code) shared = true;
            if (shared) return SharedCodes.Edit(key, code, "", true) ?? "";
            List<string> items = new List<string>();
            bool found = false;
            foreach (string it in Config.Get(key).Split('|'))
            {
                if (it.Trim().Length == 0) continue;
                if (it.Trim().StartsWith(code + ":", StringComparison.OrdinalIgnoreCase)) { found = true; continue; }
                items.Add(it.Trim());
            }
            if (!found) return code + " wasn't added by the team (built-in codes can't be removed).";
            Config.Set(key, string.Join("|", items.ToArray()));
            return "";
        }

        private static readonly string[][] BuiltInVendors = {
            new[] { "MC", "McMaster-Carr" }, new[] { "BR", "Brennan" }, new[] { "TI", "Titan Fittings" }, new[] { "RA", "Racetronix" }, new[] { "TD", "Transducers Direct" } };
        public static string[][] Vendors { get { return WithSettings(BuiltInVendors, "LibraryVendors"); } }

        public static string VendorName(string code)
        {
            foreach (string[] v in Vendors) if (string.Equals(v[0], code, StringComparison.OrdinalIgnoreCase)) return v[1];
            return code;
        }

        public static string VendorCode(string nameOrCode)
        {
            foreach (string[] v in Vendors)
                if (string.Equals(v[0], nameOrCode, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(v[1], nameOrCode, StringComparison.OrdinalIgnoreCase)) return v[0];
            return "";
        }

        public static string MaterialName(string code)
        {
            foreach (string[] m in Materials) if (m[0] == code) return m[1];
            return code;
        }

        public static string TypeName(string code)
        {
            string c = TypeBase(code);
            string suffix = c.Length < code.Length ? code.Substring(c.Length + 1) : "";
            foreach (string[] t in Types)
                if (t[0] == c) return t[1] + (suffix.Length == 0 ? "" : c == "MAN" ? " (" + suffix + " outlets)" : " -" + suffix);
            return code;
        }

        private static readonly Regex PortRx = new Regex(@"^([A-Za-z]+?)(m|f)-(\d+)$");

        public static bool IsPort(string s) { return PortRx.IsMatch(s ?? ""); }

        /// "JICm-12" -> "JIC male 3/4 in"
        public static string DescribePort(string p)
        {
            Match m = PortRx.Match(p ?? "");
            if (!m.Success) return p;
            int dash = int.Parse(m.Groups[3].Value);
            return m.Groups[1].Value.ToUpperInvariant() + (m.Groups[2].Value == "m" ? " male " : " female ") + DashToInch(dash) + " (-" + dash + ")";
        }

        public static string DashToInch(int dash)
        {
            if (dash <= 0) return "";
            int whole = dash / 16, num = dash % 16, den = 16;
            while (num > 0 && num % 2 == 0) { num /= 2; den /= 2; }
            string frac = num > 0 ? num + "/" + den : "";
            if (whole > 0) return whole + (frac.Length > 0 ? "-" + frac : "") + " in";
            return frac + " in";
        }

        // ------------------------------------------------------------------ names

        /// Builds the library file name (without .prt) from the fields, following the team rules.
        public static string BuildName(LibraryEntry e, out string problem)
        {
            problem = "";
            if (!HasPortNaming(e.Category))
            {
                // Free-form categories: the name is typed by the user (kept in FileName).
                if (e.FileName.Trim().Length == 0) problem = "Type a name for this part.";
                return e.FileName.Trim();
            }
            List<string> parts = new List<string>();
            bool needsMaterial = Array.IndexOf(NoMaterialTypes, TypeBase(e.Type)) < 0;
            if (needsMaterial)
            {
                if (e.Material.Length == 0) { problem = "Choose a material."; }
                else parts.Add(e.Material);
            }
            if (e.Type.Length == 0) problem = problem.Length > 0 ? problem : "Choose a type.";
            else parts.Add(e.Type);
            int ports = 0;
            foreach (string p in e.Ports)
            {
                if (string.IsNullOrEmpty(p)) continue;
                if (!IsPort(p)) { problem = "Port \"" + p + "\" should look like JICm-8."; continue; }
                parts.Add(p); ports++;
            }
            string tb = TypeBase(e.Type);
            if (ports == 0 && tb != "PL" && tb != "NT" && tb != "SL") problem = problem.Length > 0 ? problem : "Add at least one port.";
            string code = VendorCode(e.Vendor);
            if (code.Length == 0 || e.MPN.Trim().Length == 0) problem = problem.Length > 0 ? problem : "Choose a vendor and enter its part number.";
            else parts.Add(code + e.MPN.Trim().Replace(" ", ""));
            return string.Join("_", parts.ToArray());
        }

        /// Reads the fields back out of a library file name. Returns false if it doesn't follow the rules.
        public static bool ParseName(string fileName, string category, LibraryEntry e, out string problem)
        {
            problem = "";
            string name = Path.GetFileNameWithoutExtension(fileName);
            e.FileName = name;
            if (!HasPortNaming(category)) return true;
            string[] tok = name.Split('_');
            int i = 0;
            if (i < tok.Length && IsMaterial(tok[i])) { e.Material = tok[i]; i++; }
            if (i < tok.Length && IsType(tok[i])) { e.Type = tok[i]; i++; }
            else { problem = "type code missing or unknown"; }
            int p = 0;
            while (i < tok.Length - 1 && p < 6)
            {
                // Older names joined ports with "x" (JICm-8xNPTm-6); accept them when reading.
                foreach (string piece in tok[i].Split('x'))
                {
                    if (IsPort(piece) && p < 6) e.Ports[p++] = piece;
                    else if (piece.Length > 0) problem = problem.Length > 0 ? problem : "\"" + tok[i] + "\" isn't a port like JICm-8";
                }
                if (tok[i].Contains("x")) problem = problem.Length > 0 ? problem : "ports joined with x (old style); new style separates them with _";
                i++;
            }
            if (i < tok.Length)
            {
                string last = string.Join("_", tok, i, tok.Length - i);
                string code = last.Length >= 2 ? last.Substring(0, 2).ToUpperInvariant() : "";
                if (VendorName(code) != code) { e.Vendor = VendorName(code); e.MPN = last.Substring(2); }
                else { e.MPN = last; problem = problem.Length > 0 ? problem : "part number doesn't start with a known supplier code (MC, BR, TI, RA, TD)"; }
            }
            else problem = problem.Length > 0 ? problem : "supplier part number missing";
            if (e.Type.Length > 0 && Array.IndexOf(NoMaterialTypes, TypeBase(e.Type)) < 0 && e.Material.Length == 0)
                problem = problem.Length > 0 ? problem : "material code missing";
            return problem.Length == 0;
        }

        public static bool IsMaterial(string s) { foreach (string[] m in Materials) if (m[0] == s) return true; return false; }

        /// "TEE", or a type with a number after a dash: "MAN-4" (outlets), "SL-12" (size).
        public static bool IsType(string s)
        {
            string b = TypeBase(s);
            if (b == "MAN" && b == s) return false;   // manifold needs its outlet count
            foreach (string[] t in Types) if (t[0] == b) return true;
            return false;
        }

        public static string TypeBase(string s)
        {
            int d = s.IndexOf('-');
            if (d > 0 && d < s.Length - 1)
            {
                int n;
                if (int.TryParse(s.Substring(d + 1), out n)) return s.Substring(0, d);
            }
            return s;
        }

        public static string AutoDescription(LibraryEntry e)
        {
            if (!HasPortNaming(e.Category)) return e.Description;
            StringBuilder sb = new StringBuilder();
            if (e.Material.Length > 0) sb.Append(MaterialName(e.Material)).Append(' ');
            sb.Append(TypeName(e.Type).ToLowerInvariant());
            List<string> ports = new List<string>();
            foreach (string p in e.Ports) if (!string.IsNullOrEmpty(p)) ports.Add(DescribePort(p));
            if (ports.Count > 0) sb.Append(", ").Append(string.Join(" x ", ports.ToArray()));
            string s = sb.ToString();
            return s.Length > 0 ? char.ToUpperInvariant(s[0]) + s.Substring(1) : s;
        }

        public static string AutoLink(LibraryEntry e)
        {
            if (VendorCode(e.Vendor) == "MC" && e.MPN.Length > 0) return "https://www.mcmaster.com/" + e.MPN + "/";
            // Brennan: https://brennaninc.com/2403-lh-02-02-ss/  (part number in lower case)
            if (VendorCode(e.Vendor) == "BR" && e.MPN.Length > 0) return "https://brennaninc.com/" + e.MPN.Trim().ToLowerInvariant().Replace(" ", "-") + "/";
            return "";
        }

        /// Brennan "2403-02-02-SS" <-> Titan "SS-2403-02-02" (suggestion only; the user can edit it).
        public static string SuggestTitanFromBrennan(string brennanMpn)
        {
            string m = brennanMpn.Trim();
            foreach (string mat in new[] { "SS", "CS", "AL" })
                if (m.EndsWith("-" + mat)) return mat + "-" + m.Substring(0, m.Length - mat.Length - 1);
            return m;
        }
    }

    // ---------------------------------------------------------------------- library folders and sheets

    internal static class LibraryStore
    {
        public static readonly string[] Columns = {
            "FileName", "Category", "Type", "Material", "Port1", "Port2", "Port3", "Port4", "Port5", "Port6", "Size", "Description",
            "Vendor", "MPN", "AltVendor", "AltMPN", "Link", "Price", "PriceUnit", "Notes", "AddedBy", "DateAdded", "Mass", "MassUnit" };

        /// Library root folders (the setting, else detected from parts in session).
        public static List<string> Roots()
        {
            List<string> roots = new List<string>();
            foreach (string r in Config.Get("LibraryRoots").Split('|')) if (r.Trim().Length > 0) roots.Add(r.Trim().TrimEnd('\\'));
            return roots;
        }

        /// Remembers a library root found from a part path like ...\LRI Libraries\Fittings\x.prt
        public static void DetectRootFrom(string path)
        {
            if (Roots().Count > 0 || string.IsNullOrEmpty(path)) return;
            int i = path.IndexOf("\\LRI Libraries\\", StringComparison.OrdinalIgnoreCase);
            if (i < 0) return;
            string root = path.Substring(0, i + "\\LRI Libraries".Length);
            Config.Set("LibraryRoots", root);
            Log.Info("Library folder detected: " + root);
        }

        public static string RootOf(string path)
        {
            foreach (string r in Roots())
                if (path.StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase)) return r;
            return null;
        }

        public static bool IsLibraryPart(string path) { return RootOf(path) != null; }

        /// Category from the first folder below the library root (Valves\AVCO Library -> Valves).
        public static string CategoryOf(string path)
        {
            string r = RootOf(path);
            if (r == null) return "";
            string rest = path.Substring(r.Length + 1);
            int s = rest.IndexOf('\\');
            string first = s > 0 ? rest.Substring(0, s) : "";
            foreach (string c in LibraryRules.Categories)
                if (string.Equals(c, first, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(c.Replace("-", ""), first.Replace("-", "").Replace(" ", ""), StringComparison.OrdinalIgnoreCase)) return c;
            return first.Length > 0 ? first : "Other";
        }

        public static string CategoryFolder(string root, string category) { return Path.Combine(root, category); }

        public static string SheetPath(string root, string category)
        {
            return Path.Combine(CategoryFolder(root, category), category + " Library.xlsx");
        }

        /// The sheet as rows: the .xlsx if there is one, else the older .csv next to it (1.5.0 wrote CSV).
        public static List<string[]> ReadTable(string sheet)
        {
            if (File.Exists(sheet)) return Xlsx.ReadFirstSheet(sheet);
            string csv = Path.ChangeExtension(sheet, ".csv");
            if (File.Exists(csv)) return Csv.Read(csv);
            return new List<string[]>();
        }

        /// Writes the sheet as .xlsx with every cell as text (so Excel can't turn part numbers into dates),
        /// prices as numbers, bold header, frozen first row and filters.
        public static void WriteTable(string sheet, List<string[]> rows)
        {
            XSheet x = new XSheet(Path.GetFileNameWithoutExtension(sheet));
            int priceCol = -1;
            List<double> widths = new List<double>();
            if (rows.Count > 0)
            {
                x.Header(rows[0]);
                for (int i = 0; i < rows[0].Length; i++)
                {
                    string h = rows[0][i];
                    if (h == "Price") priceCol = i;
                    widths.Add(h == "FileName" ? 52 : h == "Description" ? 50 : h == "Link" ? 40 : h.StartsWith("Port") ? 10 :
                               h == "Notes" ? 30 : h == "Vendor" || h == "AltVendor" ? 16 : h == "MPN" || h == "AltMPN" ? 20 : 12);
                }
            }
            for (int r = 1; r < rows.Count; r++)
            {
                List<XCell> cells = new List<XCell>();
                for (int i = 0; i < rows[r].Length; i++)
                {
                    string v = rows[r][i] ?? "";
                    double d = i == priceCol ? Num.Parse(v) : double.NaN;
                    XCell c = !double.IsNaN(d) ? XCell.N(d, 2) : XCell.T(v);
                    if (double.IsNaN(d)) c.Style = 7;   // text format: Excel won't turn 2403-02-02 into a date
                    cells.Add(c);
                }
                x.Add(cells.ToArray());
            }
            x.Widths = widths.ToArray();
            x.ColStyles = new int[widths.Count];
            for (int i = 0; i < widths.Count; i++) x.ColStyles[i] = i == priceCol ? 2 : 7;
            x.AutoFilter = rows.Count > 1;
            Xlsx.Save(sheet, new List<XSheet> { x });
        }

        private static readonly System.Text.RegularExpressions.Regex DateLike =
            new System.Text.RegularExpressions.Regex(@"^(\d{1,4}[/.]\d{1,2}[/.]\d{1,4}|\d{4}-\d{2}-\d{2}[ T]\d|\d{1,2}-(jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec)\b|(jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec)-\d{2,4}$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        private static bool LooksLikeDate(string v)
        {
            v = (v ?? "").Trim();
            if (v.Length == 0) return false;
            if (DateLike.IsMatch(v)) return true;
            double d;   // a bare date serial number (e.g. 145730) where a part number with dashes belongs
            return double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d) && d > 1000 && d < 2958466 && v.IndexOf('-') < 0;
        }

        /// Part numbers that Excel turned into dates are put back from the file name (which holds the real
        /// part number); a Titan alternate is rebuilt from the Brennan number. Returns true if anything changed.
        public static bool RepairDates(LibraryEntry e)
        {
            bool changed = false;
            if (LibraryRules.HasPortNaming(e.Category.Length > 0 ? e.Category : "Fittings"))
            {
                LibraryEntry fromName = new LibraryEntry();
                string prob;
                LibraryRules.ParseName(e.FileName, "Fittings", fromName, out prob);
                if (fromName.MPN.Length > 0 && e.MPN != fromName.MPN && LooksLikeDate(e.MPN) && !LooksLikeDate(fromName.MPN))
                {
                    if (e.Vendor.Length == 0 || LibraryRules.VendorCode(e.Vendor) == LibraryRules.VendorCode(fromName.Vendor))
                    { e.MPN = fromName.MPN; if (e.Vendor.Length == 0) e.Vendor = fromName.Vendor; changed = true; }
                }
                for (int i = 0; i < 6; i++)
                    if (LooksLikeDate(e.Ports[i]) && fromName.Ports[i].Length > 0 && e.Ports[i] != fromName.Ports[i]) { e.Ports[i] = fromName.Ports[i]; changed = true; }
            }
            if (LooksLikeDate(e.AltMPN) && LibraryRules.VendorCode(e.AltVendor) == "TI" && LibraryRules.VendorCode(e.Vendor) == "BR" && e.MPN.Length > 0 && !LooksLikeDate(e.MPN))
            { e.AltMPN = LibraryRules.SuggestTitanFromBrennan(e.MPN); changed = true; }
            return changed;
        }

        // ------------------------------------------------------------------ CSV

        public static Dictionary<string, LibraryEntry> Read(string sheet)
        {
            Dictionary<string, LibraryEntry> map = new Dictionary<string, LibraryEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (LibraryEntry e in ReadAll(sheet)) map[e.FileName] = e;
            return map;
        }

        /// Every row (the Stock sheet can list the same tube once per material).
        public static List<LibraryEntry> ReadAll(string sheet)
        {
            List<LibraryEntry> list = new List<LibraryEntry>();
            List<string[]> rows = ReadTable(sheet);
            if (rows.Count == 0) return list;
            string[] head = rows[0];
            Dictionary<string, int> col = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < head.Length; i++) col[head[i].Trim()] = i;
            for (int r = 1; r < rows.Count; r++)
            {
                string[] v = rows[r];
                Func<string, string> g = delegate (string name) { int i; return col.TryGetValue(name, out i) && i < v.Length ? v[i].Trim() : ""; };
                LibraryEntry e = new LibraryEntry();
                e.FileName = Path.GetFileNameWithoutExtension(g("FileName"));
                if (e.FileName.Length == 0) continue;
                e.Category = g("Category"); e.Type = g("Type"); e.Material = g("Material");
                e.Ports = new[] { g("Port1"), g("Port2"), g("Port3"), g("Port4"), g("Port5"), g("Port6") };
                e.Size = g("Size"); e.Description = g("Description"); e.Vendor = g("Vendor"); e.MPN = g("MPN");
                e.AltVendor = g("AltVendor"); e.AltMPN = g("AltMPN"); e.Link = g("Link"); e.Price = g("Price");
                e.PriceUnit = g("PriceUnit"); e.Notes = g("Notes"); e.AddedBy = g("AddedBy"); e.DateAdded = g("DateAdded");
                e.Mass = g("Mass"); string mu = g("MassUnit"); if (mu.Length > 0) e.MassUnit = mu;
                e.Source = "spreadsheet";
                RepairDates(e);
                list.Add(e);
            }
            return list;
        }

        public static string[] ToRow(LibraryEntry e)
        {
            return new[] { e.FileName, e.Category, e.Type, e.Material, e.Ports[0], e.Ports[1], e.Ports[2], e.Ports[3], e.Ports[4], e.Ports[5], e.Size,
                           e.Description, e.Vendor, e.MPN, e.AltVendor, e.AltMPN, e.Link, e.Price, e.PriceUnit, e.Notes, e.AddedBy, e.DateAdded, e.Mass, e.MassUnit };
        }

        /// The entry as a row laid out like the sheet's header (sheets made by older versions, or with extra
        /// columns the team added). Values of columns the add-in doesn't know are kept from the old row.
        private static string[] RowFor(string[] header, LibraryEntry e, string[] old)
        {
            string[] known = ToRow(e);
            string[] row = new string[header.Length];
            for (int i = 0; i < header.Length; i++)
            {
                int k = Array.IndexOf(Columns, header[i].Trim());
                row[i] = k >= 0 ? known[k] : (old != null && i < old.Length ? old[i] : "");
            }
            return row;
        }

        private static void EnsureColumns(List<string[]> rows)
        {
            List<string> h = new List<string>(rows[0]);
            bool changed = false;
            foreach (string c in Columns) if (!h.Exists(delegate (string x) { return string.Equals(x.Trim(), c, StringComparison.OrdinalIgnoreCase); })) { h.Add(c); changed = true; }
            if (changed) rows[0] = h.ToArray();
        }

        /// Adds or replaces rows (by FileName) in a category sheet, checking it out of Kenesto first if needed.
        /// Runs on the Notifier thread. Returns null on success, else a message.
        /// Read-modify-write of any team spreadsheet on Kenesto Drive (checks it out and back in). Notifier thread.
        public static string EditTable(string sheet, Action<List<string[]>> change)
        {
            string err = BeginEdit(sheet);
            if (err != null) return err;
            bool checkedOutByUs = _lastCheckedOutByUs;
            bool isNew = !File.Exists(sheet);
            try
            {
                List<string[]> rows = ReadTable(sheet);
                change(rows);
                WriteTable(sheet, rows);
            }
            catch (IOException ex) { return "Couldn't write " + Path.GetFileName(sheet) + " (is it open in Excel?): " + ex.Message; }
            finally { EndEdit(sheet, checkedOutByUs); }
            if (isNew && File.Exists(sheet)) CheckInNew(sheet);
            return null;
        }

        public static string Upsert(string sheet, List<LibraryEntry> entries, bool overwriteExisting)
        {
            string err = BeginEdit(sheet);
            if (err != null) return err;
            bool checkedOutByUs = _lastCheckedOutByUs;
            bool isNew = !File.Exists(sheet);
            try
            {
                List<string[]> rows = ReadTable(sheet);
                if (rows.Count == 0) rows.Add(Columns);
                EnsureColumns(rows);
                RepairRows(rows);
                Dictionary<string, int> index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                int matCol = Array.FindIndex(rows[0], delegate (string h) { return string.Equals(h.Trim(), "Material", StringComparison.OrdinalIgnoreCase); });
                bool byMaterial = sheet.EndsWith("Stock Library.xlsx", StringComparison.OrdinalIgnoreCase);
                Func<string, string, string> key = delegate (string name, string mat) { return byMaterial ? name + "|" + mat : name; };
                for (int r = 1; r < rows.Count; r++)
                    if (rows[r].Length > 0) index[key(Path.GetFileNameWithoutExtension(rows[r][0]), matCol >= 0 && matCol < rows[r].Length ? rows[r][matCol] : "")] = r;
                foreach (LibraryEntry e in entries)
                {
                    int r;
                    if (index.TryGetValue(key(e.FileName, e.Material), out r)) { if (overwriteExisting) rows[r] = RowFor(rows[0], e, rows[r]); }
                    else { rows.Add(RowFor(rows[0], e, null)); index[key(e.FileName, e.Material)] = rows.Count - 1; }
                }
                Directory.CreateDirectory(Path.GetDirectoryName(sheet));
                WriteTable(sheet, rows);
                Log.Info("Library sheet updated: " + sheet + " (" + entries.Count + " row(s))");
            }
            catch (IOException ex) { return "Couldn't write " + Path.GetFileName(sheet) + " (is it open in Excel?): " + ex.Message; }
            finally { EndEdit(sheet, checkedOutByUs); }
            if (isNew && File.Exists(sheet)) CheckInNew(sheet);
            return null;
        }

        /// Fixes date-mangled part numbers in raw rows (keeps any extra columns the team added).
        private static void RepairRows(List<string[]> rows)
        {
            if (rows.Count < 2) return;
            Dictionary<string, int> col = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < rows[0].Length; i++) col[rows[0][i].Trim()] = i;
            Func<string[], string, string> g = delegate (string[] v, string n) { int i; return col.TryGetValue(n, out i) && i < v.Length ? v[i] : ""; };
            int fixedRows = 0;
            for (int r = 1; r < rows.Count; r++)
            {
                string[] v = rows[r];
                LibraryEntry e = new LibraryEntry();
                e.FileName = Path.GetFileNameWithoutExtension(g(v, "FileName"));
                if (e.FileName.Length == 0) continue;
                e.Category = g(v, "Category"); e.Vendor = g(v, "Vendor"); e.MPN = g(v, "MPN"); e.AltVendor = g(v, "AltVendor"); e.AltMPN = g(v, "AltMPN");
                for (int p = 0; p < 6; p++) e.Ports[p] = g(v, "Port" + (p + 1));
                if (!RepairDates(e)) continue;
                fixedRows++;
                Action<string, string> set = delegate (string n, string val)
                {
                    int i; if (!col.TryGetValue(n, out i)) return;
                    if (i >= v.Length) { Array.Resize(ref v, i + 1); for (int k = 0; k < v.Length; k++) if (v[k] == null) v[k] = ""; }
                    v[i] = val;
                };
                set("MPN", e.MPN); set("Vendor", e.Vendor); set("AltMPN", e.AltMPN);
                for (int p = 0; p < 6; p++) set("Port" + (p + 1), e.Ports[p]);
                rows[r] = v;
            }
            if (fixedRows > 0) Log.Info("Library sheet: restored " + fixedRows + " part number(s) that Excel had turned into dates");
        }

        /// A file the add-in just created on Kenesto Drive: check it in so the team gets it.
        /// Waits for Drive to notice the file first. If it can't, the file goes on the My Check-Outs list.
        /// Runs on the Notifier thread. Returns null on success, else a message.
        public static string CheckInNew(string path)
        {
            if (!Drive.IsOnKenestoDrive(path)) return null;
            DateTime end = DateTime.Now.AddSeconds(Math.Max(15, Config.ConfirmSeconds));
            string err = "Kenesto Drive didn't offer Check In for the new file";
            while (DateTime.Now < end)
            {
                System.Threading.Thread.Sleep(1500);
                List<string> items;
                try { items = Drive.KenestoMenuItems(path, IntPtr.Zero); } catch { continue; }
                bool offered = false;
                foreach (string i in items) if (ShellMenu.Normalize(i).Contains("checkin")) offered = true;
                if (!offered) continue;
                if (Drive.InvokeKenestoItem(path, IntPtr.Zero, out err, "Check In") != null)
                {
                    Log.Info("Checked in new file " + path);
                    return null;
                }
            }
            CheckoutLog.Add(path);
            Log.Warn("Couldn't check in new file " + path + ": " + err);
            return "Couldn't check in " + Path.GetFileName(path) + " automatically (" + err + "). Check it in from Explorer; it's on your My Check-Outs list.";
        }

        private static bool _lastCheckedOutByUs;

        /// Makes an existing Kenesto sheet writable by checking it out (no-op for new files).
        private static string BeginEdit(string sheet)
        {
            _lastCheckedOutByUs = false;
            if (!File.Exists(sheet) || !Drive.IsOnKenestoDrive(sheet)) return null;
            DriveStatus st = Drive.GetStatus(sheet);
            if (st.CheckedOutByMe) return null;
            if (st.CheckedOutByOther) return Path.GetFileName(sheet) + " is checked out by " + st.CheckedOutBy + ", so it can't be updated now.";
            string e;
            if (Drive.InvokeKenestoItem(sheet, IntPtr.Zero, out e, "Check Out") == null) return "Couldn't check out " + Path.GetFileName(sheet) + ": " + e;
            DateTime end = DateTime.Now.AddSeconds(Config.ConfirmSeconds);
            while (!Drive.GetStatus(sheet).IsCheckedOut && DateTime.Now < end) System.Threading.Thread.Sleep(500);
            _lastCheckedOutByUs = true;
            return null;
        }

        private static void EndEdit(string sheet, bool checkedOutByUs)
        {
            if (!checkedOutByUs) return;
            System.Threading.Thread.Sleep(1500); // give Drive a moment to pick up the save
            string e;
            if (Drive.InvokeKenestoItem(sheet, IntPtr.Zero, out e, "Check In") == null) Log.Warn("Couldn't check in " + sheet + ": " + e);
        }

        /// Looks a part up: spreadsheet row first, then the part's attributes, then its name.
        public static LibraryEntry Describe(string path, BasePart part, Dictionary<string, Dictionary<string, LibraryEntry>> sheetCache)
        {
            string root = RootOf(path);
            string cat = CategoryOf(path);
            string name = Path.GetFileNameWithoutExtension(path);
            if (root != null)
            {
                string sheet = SheetPath(root, cat);
                Dictionary<string, LibraryEntry> rows;
                if (!sheetCache.TryGetValue(sheet, out rows)) { rows = Read(sheet); sheetCache[sheet] = rows; }
                LibraryEntry hit;
                if (rows.TryGetValue(name, out hit)) { LibraryEntry c = hit.Clone(); if (c.Category.Length == 0) c.Category = cat; return c; }
            }
            LibraryEntry e = new LibraryEntry();
            e.Category = cat;
            string problem;
            LibraryRules.ParseName(name, cat, e, out problem);
            e.Source = "name";
            if (part != null && LibraryAttributes.Read(part, e)) e.Source = "attributes";
            if (e.Description.Length == 0) e.Description = LibraryRules.AutoDescription(e);
            if (e.Link.Length == 0) e.Link = LibraryRules.AutoLink(e);
            return e;
        }
    }

    internal static class LibraryAttributes
    {
        // Part attribute titles written by the add-in (readable in drawings' title blocks).
        public static readonly string[][] Map = {
            new[] { "CATEGORY", "Category" }, new[] { "TYPE", "Type" }, new[] { "LIB_MATERIAL", "Material" },
            new[] { "PORTS", "Ports" }, new[] { "SIZE", "Size" }, new[] { "DESCRIPTION", "Description" },
            new[] { "VENDOR", "Vendor" }, new[] { "MPN", "MPN" }, new[] { "ALT_VENDOR", "AltVendor" },
            new[] { "ALT_MPN", "AltMPN" }, new[] { "LINK", "Link" }, new[] { "PRICE", "Price" }, new[] { "PRICE_UNIT", "PriceUnit" },
            new[] { "MASS", "Mass" }, new[] { "MASS_UNIT", "MassUnit" } };

        private static string Value(LibraryEntry e, string field)
        {
            switch (field)
            {
                case "Category": return e.Category;
                case "Type": return e.Type;
                case "Material": return e.Material;
                case "Ports": return e.PortsText;
                case "Size": return e.Size;
                case "Description": return e.Description;
                case "Vendor": return e.Vendor;
                case "MPN": return e.MPN;
                case "AltVendor": return e.AltVendor;
                case "AltMPN": return e.AltMPN;
                case "Link": return e.Link;
                case "Price": return e.Price;
                case "PriceUnit": return e.PriceUnit;
                case "Mass": return e.Mass;
                case "MassUnit": return e.Mass.Length > 0 ? e.MassUnit : "";
            }
            return "";
        }

        /// Attributes that differ from the entry (title -> wanted value).
        public static Dictionary<string, string> Differences(BasePart part, LibraryEntry e)
        {
            Dictionary<string, string> d = new Dictionary<string, string>();
            foreach (string[] m in Map)
            {
                string want = Value(e, m[1]) ?? "";
                string have = Get(part, m[0]);
                if (want.Length == 0 && have.Length == 0) continue;
                if (want != have) d[m[0]] = want;
            }
            return d;
        }

        /// Sets NX's asserted mass (Weight Management) from the entry, so assembly mass roll-ups use the vendor's mass.
        public static string AssertMass(BasePart part, LibraryEntry e)
        {
            double m = Num.Parse(e.Mass);
            if (double.IsNaN(m) || m <= 0) return null;
            string u = (e.MassUnit ?? "lb").Trim().ToLowerInvariant();
            NXOpen.UF.UFWeight.UnitsType units = NXOpen.UF.UFWeight.UnitsType.UnitsLi;   // pounds
            if (u == "kg") units = NXOpen.UF.UFWeight.UnitsType.UnitsKm;
            else if (u == "g") { units = NXOpen.UF.UFWeight.UnitsType.UnitsKm; m /= 1000.0; }
            else if (u == "oz") m /= 16.0;
            try
            {
                NXOpen.UF.UFWeight w = NXOpen.UF.UFSession.GetUFSession().Weight;
                NXOpen.UF.UFWeight.Properties p = new NXOpen.UF.UFWeight.Properties();
                p.units = units;
                p.cache_state = NXOpen.UF.UFWeight.StateType.Asserted;
                p.mass = m; p.mass_state = NXOpen.UF.UFWeight.StateType.Asserted;
                p.density_state = p.volume_state = p.area_state = p.cofm_state = p.mofi_state = NXOpen.UF.UFWeight.StateType.Unknown;
                p.center_of_mass = new double[3]; p.moments_of_inertia = new double[3]; p.products_of_inertia = new double[3];
                w.AssertPartProps(part.Tag, ref p);
                return null;
            }
            catch (Exception ex)
            {
                Log.Error("Asserting mass of " + part.Leaf, ex);
                return "The MASS attribute was written, but NX didn't accept the asserted mass (" + ex.Message + ").";
            }
        }

        public static void Write(BasePart part, LibraryEntry e)
        {
            foreach (string[] m in Map)
            {
                string v = Value(e, m[1]) ?? "";
                if (v.Length == 0 && Get(part, m[0]).Length == 0) continue;
                part.SetUserAttribute(m[0], -1, v, Update.Option.Later);
            }
        }

        public static string Get(BasePart part, string title)
        {
            try
            {
                if (!part.HasUserAttribute(title, NXObject.AttributeType.String, -1)) return "";
                return part.GetUserAttributeAsString(title, NXObject.AttributeType.String, -1) ?? "";
            }
            catch { return ""; }
        }

        /// Fills empty fields of the entry from the part's attributes; true if any were found.
        public static bool Read(BasePart part, LibraryEntry e)
        {
            bool any = false;
            Func<string, string, string> pick = delegate (string cur, string title)
            {
                string v = Get(part, title);
                if (v.Length > 0) any = true;
                return cur.Length > 0 ? cur : v;
            };
            e.Description = pick(e.Description, "DESCRIPTION");
            e.Vendor = pick(e.Vendor, "VENDOR");
            e.MPN = pick(e.MPN, "MPN");
            e.AltVendor = pick(e.AltVendor, "ALT_VENDOR");
            e.AltMPN = pick(e.AltMPN, "ALT_MPN");
            e.Link = pick(e.Link, "LINK");
            e.Price = pick(e.Price, "PRICE");
            string pu = Get(part, "PRICE_UNIT"); if (pu.Length > 0) e.PriceUnit = pu;
            e.Size = pick(e.Size, "SIZE");
            e.Material = pick(e.Material, "LIB_MATERIAL");
            string oldMat = Get(part, "MATERIAL");   // older versions wrote MATERIAL; only trust it if it's one of our codes
            if (e.Material.Length == 0 && LibraryRules.IsMaterial(oldMat)) e.Material = oldMat;
            e.Mass = pick(e.Mass, "MASS");
            string mu2 = Get(part, "MASS_UNIT"); if (mu2.Length > 0) e.MassUnit = mu2;
            return any;
        }
    }

    // ---------------------------------------------------------------------- vehicles / systems

    internal class SystemsList
    {
        // vehicle -> system -> subsystems
        public readonly Dictionary<string, Dictionary<string, HashSet<string>>> Tree =
            new Dictionary<string, Dictionary<string, HashSet<string>>>(StringComparer.OrdinalIgnoreCase);
        public string FilePath = "";

        public static string DefaultContent()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("Vehicle,System,Subsystem,Description");
            sb.AppendLine("PHOENIX,,,Main vehicle");
            sb.AppendLine("PHOENIX,IRIS,,");
            foreach (string s in new[] { "LOX_INTERTANK", "IPA_INTERTANK", "LOX_PRESSURANT", "IPA_PRESSURANT", "PRESSURANT", "PNEUMATICS", "STRUCTURES" })
                sb.AppendLine("PHOENIX,IRIS," + s + ",");
            sb.AppendLine("PHOENIX,OVERTURE,,");
            foreach (string s in new[] { "INJECTOR", "STRUCTURES", "IGNITER" })
                sb.AppendLine("PHOENIX,OVERTURE," + s + ",");
            sb.AppendLine("PHOENIX,AIRFRAME,,");
            return sb.ToString();
        }

        public const string OrgLibraries = @"rocket.illinois.edu\Liquid Rocketry at Illinois\Libraries";

        public static string Path_
        {
            get
            {
                string p = Config.Get("SystemsFile");
                if (p.Length > 0) return p;
                List<string> roots = LibraryStore.Roots();
                // Team default: the organization's Libraries folder on Kenesto Drive
                List<string> driveRoots = new List<string>();
                foreach (string r in roots) { string pr = Path.GetPathRoot(r); if (!driveRoots.Contains(pr)) driveRoots.Add(pr); }
                if (!driveRoots.Contains("K:\\")) driveRoots.Add("K:\\");
                foreach (string dr in driveRoots)
                {
                    try
                    {
                        string libs = Path.Combine(dr, OrgLibraries);
                        if (Directory.Exists(libs)) return Path.Combine(libs, "Organization", "Vehicles and Systems.csv");
                    }
                    catch { }
                }
                // Default: next to the library folder (e.g. ...\Fluids\Vehicles and Systems.csv)
                if (roots.Count > 0) return Path.Combine(Path.GetDirectoryName(roots[0]) ?? roots[0], "Vehicles and Systems.csv");
                return "";
            }
        }

        public static SystemsList Load()
        {
            SystemsList s = new SystemsList();
            s.FilePath = Path_;
            if (s.FilePath.Length == 0 || !File.Exists(s.FilePath)) return s;
            List<string[]> rows = Csv.Read(s.FilePath);
            for (int i = 1; i < rows.Count; i++)
            {
                string[] r = rows[i];
                string v = r.Length > 0 ? r[0].Trim().ToUpperInvariant() : "";
                string sys = r.Length > 1 ? r[1].Trim().ToUpperInvariant() : "";
                string sub = r.Length > 2 ? r[2].Trim().ToUpperInvariant() : "";
                if (v.Length == 0) continue;
                Dictionary<string, HashSet<string>> systems;
                if (!s.Tree.TryGetValue(v, out systems)) { systems = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase); s.Tree[v] = systems; }
                if (sys.Length == 0) continue;
                HashSet<string> subs;
                if (!systems.TryGetValue(sys, out subs)) { subs = new HashSet<string>(StringComparer.OrdinalIgnoreCase); systems[sys] = subs; }
                if (sub.Length > 0) subs.Add(sub);
            }
            return s;
        }

        public bool Empty { get { return Tree.Count == 0; } }

        /// Parses PART_NAME-SUBSYSTEM-SYSTEM-VEHICLE (or INT-AxB-LEVEL...-VEHICLE). Sets the fields it can;
        /// returns "" if the name follows the rules, else what's wrong.
        public string CheckCustomName(string fileName, out string partName, out string subsystem, out string system, out string vehicle, out string kind)
        {
            string name = Path.GetFileNameWithoutExtension(fileName);
            partName = name; subsystem = ""; system = ""; vehicle = ""; kind = "Part";
            string[] tok = name.Split('-');
            if (tok.Length < 2) return "doesn't follow NAME-SUBSYSTEM-SYSTEM-VEHICLE";
            bool isInterface = tok[0].ToUpperInvariant() == "INT";
            if (isInterface) kind = "Interface";
            int i = tok.Length - 1;
            vehicle = tok[i].ToUpperInvariant();
            Dictionary<string, HashSet<string>> systems;
            if (!Tree.TryGetValue(vehicle, out systems))
                return Empty ? "" : "\"" + tok[i] + "\" isn't a vehicle/test stand in the systems list";
            i--;
            if (i >= (isInterface ? 2 : 1) && systems.ContainsKey(tok[i])) { system = tok[i].ToUpperInvariant(); i--; }
            else if (!isInterface) return "system \"" + tok[i] + "\" isn't listed under " + vehicle;
            if (system.Length > 0 && i >= (isInterface ? 2 : 1) && systems[system].Contains(tok[i])) { subsystem = tok[i].ToUpperInvariant(); i--; }
            else if (!isInterface && i >= 1)
            {
                // PART_NAME uses underscores, so an extra dash-separated word must be a subsystem.
                partName = string.Join("-", tok, 0, i + 1);
                return "subsystem \"" + tok[i] + "\" isn't listed under " + system + " (" + vehicle + ")";
            }
            partName = string.Join("-", tok, 0, i + 1);
            if (partName.EndsWith("_ASSY", StringComparison.OrdinalIgnoreCase)) kind = isInterface ? "Interface" : "Assembly";
            if (isInterface && tok.Length < 4) return "interface names are INT-PART1xPART2-LEVEL-...-VEHICLE";
            return "";
        }
    }

    // ---------------------------------------------------------------------- CSV helper

    internal static class Csv
    {
        public static List<string[]> Read(string path)
        {
            List<string[]> rows = new List<string[]>();
            string text;
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (StreamReader sr = new StreamReader(fs, Encoding.UTF8, true)) text = sr.ReadToEnd();
            char sep = DetectSeparator(text);
            List<string> cur = new List<string>();
            StringBuilder cell = new StringBuilder();
            bool q = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (q)
                {
                    if (c == '"') { if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; } else q = false; }
                    else cell.Append(c);
                }
                else if (c == '"') q = true;
                else if (c == sep) { cur.Add(cell.ToString()); cell.Length = 0; }
                else if (c == '\n' || c == '\r')
                {
                    if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                    cur.Add(cell.ToString()); cell.Length = 0;
                    if (cur.Count > 1 || cur[0].Length > 0) rows.Add(cur.ToArray());
                    cur = new List<string>();
                }
                else cell.Append(c);
            }
            if (cell.Length > 0 || cur.Count > 0) { cur.Add(cell.ToString()); rows.Add(cur.ToArray()); }
            return rows;
        }

        // Excel in some regions saves CSV with ';'
        private static char DetectSeparator(string text)
        {
            int nl = text.IndexOf('\n');
            string first = nl > 0 ? text.Substring(0, nl) : text;
            return first.Split(';').Length > first.Split(',').Length ? ';' : ',';
        }

        public static void Write(string path, List<string[]> rows)
        {
            StringBuilder sb = new StringBuilder();
            foreach (string[] r in rows)
            {
                for (int i = 0; i < r.Length; i++)
                {
                    if (i > 0) sb.Append(',');
                    string v = r[i] ?? "";
                    if (v.IndexOfAny(new[] { ',', '"', '\n', '\r', ';' }) >= 0) v = "\"" + v.Replace("\"", "\"\"") + "\"";
                    sb.Append(v);
                }
                sb.Append("\r\n");
            }
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
        }
    }

    internal static class Num
    {
        public static double Parse(string s)
        {
            if (string.IsNullOrEmpty(s)) return double.NaN;
            string t = s.Replace("$", "").Replace(",", ".").Trim();
            double d;
            return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? d : double.NaN;
        }
    }
}
