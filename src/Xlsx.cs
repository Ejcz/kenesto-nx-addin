// Xlsx.cs - writes simple .xlsx workbooks (no Excel needed): text, numbers, formulas, links,
// bold headers, currency, column widths, frozen header row and auto-filter.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace KenestoNX
{
    internal class XCell
    {
        public string Text;      // shown as text
        public double? Number;   // shown as number
        public string Formula;   // e.g. "H2*I2" (no leading =)
        public int Style;        // 0 normal, 1 header, 2 currency, 3 link, 4 bold, 5 bold currency, 6 number 0.00, 7 text (@)

        public static XCell T(string s) { XCell c = new XCell(); c.Text = s ?? ""; return c; }
        public static XCell N(double d, int style) { XCell c = new XCell(); c.Number = d; c.Style = style; return c; }
        public static XCell F(string f, int style) { XCell c = new XCell(); c.Formula = f; c.Style = style; return c; }
        public static XCell Link(string url, string text)
        {
            if (string.IsNullOrEmpty(url)) return T("");
            XCell c = new XCell();
            c.Formula = "HYPERLINK(\"" + url.Replace("\"", "\"\"") + "\",\"" + (text ?? url).Replace("\"", "\"\"") + "\")";
            c.Text = text ?? url;
            c.Style = 3;
            return c;
        }
    }

    internal class XSheet
    {
        public string Name;
        public readonly List<List<XCell>> Rows = new List<List<XCell>>();
        public double[] Widths = new double[0];
        public int[] ColStyles = new int[0];     // default style of whole columns (7 = text, so Excel keeps typed part numbers as text)
        public bool FreezeHeader = true;
        public bool AutoFilter = true;

        public XSheet(string name) { Name = name; }

        public List<XCell> Add(params XCell[] cells) { List<XCell> r = new List<XCell>(cells); Rows.Add(r); return r; }

        public void Header(params string[] titles)
        {
            List<XCell> r = new List<XCell>();
            foreach (string t in titles) { XCell c = XCell.T(t); c.Style = 1; r.Add(c); }
            Rows.Add(r);
        }
    }

    internal static class Xlsx
    {
        public static string Col(int i)   // 0 -> A
        {
            string s = "";
            i++;
            while (i > 0) { int m = (i - 1) % 26; s = (char)('A' + m) + s; i = (i - 1) / 26; }
            return s;
        }

        private static string Esc(string s)
        {
            if (s == null) return "";
            StringBuilder sb = new StringBuilder(s.Length);
            foreach (char c in s)
            {
                if (c == '&') sb.Append("&amp;");
                else if (c == '<') sb.Append("&lt;");
                else if (c == '>') sb.Append("&gt;");
                else if (c == '"') sb.Append("&quot;");
                else if (c < 0x20 && c != '\t' && c != '\n' && c != '\r') continue;
                else sb.Append(c);
            }
            return sb.ToString();
        }

        // ------------------------------------------------------------------ reading (first sheet, values only)

        /// Reads the first worksheet as rows of text. Text stays exactly as typed; numbers come back in
        /// invariant form ("12.5"); date cells come back as yyyy-MM-dd.
        public static List<string[]> ReadFirstSheet(string path)
        {
            List<string[]> rows = new List<string[]>();
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (ZipArchive zip = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                System.Xml.XmlNamespaceManager ns;
                // shared strings
                List<string> shared = new List<string>();
                System.Xml.XmlDocument sst = Load(zip, "xl/sharedStrings.xml", out ns);
                if (sst != null)
                    foreach (System.Xml.XmlNode si in sst.SelectNodes("//m:si", ns))
                    {
                        StringBuilder sb = new StringBuilder();
                        foreach (System.Xml.XmlNode t in si.SelectNodes(".//m:t", ns))
                            if (t.ParentNode.LocalName != "rPh") sb.Append(t.InnerText);
                        shared.Add(sb.ToString());
                    }
                // date styles (so a date typed by hand reads as a date, not a serial number)
                HashSet<int> dateStyles = new HashSet<int>();
                System.Xml.XmlDocument st = Load(zip, "xl/styles.xml", out ns);
                if (st != null)
                {
                    HashSet<int> dateFmts = new HashSet<int> { 14, 15, 16, 17, 22 };
                    foreach (System.Xml.XmlNode f in st.SelectNodes("//m:numFmts/m:numFmt", ns))
                    {
                        string code = (Attr(f, "formatCode") ?? "").ToLowerInvariant();
                        if ((code.Contains("y") || code.Contains("d")) && !code.Contains("#")) dateFmts.Add(int.Parse(Attr(f, "numFmtId")));
                    }
                    int i = 0;
                    foreach (System.Xml.XmlNode x in st.SelectNodes("//m:cellXfs/m:xf", ns))
                    {
                        int id; if (int.TryParse(Attr(x, "numFmtId") ?? "0", out id) && dateFmts.Contains(id)) dateStyles.Add(i);
                        i++;
                    }
                }
                // first sheet's file
                string sheetFile = "xl/worksheets/sheet1.xml";
                System.Xml.XmlNamespaceManager ns2;
                System.Xml.XmlDocument wb = Load(zip, "xl/workbook.xml", out ns2);
                System.Xml.XmlDocument rels = Load(zip, "xl/_rels/workbook.xml.rels", out ns);
                if (wb != null && rels != null)
                {
                    System.Xml.XmlNode first = wb.SelectSingleNode("//m:sheets/m:sheet", ns2);
                    string rid = first != null ? first.Attributes.GetNamedItem("id", "http://schemas.openxmlformats.org/officeDocument/2006/relationships").Value : null;
                    foreach (System.Xml.XmlNode r in rels.DocumentElement.ChildNodes)
                        if (Attr(r, "Id") == rid)
                        {
                            string t = Attr(r, "Target").Replace('\\', '/');
                            sheetFile = t.StartsWith("/") ? t.TrimStart('/') : "xl/" + t;
                        }
                }
                System.Xml.XmlDocument sh = Load(zip, sheetFile, out ns);
                if (sh == null) return rows;
                foreach (System.Xml.XmlNode row in sh.SelectNodes("//m:sheetData/m:row", ns))
                {
                    List<string> vals = new List<string>();
                    int next = 0;
                    foreach (System.Xml.XmlNode c in row.SelectNodes("m:c", ns))
                    {
                        string r = Attr(c, "r");
                        int col = r != null ? ColIndex(r) : next;
                        while (vals.Count < col) vals.Add("");
                        string type = Attr(c, "t") ?? "n";
                        System.Xml.XmlNode v = c.SelectSingleNode("m:v", ns);
                        string val = "";
                        if (type == "s") { int k; if (v != null && int.TryParse(v.InnerText, out k) && k < shared.Count) val = shared[k]; }
                        else if (type == "inlineStr")
                        {
                            StringBuilder sb = new StringBuilder();
                            foreach (System.Xml.XmlNode t in c.SelectNodes(".//m:t", ns)) sb.Append(t.InnerText);
                            val = sb.ToString();
                        }
                        else if (v != null)
                        {
                            val = v.InnerText;
                            int sIdx; double d;
                            if (type == "n" && int.TryParse(Attr(c, "s") ?? "-1", out sIdx) && dateStyles.Contains(sIdx) &&
                                double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out d))
                                val = DateTime.FromOADate(d).ToString("yyyy-MM-dd");
                        }
                        vals.Add(val);
                        next = col + 1;
                    }
                    int rn; int.TryParse(Attr(row, "r") ?? "0", out rn);
                    while (rn > 0 && rows.Count < rn - 1) rows.Add(new string[0]);   // keep blank rows in place
                    rows.Add(vals.ToArray());
                }
            }
            // drop trailing empty rows
            while (rows.Count > 0 && string.Join("", rows[rows.Count - 1]).Trim().Length == 0) rows.RemoveAt(rows.Count - 1);
            return rows;
        }

        private static System.Xml.XmlDocument Load(ZipArchive zip, string name, out System.Xml.XmlNamespaceManager ns)
        {
            ns = null;
            ZipArchiveEntry e = zip.GetEntry(name);
            if (e == null) return null;
            System.Xml.XmlDocument d = new System.Xml.XmlDocument();
            using (Stream s = e.Open()) d.Load(s);
            ns = new System.Xml.XmlNamespaceManager(d.NameTable);
            ns.AddNamespace("m", d.DocumentElement.NamespaceURI);
            return d;
        }

        private static string Attr(System.Xml.XmlNode n, string name)
        {
            System.Xml.XmlAttribute a = n.Attributes != null ? n.Attributes[name] : null;
            return a != null ? a.Value : null;
        }

        private static int ColIndex(string cellRef)
        {
            int n = 0;
            foreach (char ch in cellRef) { if (!char.IsLetter(ch)) break; n = n * 26 + (char.ToUpperInvariant(ch) - 'A' + 1); }
            return n - 1;
        }

        /// Writes to a temporary file first, so the existing workbook is only replaced once the new one is complete.
        public static void Save(string path, List<XSheet> sheets)
        {
            string tmp = Path.Combine(Path.GetTempPath(), "KenestoNX-" + Guid.NewGuid().ToString("N") + ".xlsx");   // local, so Kenesto Drive never sees it
            try
            {
                SaveTo(tmp, sheets);
                File.Copy(tmp, path, true);   // fails harmlessly (IOException) if Excel has the file open
            }
            finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
        }

        private static void SaveTo(string path, List<XSheet> sheets)
        {
            if (File.Exists(path)) File.Delete(path);
            using (FileStream fs = new FileStream(path, FileMode.CreateNew))
            using (ZipArchive zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                StringBuilder ct = new StringBuilder();
                ct.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
                ct.Append("<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">");
                ct.Append("<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>");
                ct.Append("<Default Extension=\"xml\" ContentType=\"application/xml\"/>");
                ct.Append("<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>");
                ct.Append("<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>");
                for (int i = 0; i < sheets.Count; i++)
                    ct.Append("<Override PartName=\"/xl/worksheets/sheet" + (i + 1) + ".xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>");
                ct.Append("</Types>");
                Put(zip, "[Content_Types].xml", ct.ToString());

                Put(zip, "_rels/.rels", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                    "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                    "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
                    "</Relationships>");

                StringBuilder wb = new StringBuilder();
                wb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
                wb.Append("<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets>");
                for (int i = 0; i < sheets.Count; i++)
                    wb.Append("<sheet name=\"" + Esc(SheetName(sheets[i].Name)) + "\" sheetId=\"" + (i + 1) + "\" r:id=\"rId" + (i + 1) + "\"/>");
                wb.Append("</sheets>");
                bool anyFilter = false;
                StringBuilder dn = new StringBuilder("<definedNames>");
                for (int i = 0; i < sheets.Count; i++)
                {
                    XSheet s = sheets[i];
                    if (!s.AutoFilter || s.Rows.Count < 2) continue;
                    anyFilter = true;
                    dn.Append("<definedName name=\"_xlnm._FilterDatabase\" localSheetId=\"" + i + "\" hidden=\"1\">'" +
                              Esc(SheetName(s.Name)).Replace("'", "''") + "'!$A$1:$" + Col(MaxCols(s) - 1) + "$" + s.Rows.Count + "</definedName>");
                }
                dn.Append("</definedNames>");
                if (anyFilter) wb.Append(dn.ToString());
                wb.Append("<calcPr calcId=\"0\" fullCalcOnLoad=\"1\"/></workbook>");
                Put(zip, "xl/workbook.xml", wb.ToString());

                StringBuilder rels = new StringBuilder();
                rels.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
                for (int i = 0; i < sheets.Count; i++)
                    rels.Append("<Relationship Id=\"rId" + (i + 1) + "\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet" + (i + 1) + ".xml\"/>");
                rels.Append("<Relationship Id=\"rId" + (sheets.Count + 1) + "\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>");
                rels.Append("</Relationships>");
                Put(zip, "xl/_rels/workbook.xml.rels", rels.ToString());

                Put(zip, "xl/styles.xml", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                    "<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">" +
                    "<numFmts count=\"1\"><numFmt numFmtId=\"164\" formatCode=\"&quot;$&quot;#,##0.00\"/></numFmts>" +
                    "<fonts count=\"3\"><font><sz val=\"10\"/><name val=\"Calibri\"/></font>" +
                    "<font><b/><sz val=\"10\"/><name val=\"Calibri\"/></font>" +
                    "<font><u/><sz val=\"10\"/><color rgb=\"FF0563C1\"/><name val=\"Calibri\"/></font></fonts>" +
                    "<fills count=\"3\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill>" +
                    "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFDDEBF7\"/><bgColor indexed=\"64\"/></patternFill></fill></fills>" +
                    "<borders count=\"2\"><border><left/><right/><top/><bottom/><diagonal/></border>" +
                    "<border><left/><right/><top/><bottom style=\"thin\"><color rgb=\"FF8EA9DB\"/></bottom><diagonal/></border></borders>" +
                    "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>" +
                    "<cellXfs count=\"8\">" +
                    "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/>" +
                    "<xf numFmtId=\"0\" fontId=\"1\" fillId=\"2\" borderId=\"1\" xfId=\"0\" applyFont=\"1\" applyFill=\"1\" applyBorder=\"1\"/>" +
                    "<xf numFmtId=\"164\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\"/>" +
                    "<xf numFmtId=\"0\" fontId=\"2\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyFont=\"1\"/>" +
                    "<xf numFmtId=\"0\" fontId=\"1\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyFont=\"1\"/>" +
                    "<xf numFmtId=\"164\" fontId=\"1\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyFont=\"1\" applyNumberFormat=\"1\"/>" +
                    "<xf numFmtId=\"2\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\"/>" +
                    "<xf numFmtId=\"49\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\"/>" +
                    "</cellXfs><cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles></styleSheet>");

                for (int i = 0; i < sheets.Count; i++) Put(zip, "xl/worksheets/sheet" + (i + 1) + ".xml", SheetXml(sheets[i]));
            }
        }

        private static string SheetName(string n)
        {
            string s = n ?? "Sheet";
            foreach (char c in new[] { '\\', '/', '?', '*', '[', ']', ':' }) s = s.Replace(c, ' ');
            return s.Length > 31 ? s.Substring(0, 31) : s;
        }

        private static int MaxCols(XSheet s)
        {
            int m = 1;
            foreach (List<XCell> r in s.Rows) if (r.Count > m) m = r.Count;
            return m;
        }

        private static string SheetXml(XSheet s)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            sb.Append("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">");
            if (s.FreezeHeader && s.Rows.Count > 1)
                sb.Append("<sheetViews><sheetView workbookViewId=\"0\"><pane ySplit=\"1\" topLeftCell=\"A2\" activePane=\"bottomLeft\" state=\"frozen\"/></sheetView></sheetViews>");
            if (s.Widths.Length > 0)
            {
                sb.Append("<cols>");
                for (int i = 0; i < s.Widths.Length; i++)
                    sb.Append("<col min=\"" + (i + 1) + "\" max=\"" + (i + 1) + "\" width=\"" + s.Widths[i].ToString(CultureInfo.InvariantCulture) + "\" customWidth=\"1\"" + (i < s.ColStyles.Length && s.ColStyles[i] > 0 ? " style=\"" + s.ColStyles[i] + "\"" : "") + "/>");
                sb.Append("</cols>");
            }
            sb.Append("<sheetData>");
            for (int r = 0; r < s.Rows.Count; r++)
            {
                sb.Append("<row r=\"" + (r + 1) + "\">");
                List<XCell> row = s.Rows[r];
                for (int c = 0; c < row.Count; c++)
                {
                    XCell x = row[c];
                    if (x == null) continue;
                    string refName = Col(c) + (r + 1);
                    string st = x.Style != 0 ? " s=\"" + x.Style + "\"" : "";
                    if (x.Formula != null)
                    {
                        bool textResult = x.Style == 3;
                        sb.Append("<c r=\"" + refName + "\"" + st + (textResult ? " t=\"str\"" : "") + "><f>" + Esc(x.Formula) + "</f>");
                        if (textResult && x.Text != null) sb.Append("<v>" + Esc(x.Text) + "</v>");
                        sb.Append("</c>");
                    }
                    else if (x.Number.HasValue && !double.IsNaN(x.Number.Value))
                        sb.Append("<c r=\"" + refName + "\"" + st + "><v>" + x.Number.Value.ToString("R", CultureInfo.InvariantCulture) + "</v></c>");
                    else if (!string.IsNullOrEmpty(x.Text))
                        sb.Append("<c r=\"" + refName + "\"" + st + " t=\"inlineStr\"><is><t xml:space=\"preserve\">" + Esc(x.Text) + "</t></is></c>");
                }
                sb.Append("</row>");
            }
            sb.Append("</sheetData>");
            if (s.AutoFilter && s.Rows.Count > 1) sb.Append("<autoFilter ref=\"A1:" + Col(MaxCols(s) - 1) + s.Rows.Count + "\"/>");
            sb.Append("</worksheet>");
            return sb.ToString();
        }

        private static void Put(ZipArchive zip, string name, string content)
        {
            ZipArchiveEntry e = zip.CreateEntry(name, CompressionLevel.Optimal);
            using (Stream s = e.Open())
            {
                byte[] b = new UTF8Encoding(false).GetBytes(content);
                s.Write(b, 0, b.Length);
            }
        }
    }
}
