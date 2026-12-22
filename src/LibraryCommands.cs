// LibraryCommands.cs - Add to Library, Update Library Spreadsheets, Sync Library Attributes, Vehicles & Systems.
// NX work happens on NX's thread; dialogs and Kenesto Drive work happen on the Notifier thread.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;
using NXOpen;
using Point = System.Drawing.Point;
using Size = System.Drawing.Size;
using Font = System.Drawing.Font;
using Color = System.Drawing.Color;
using Path = System.IO.Path;

namespace KenestoNX
{
    internal static class LibraryCommands
    {
        // ------------------------------------------------------------------ Add to Library

        public static void AddToLibrary(Session s)
        {
            const string title = "Add to Library";
            string scope;
            List<Target> sel = AddIn.Targets(title, out scope);
            if (sel == null) return;
            if (sel.Count == 0 || sel[0].Part == null) { AddIn.Info(title, "Open the part (or select a loaded component) first."); return; }
            if (sel.Count > 1) { AddIn.Info(title, "Select one part at a time."); return; }
            BasePart part = sel[0].Part;
            string path = HealthCheck.SafePath(part);

            // Library folder
            if (LibraryStore.Roots().Count == 0)
                foreach (BasePart bp in s.Parts) LibraryStore.DetectRootFrom(HealthCheck.SafePath(bp));
            if (LibraryStore.Roots().Count == 0)
            {
                string picked = Notifier.Invoke(delegate
                {
                    using (FolderBrowserDialog d = new FolderBrowserDialog())
                    {
                        d.Description = "Where is the team library folder? (the folder that holds Fittings, Valves, Components, Screws, Stock, O-Rings)";
                        return d.ShowDialog() == DialogResult.OK ? d.SelectedPath : "";
                    }
                });
                if (picked.Length == 0) return;
                Config.Set("LibraryRoots", picked.TrimEnd('\\'));
            }
            string root = LibraryStore.RootOf(path) ?? LibraryStore.Roots()[0];

            // Start from what we know about the part
            LibraryEntry start;
            if (LibraryStore.IsLibraryPart(path)) start = LibraryStore.Describe(path, part, new Dictionary<string, Dictionary<string, LibraryEntry>>(StringComparer.OrdinalIgnoreCase));
            else
            {
                start = new LibraryEntry();
                start.Category = "Fittings";
                string prob;
                LibraryRules.ParseName(part.Leaf, "Fittings", start, out prob);
                if (start.Type.Length == 0) { start = new LibraryEntry(); start.Category = "Fittings"; }
                LibraryAttributes.Read(part, start);
            }
            if (start.Category.Length == 0 || Array.IndexOf(LibraryRules.Categories, start.Category) < 0) start.Category = "Fittings";
            if (!LibraryRules.HasPortNaming(start.Category) && start.FileName.Length == 0) start.FileName = part.Leaf;
            string leaf = part.Leaf;   // read here: NX objects must only be touched on NX's thread
            GuessVendorFromName(leaf, start);

            LibraryEntry e = null;
            bool nxDialog = File.Exists(LibraryDialog.LayoutFile);
            if (nxDialog)
            {
                try { e = LibraryDialog.Show(start, leaf, root); }   // native NX dialog
                catch (Exception ex) { Log.Error("Add to Library NX dialog failed; using the Windows version", ex); nxDialog = false; }
            }
            if (!nxDialog) e = Notifier.Invoke(delegate
            {
                using (LibraryForm f = new LibraryForm(start, leaf, root))
                {
                    f.Shown += delegate { Front.Bring(f); };
                    return f.ShowDialog() == DialogResult.OK ? f.Result : null;
                }
            });
            if (e == null) return;
            e.AddedBy = Config.MyKenestoName.Length > 0 ? Config.MyKenestoName : Environment.UserName;
            e.DateAdded = DateTime.Now.ToString("yyyy-MM-dd");

            string sheet = LibraryStore.SheetPath(root, e.Category);
            if (e.Category == "Stock") { Upsert(sheet, e, title); return; }
            string target = Path.Combine(LibraryStore.CategoryFolder(root, e.Category), e.FileName + ".prt");
            bool inPlace = string.Equals(path, target, StringComparison.OrdinalIgnoreCase);
            string massNote = "";
            string movedFrom = "";

            if (!inPlace && File.Exists(target))
            {
                if (!AddIn.Ask(title, "The library already has " + Path.GetFileName(target) + ".\n\nUse that one and just update its spreadsheet row?\n(This part won't be copied.)"))
                    return;
                Upsert(sheet, e, title);
                return;
            }

            if (inPlace)
            {
                // Updating a part that's already in the library: needs to be checked out.
                if (part.IsReadOnly && Drive.IsOnKenestoDrive(path))
                {
                    if (!AddIn.Ask(title, part.Leaf + " is read-only. Check it out to update its attributes?")) return;
                    List<Target> t = new List<Target> { AddIn.TargetFor(part) };
                    AddIn.CheckOutQuiet(t);
                    part = t[0].Part ?? part;
                    if (part.IsReadOnly) { AddIn.Info(title, "Couldn't make " + part.Leaf + " writable. Check it out in Kenesto and try again."); return; }
                }
                LibraryAttributes.Write(part, e);
                massNote = LibraryAttributes.AssertMass(part, e) ?? massNote;
                PartSaveStatus st = part.Save(BasePart.SaveComponents.False, BasePart.CloseAfterSave.False);
                if (st != null) st.Dispose();
            }
            else
            {
                try { Directory.CreateDirectory(Path.GetDirectoryName(target)); } catch { }
                LibraryAttributes.Write(part, e);
                massNote = LibraryAttributes.AssertMass(part, e) ?? massNote;
                try
                {
                    PartSaveStatus st = part.SaveAs(target);
                    if (st != null) st.Dispose();
                    movedFrom = path;
                }
                catch (NXException ex)
                {
                    AddIn.Info(title, "NX couldn't save the part into the library:\n" + target + "\n\n" + ex.Message);
                    return;
                }
                Log.Info("Added to library: " + path + " -> " + target);
            }

            string err = Upsert(sheet, e, null);
            StringBuilder msg = new StringBuilder();
            msg.AppendLine((inPlace ? "Updated " : "Added ") + e.FileName + ".prt");
            msg.AppendLine("Folder: " + Path.GetDirectoryName(target));
            if (err == null) msg.AppendLine("Spreadsheet: " + Path.GetFileName(sheet) + " updated.");
            if (e.Mass.Length > 0) msg.AppendLine(massNote.Length > 0 ? massNote : "Asserted mass set to " + e.Mass + " " + e.MassUnit + ".");
            else msg.AppendLine("Spreadsheet NOT updated: " + err);
            if (movedFrom.Length > 0)
            {
                msg.AppendLine();
                msg.AppendLine("The part open in NX is now the library copy. The original file is unchanged:");
                msg.AppendLine("   " + movedFrom);
                msg.AppendLine("Assemblies that use it switch to the library copy when you save them.");
                if (Drive.IsOnKenestoDrive(target))
                {
                    if (AddIn.Ask(title, msg.ToString() + "\nCheck the new part in now so the rest of the team gets it?"))
                    {
                        string ce = Notifier.Invoke(delegate { return LibraryStore.CheckInNew(target); });
                        AddIn.Info(title, ce ?? "Checked in " + Path.GetFileName(target) + ".");
                    }
                    else { CheckoutLog.Add(target); }
                    return;
                }
            }
            else if (Drive.IsOnKenestoDrive(target)) msg.AppendLine("\nCheck the part in when you're done.");
            AddIn.Info(title, msg.ToString());
        }

        /// Parts imported from a vendor's STEP are usually named after the part number:
        /// "3474-04-04-NWO" (Brennan) or "50715K831_37 Degree Flared Fitting..." (McMaster).
        private static void GuessVendorFromName(string leaf, LibraryEntry e)
        {
            if (e.Vendor.Length > 0 || e.MPN.Length > 0) return;
            string n = leaf.Trim();
            System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(n, @"^(\d{4,5}[A-Z]\d{1,4})(?:[_ ]|$)");
            if (m.Success) { e.Vendor = LibraryRules.VendorName("MC"); e.MPN = m.Groups[1].Value; return; }
            m = System.Text.RegularExpressions.Regex.Match(n, @"^(\d{4}(?:-[A-Z0-9]{1,4}){1,5})(?:[_ ]|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (m.Success) { e.Vendor = LibraryRules.VendorName("BR"); e.MPN = m.Groups[1].Value.ToUpperInvariant(); }
        }

        private static string Upsert(string sheet, LibraryEntry e, string reportTitle)
        {
            string err = Notifier.Invoke(delegate { return LibraryStore.Upsert(sheet, new List<LibraryEntry> { e }, true); });
            if (reportTitle != null) AddIn.Info(reportTitle, err == null ? "Updated " + Path.GetFileName(sheet) + " for " + e.FileName + "." : err);
            return err;
        }

        // ------------------------------------------------------------------ Update Library Spreadsheets

        /// Adds a row for every library file that the category spreadsheet doesn't list yet (filled in from the name),
        /// and reports file names that don't follow the naming rules.
        public static void UpdateSheets(Session s)
        {
            const string title = "Update Library Spreadsheets";
            if (LibraryStore.Roots().Count == 0)
                foreach (BasePart bp in s.Parts) LibraryStore.DetectRootFrom(HealthCheck.SafePath(bp));
            List<string> roots = LibraryStore.Roots();
            if (roots.Count == 0) { AddIn.Info(title, "The library folder isn't known yet. Open a library part, or set LibraryRoots= in Kenesto > Settings."); return; }
            if (!AddIn.Ask(title, "Scan the library folders and add a spreadsheet row for each part that isn't listed yet?\n\n" +
                string.Join("\n", roots.ToArray()) + "\n\nExisting rows are left as they are. Spreadsheets on Kenesto are checked out and back in automatically."))
                return;

            List<string[]> problems = new List<string[]>();
            List<string> convertedCsv = new List<string>();
            string summary = Notifier.Invoke(delegate
            {
                ProgressForm pf = new ProgressForm(title);
                pf.Show();
                StringBuilder sb = new StringBuilder();
                try
                {
                    int ci = 0;
                    foreach (string root in roots)
                        foreach (string cat in LibraryRules.Categories)
                        {
                            pf.Step("Scanning " + cat + "...", ci++, roots.Count * LibraryRules.Categories.Length);
                            if (pf.Cancelled) break;
                            string folder = LibraryStore.CategoryFolder(root, cat);
                            if (!Directory.Exists(folder)) continue;
                            string sheet = LibraryStore.SheetPath(root, cat);
                            Dictionary<string, LibraryEntry> have = LibraryStore.Read(sheet);
                            List<LibraryEntry> add = new List<LibraryEntry>();
                            string[] files;
                            try { files = Directory.GetFiles(folder, "*.prt", SearchOption.AllDirectories); }
                            catch (Exception ex) { sb.AppendLine(cat + ": couldn't read the folder (" + ex.Message + ")"); continue; }
                            foreach (string f in files)
                            {
                                string name = Path.GetFileNameWithoutExtension(f);
                                LibraryEntry e = new LibraryEntry();
                                e.Category = cat;
                                string prob;
                                bool ok = LibraryRules.ParseName(name, cat, e, out prob);
                                if (!ok) problems.Add(new[] { cat, name, prob, f });
                                if (have.ContainsKey(name)) continue;
                                e.Description = LibraryRules.AutoDescription(e);
                                e.Link = LibraryRules.AutoLink(e);
                                e.Notes = ok ? "" : "Name: " + prob;
                                e.AddedBy = "scan";
                                e.DateAdded = DateTime.Now.ToString("yyyy-MM-dd");
                                add.Add(e);
                            }
                            if (add.Count == 0 && File.Exists(sheet)) { sb.AppendLine(cat + ": up to date (" + have.Count + " rows)"); continue; }
                            bool converting = !File.Exists(sheet) && File.Exists(Path.ChangeExtension(sheet, ".csv"));
                            string err = LibraryStore.Upsert(sheet, add, false);
                            if (err == null && converting) convertedCsv.Add(Path.ChangeExtension(sheet, ".csv"));
                            sb.AppendLine(cat + ": " + (err ?? ((converting ? "converted to Excel, " : "") + "added " + add.Count + " row(s), " + (have.Count + add.Count) + " in total")));
                        }
                }
                finally { pf.Close(); }
                return sb.ToString();
            });

            if (convertedCsv.Count > 0)
                summary += "\nThe spreadsheets are now .xlsx files (part numbers stay as text, so Excel can't turn them into dates; " +
                           "ones it had already changed were restored from the file names). You can delete the old .csv files:\n   " +
                           string.Join("\n   ", convertedCsv.ToArray()) + "\n";
            string text = summary + (problems.Count > 0 ? "\n" + problems.Count + " file name(s) don't follow the naming rules." : "\nAll file names follow the naming rules.");
            if (problems.Count == 0) { AddIn.Info(title, text); return; }
            if (!AddIn.Ask(title, text + "\n\nSave a list of them to Excel?")) return;
            XSheet x = new XSheet("Naming problems");
            x.Header("Category", "File name", "Problem", "Path");
            foreach (string[] p in problems) x.Add(XCell.T(p[0]), XCell.T(p[1]), XCell.T(p[2]), XCell.T(p[3]));
            x.Widths = new double[] { 12, 50, 60, 90 };
            Bom.Save(new List<XSheet> { x }, "Library naming problems " + DateTime.Now.ToString("yyyy-MM-dd"), "Library Naming Report");
        }

        // ------------------------------------------------------------------ Sync Library Attributes

        /// Copies spreadsheet values into the attributes of library parts loaded in NX (the spreadsheet is the master).
        public static void SyncAttributes(Session s)
        {
            const string title = "Sync Library Attributes";
            if (LibraryStore.Roots().Count == 0)
                foreach (BasePart bp in s.Parts) LibraryStore.DetectRootFrom(HealthCheck.SafePath(bp));
            Dictionary<string, Dictionary<string, LibraryEntry>> cache = new Dictionary<string, Dictionary<string, LibraryEntry>>(StringComparer.OrdinalIgnoreCase);
            List<KeyValuePair<BasePart, LibraryEntry>> todo = new List<KeyValuePair<BasePart, LibraryEntry>>();
            int libParts = 0, noRow = 0;
            StringBuilder detail = new StringBuilder();
            foreach (BasePart bp in s.Parts)
            {
                string p = HealthCheck.SafePath(bp);
                if (!LibraryStore.IsLibraryPart(p)) continue;
                libParts++;
                LibraryEntry e = LibraryStore.Describe(p, bp, cache);
                if (e.Source != "spreadsheet") { noRow++; continue; }
                Dictionary<string, string> diff = LibraryAttributes.Differences(bp, e);
                if (diff.Count == 0) continue;
                todo.Add(new KeyValuePair<BasePart, LibraryEntry>(bp, e));
                List<string> keys = new List<string>(diff.Keys);
                detail.AppendLine("   " + bp.Leaf + "  (" + string.Join(", ", keys.ToArray()) + ")");
            }
            if (libParts == 0) { AddIn.Info(title, "No library parts are loaded. Open an assembly that uses library parts first."); return; }
            string noRowText = noRow > 0 ? "\n" + noRow + " library part(s) have no spreadsheet row yet (use Update Library Spreadsheets)." : "";
            if (todo.Count == 0) { AddIn.Info(title, "All " + (libParts - noRow) + " library part(s) with a spreadsheet row already match it." + noRowText); return; }
            Log.Info(title + ":\n" + detail);
            List<string> shown = new List<string>(detail.ToString().TrimEnd().Split('\n'));
            string list = shown.Count > 15 ? string.Join("\n", shown.GetRange(0, 15).ToArray()) + "\n   ... and " + (shown.Count - 15) + " more (see the log)" : string.Join("\n", shown.ToArray());
            if (!AddIn.Ask(title, todo.Count + " library part(s) have attributes that differ from the spreadsheet:\n" + list.Replace("\r", "") + noRowText +
                "\n\nUpdate them? Parts on Kenesto are checked out, saved, and you're asked about checking them back in.")) return;

            // Check out what's read-only on Kenesto
            List<Target> toCheckOut = new List<Target>();
            foreach (KeyValuePair<BasePart, LibraryEntry> kv in todo)
                if (kv.Key.IsReadOnly && Drive.IsOnKenestoDrive(kv.Key.FullPath)) toCheckOut.Add(AddIn.TargetFor(kv.Key));
            string coReport = toCheckOut.Count > 0 ? AddIn.CheckOutQuiet(toCheckOut) : "";
            Dictionary<string, BasePart> reopened = new Dictionary<string, BasePart>(StringComparer.OrdinalIgnoreCase);
            foreach (Target t in toCheckOut) if (t.Part != null) reopened[t.Path] = t.Part;

            StringBuilder ok = new StringBuilder(), failed = new StringBuilder();
            List<Target> saved = new List<Target>();
            foreach (KeyValuePair<BasePart, LibraryEntry> kv in todo)
            {
                BasePart bp = kv.Key;
                string p;
                try { p = bp.FullPath; } catch { continue; }
                BasePart now;
                if (reopened.TryGetValue(p, out now)) bp = now;
                try
                {
                    if (bp.IsReadOnly) { failed.AppendLine("   " + bp.Leaf + "  -  read-only (not checked out to you)"); continue; }
                    LibraryAttributes.Write(bp, kv.Value);
                    LibraryAttributes.AssertMass(bp, kv.Value);
                    PartSaveStatus st = bp.Save(BasePart.SaveComponents.False, BasePart.CloseAfterSave.False);
                    if (st != null) st.Dispose();
                    ok.AppendLine("   " + bp.Leaf);
                    saved.Add(AddIn.TargetFor(bp));
                }
                catch (Exception ex) { failed.AppendLine("   " + bp.Leaf + "  -  " + ex.Message); Log.Error("Sync attributes " + p, ex); }
            }
            string report = (ok.Length > 0 ? "Updated:\n" + ok : "") + (failed.Length > 0 ? "\nNot updated:\n" + failed : "");
            Log.Info(title + " result:\n" + report + "\n" + coReport);
            List<Target> ours = new List<Target>();
            foreach (Target t in saved) foreach (Target c in toCheckOut) if (string.Equals(c.Path, t.Path, StringComparison.OrdinalIgnoreCase)) ours.Add(t);
            if (ours.Count > 0)
            {
                if (AddIn.Ask(title, report + "\n\nCheck the " + ours.Count + " part(s) that were checked out for this back in now?"))
                    AddIn.RunCheckIn(ours, false, "library parts");
            }
            else AddIn.Info(title, report);
        }

        // ------------------------------------------------------------------ Vehicles & Systems

        public static void OpenSystems()
        {
            string p = SystemsList.Path_;
            if (p.Length == 0)
            {
                AddIn.Info("Vehicles and Systems", "The library folder isn't known yet, so there's no place for the list.\nOpen a library part first, or set SystemsFile= in Kenesto > Settings.");
                return;
            }
            if (!File.Exists(p))
            {
                if (!AddIn.Ask("Vehicles and Systems", "There's no vehicles/systems list yet. Create it here?\n" + p + "\n\nIt starts with PHOENIX (IRIS, OVERTURE, AIRFRAME) and you can add rows for new vehicles, test stands, systems and subsystems.")) return;
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(p));
                    File.WriteAllText(p, SystemsList.DefaultContent(), new UTF8Encoding(true));
                    Log.Info("Created " + p);
                    if (Drive.IsOnKenestoDrive(p))
                    {
                        CheckoutLog.Add(p);   // listed in My Check-Outs until it's checked in
                        AddIn.Info("Vehicles and Systems", "Created the list. Add your rows, save, then check it in (Kenesto > My Check-Outs, or right-click it in Explorer) so the team gets it.");
                    }
                }
                catch (Exception ex) { AddIn.Info("Vehicles and Systems", "Couldn't create the file:\n" + ex.Message); return; }
            }
            else if (Drive.IsOnKenestoDrive(p))
            {
                bool mine = Notifier.Invoke(delegate { return Drive.GetStatus(p).CheckedOutByMe; });
                if (!mine) AddIn.Info("Vehicles and Systems", "Opening the list. To change it, check it out in Kenesto first (right-click it in Explorer), then check it in after saving.\n\n" + p);
            }
            try { System.Diagnostics.Process.Start(p); }
            catch (Exception ex) { AddIn.Info("Vehicles and Systems", "Couldn't open " + p + ":\n" + ex.Message); }
        }
    }

    // ---------------------------------------------------------------------- the Add to Library form

    internal class LibraryForm : ScaledForm
    {
        public LibraryEntry Result;
        private readonly LibraryEntry _e;
        private readonly string _root;
        private bool _loading, _descEdited, _linkEdited;

        private ComboBox _cat, _mat, _type, _vendor, _alt, _unit;
        private NumericUpDown _typeNum;
        private Label _typeNumLabel, _name, _problem, _folder;
        private TextBox _free, _size, _mpn, _altMpn, _desc, _link, _price, _notes, _mass;
        private ComboBox _massUnit, _freeMat;
        private readonly ComboBox[] _pt = new ComboBox[6], _pg = new ComboBox[6], _pd = new ComboBox[6];
        private readonly Label[] _ph = new Label[6];
        private Panel _portPanel, _freePanel;
        private Button _ok;

        public LibraryForm(LibraryEntry start, string currentName, string root)
        {
            _e = start.Clone();
            _root = root;
            Text = "Kenesto - Add to Library (" + currentName + ")";
            SuspendLayout();
            Font = new Font("Segoe UI", 9f);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(640, 680);
            Build();
            ResumeLayout(false);
            Load_(start);
        }

        private Label L(string text, int x, int y, int w = 110)
        {
            Label l = new Label(); l.Text = text; l.Location = new Point(x, y + 3); l.Size = new Size(w, 20); Controls.Add(l); return l;
        }

        private ComboBox Combo(Control parent, int x, int y, int w, bool editable)
        {
            ComboBox c = new ComboBox(); c.Location = new Point(x, y); c.Width = w;
            c.DropDownStyle = editable ? ComboBoxStyle.DropDown : ComboBoxStyle.DropDownList;
            c.TextChanged += delegate { Changed(); };
            c.SelectedIndexChanged += delegate { Changed(); };
            parent.Controls.Add(c); return c;
        }

        private TextBox Box(Control parent, int x, int y, int w)
        {
            TextBox t = new TextBox(); t.Location = new Point(x, y); t.Width = w;
            t.TextChanged += delegate { Changed(); };
            parent.Controls.Add(t); return t;
        }

        private void Build()
        {
            int x = 16, fx = 130, y = 14;
            L("Category", x, y); _cat = Combo(this, fx, y, 180, false);
            foreach (string c in LibraryRules.Categories) _cat.Items.Add(c);
            y += 34;

            // Port-named categories
            _portPanel = new Panel(); _portPanel.Location = new Point(0, y); _portPanel.Size = new Size(640, 270); Controls.Add(_portPanel);
            int py = 0;
            AddLabel(_portPanel, "Material", x, py); _mat = Combo(_portPanel, fx, py, 180, false);
            _mat.Items.Add("");
            foreach (string[] m in LibraryRules.Materials) _mat.Items.Add(m[0] + " - " + m[1]);
            py += 30;
            AddLabel(_portPanel, "Type", x, py); _type = Combo(_portPanel, fx, py, 220, false);
            foreach (string[] t in LibraryRules.Types) _type.Items.Add(t[0] + " - " + t[1]);
            _typeNumLabel = AddLabel(_portPanel, "Outlets", 362, py, 60);
            _typeNum = new NumericUpDown(); _typeNum.Location = new Point(424, py); _typeNum.Width = 60; _typeNum.Minimum = 1; _typeNum.Maximum = 99; _typeNum.Value = 2;
            _typeNum.ValueChanged += delegate { Changed(); };
            _portPanel.Controls.Add(_typeNum);
            py += 34;
            AddLabel(_portPanel, "Ports", x, py, 110);
            Label hint = AddLabel(_portPanel, "type · gender · dash (n/16\")", fx, py, 300); hint.ForeColor = Color.Gray;
            py += 22;
            string[] dashes = { "", "2", "3", "4", "5", "6", "8", "10", "12", "16", "20", "24", "32" };
            for (int i = 0; i < 6; i++)
            {
                AddLabel(_portPanel, "Port " + (i + 1), x + 20, py, 90);
                _pt[i] = Combo(_portPanel, fx, py, 80, true);
                _pt[i].Items.Add("");
                foreach (string p in LibraryRules.PortTypes) _pt[i].Items.Add(p);
                _pg[i] = Combo(_portPanel, fx + 88, py, 50, false);
                _pg[i].Items.AddRange(new object[] { "m", "f" });
                _pd[i] = Combo(_portPanel, fx + 146, py, 60, true);
                _pd[i].Items.AddRange(dashes);
                _ph[i] = AddLabel(_portPanel, "", fx + 214, py, 260); _ph[i].ForeColor = Color.Gray;
                py += 28;
            }

            // Free-form categories
            _freePanel = new Panel(); _freePanel.Location = new Point(0, y); _freePanel.Size = new Size(640, 270); Controls.Add(_freePanel);
            AddLabel(_freePanel, "Name", x, 0);
            _free = Box(_freePanel, fx, 0, 480);
            Label fh = AddLabel(_freePanel, "Screws, stock and O-rings keep a name you type (for stock: the NX stock name).", fx, 28, 480); fh.ForeColor = Color.Gray;
            AddLabel(_freePanel, "Size", x, 60);
            _size = Box(_freePanel, fx, 60, 200);
            AddLabel(_freePanel, "Material", x, 92);
            _freeMat = Combo(_freePanel, fx, 92, 180, false);
            _freeMat.Items.Add("");
            foreach (string[] m in LibraryRules.Materials) _freeMat.Items.Add(m[0] + " - " + m[1]);
            Label fm = AddLabel(_freePanel, "for stock: one row per tube name and material, e.g. TUBE_05_012 in SS and in AL", fx, 120, 480); fm.ForeColor = Color.Gray;

            y += 274;
            L("Vendor", x, y); _vendor = Combo(this, fx, y, 180, true);
            L("Part number", 330, y, 80); _mpn = Box(this, 414, y, 200);
            y += 30;
            L("Alt. vendor", x, y); _alt = Combo(this, fx, y, 180, true);
            L("Alt. PN", 330, y, 80); _altMpn = Box(this, 414, y, 200);
            _vendor.Items.Add(""); _alt.Items.Add("");
            foreach (string[] v in LibraryRules.Vendors) { _vendor.Items.Add(v[1]); _alt.Items.Add(v[1]); }
            y += 30;
            L("Description", x, y); _desc = Box(this, fx, y, 484); _desc.KeyPress += delegate { _descEdited = true; };
            y += 30;
            L("Link", x, y); _link = Box(this, fx, y, 484); _link.KeyPress += delegate { _linkEdited = true; };
            y += 30;
            L("Price", x, y); _price = Box(this, fx, y, 90);
            L("per", 228, y, 30); _unit = Combo(this, 262, y, 120, true);
            _unit.Items.AddRange(new object[] { "each", "ft", "in", "m", "pack" });
            y += 30;
            L("Mass", x, y); _mass = Box(this, fx, y, 90);
            _massUnit = Combo(this, 228, y, 60, false); _massUnit.Items.AddRange(new object[] { "lb", "kg", "g", "oz" });
            Label mh = L("asserted mass (vendor's weight) - set in NX too", 296, y, 320); mh.ForeColor = Color.Gray;
            y += 30;
            L("Notes", x, y); _notes = Box(this, fx, y, 484);
            y += 40;

            Label nl = L("File name", x, y); nl.Font = new Font(Font, FontStyle.Bold);
            _name = new Label(); _name.Location = new Point(fx, y + 3); _name.Size = new Size(494, 22); _name.Font = new Font("Consolas", 10f, FontStyle.Bold);
            Controls.Add(_name);
            y += 26;
            _folder = new Label(); _folder.Location = new Point(fx, y); _folder.Size = new Size(494, 18); _folder.ForeColor = Color.Gray; Controls.Add(_folder);
            y += 20;
            _problem = new Label(); _problem.Location = new Point(fx, y); _problem.Size = new Size(494, 34); _problem.ForeColor = Color.Firebrick; Controls.Add(_problem);

            _ok = new Button(); _ok.Text = "Add to Library"; _ok.Size = new Size(130, 30); _ok.Location = new Point(ClientSize.Width - 290, ClientSize.Height - 44);
            _ok.Click += delegate { Commit(); };
            Controls.Add(_ok);
            Button cancel = new Button(); cancel.Text = "Cancel"; cancel.Size = new Size(130, 30); cancel.Location = new Point(ClientSize.Width - 148, ClientSize.Height - 44);
            cancel.DialogResult = DialogResult.Cancel;
            Controls.Add(cancel);
            AcceptButton = _ok; CancelButton = cancel;
        }

        private static Label AddLabel(Control parent, string text, int x, int y, int w = 110)
        {
            Label l = new Label(); l.Text = text; l.Location = new Point(x, y + 3); l.Size = new Size(w, 20); parent.Controls.Add(l); return l;
        }

        private static void Pick(ComboBox c, string code)
        {
            for (int i = 0; i < c.Items.Count; i++)
            {
                string it = c.Items[i].ToString();
                if (it == code || it.StartsWith(code + " - ")) { c.SelectedIndex = i; return; }
            }
            if (c.DropDownStyle == ComboBoxStyle.DropDown) c.Text = code;
        }

        private static string Code(ComboBox c)
        {
            string t = (c.SelectedItem != null ? c.SelectedItem.ToString() : c.Text).Trim();
            int d = t.IndexOf(" - ");
            return d > 0 ? t.Substring(0, d) : t;
        }

        private void Load_(LibraryEntry s)
        {
            _loading = true;
            Pick(_cat, s.Category);
            Pick(_mat, s.Material);
            string tb = LibraryRules.TypeBase(s.Type);
            Pick(_type, tb);
            if (tb != s.Type) { int n; if (int.TryParse(s.Type.Substring(tb.Length + 1), out n) && n > 0 && n < 100) _typeNum.Value = n; }
            for (int i = 0; i < 6; i++)
            {
                string p = s.Ports[i] ?? "";
                System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(p, @"^([A-Za-z]+?)([mf])-(\d+)$");
                if (m.Success) { Pick(_pt[i], m.Groups[1].Value.ToUpperInvariant()); Pick(_pg[i], m.Groups[2].Value); _pd[i].Text = m.Groups[3].Value; }
                else _pg[i].SelectedIndex = 0;
            }
            _free.Text = s.FileName; _size.Text = s.Size; Pick(_freeMat, s.Material);
            _vendor.Text = s.Vendor; _mpn.Text = s.MPN; _alt.Text = s.AltVendor; _altMpn.Text = s.AltMPN;
            _desc.Text = s.Description; _link.Text = s.Link; _price.Text = s.Price; _unit.Text = s.PriceUnit.Length > 0 ? s.PriceUnit : "each"; _notes.Text = s.Notes;
            _mass.Text = s.Mass; Pick(_massUnit, s.MassUnit.Length > 0 ? s.MassUnit : "lb");
            _descEdited = s.Description.Length > 0 && s.Description != LibraryRules.AutoDescription(s);
            _linkEdited = s.Link.Length > 0 && s.Link != LibraryRules.AutoLink(s);
            _loading = false;
            Changed();
        }

        private LibraryEntry Gather()
        {
            LibraryEntry e = _e.Clone();
            e.Category = Code(_cat);
            bool ports = LibraryRules.HasPortNaming(e.Category);
            e.Material = ports ? Code(_mat) : Code(_freeMat);
            string t = ports ? Code(_type) : "";
            if (t == "MAN") t = "MAN-" + (int)_typeNum.Value;
            e.Type = t;
            for (int i = 0; i < 6; i++)
            {
                string pt = ports ? _pt[i].Text.Trim().ToUpperInvariant() : "", pd = _pd[i].Text.Trim();
                e.Ports[i] = pt.Length > 0 && pd.Length > 0 ? pt + Code(_pg[i]) + "-" + pd : (pt.Length > 0 ? pt + Code(_pg[i]) + "-?" : "");
            }
            if (!ports) e.FileName = _free.Text.Trim();
            e.Size = _size.Text.Trim();
            e.Vendor = _vendor.Text.Trim(); e.MPN = _mpn.Text.Trim();
            e.AltVendor = _alt.Text.Trim(); e.AltMPN = _altMpn.Text.Trim();
            e.Description = _desc.Text.Trim(); e.Link = _link.Text.Trim();
            e.Price = _price.Text.Trim(); e.PriceUnit = _unit.Text.Trim(); e.Notes = _notes.Text.Trim();
            e.Mass = _mass.Text.Trim(); e.MassUnit = Code(_massUnit).Length > 0 ? Code(_massUnit) : "lb";
            return e;
        }

        private void Changed()
        {
            if (_loading || _ok == null) return;
            _loading = true;
            try
            {
                string cat = Code(_cat);
                bool ports = LibraryRules.HasPortNaming(cat);
                _portPanel.Visible = ports; _freePanel.Visible = !ports;
                bool man = Code(_type) == "MAN";
                _typeNum.Visible = man; _typeNumLabel.Visible = man;
                bool noMat = Array.IndexOf(LibraryRules.NoMaterialTypes, Code(_type)) >= 0;
                _mat.Enabled = !noMat;
                if (noMat && _mat.SelectedIndex != 0) _mat.SelectedIndex = 0;
                for (int i = 0; i < 6; i++)
                {
                    int dash;
                    _ph[i].Text = int.TryParse(_pd[i].Text.Trim(), out dash) && _pt[i].Text.Trim().Length > 0
                        ? LibraryRules.DescribePort(_pt[i].Text.Trim().ToUpperInvariant() + Code(_pg[i]) + "-" + dash) : "";
                }
                // Brennan -> suggest Titan as the alternate (same parts, Brennan supplies the CAD)
                if (LibraryRules.VendorCode(_vendor.Text) == "BR" && _alt.Text.Trim().Length == 0 && _mpn.Text.Trim().Length > 0)
                    _alt.Text = LibraryRules.VendorName("TI");
                if (LibraryRules.VendorCode(_vendor.Text) == "BR" && LibraryRules.VendorCode(_alt.Text) == "TI" && !_altMpn.Focused)
                    _altMpn.Text = LibraryRules.SuggestTitanFromBrennan(_mpn.Text);

                LibraryEntry e = Gather();
                if (!_descEdited && ports) _desc.Text = LibraryRules.AutoDescription(e);
                if (!_linkEdited) _link.Text = LibraryRules.AutoLink(e);
                string problem;
                string name = LibraryRules.BuildName(e, out problem);
                if (problem.Length == 0 && name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) problem = "The name has characters Windows doesn't allow in file names.";
                if (problem.Length == 0 && cat == "Stock") problem = "";
                _name.Text = name.Length > 0 ? name + (cat == "Stock" ? "" : ".prt") : "";
                _folder.Text = cat == "Stock" ? "Stock is recorded in the Stock spreadsheet only (no part file is copied)."
                                              : "Saved to: " + LibraryStore.CategoryFolder(_root, cat);
                _problem.Text = problem;
                _ok.Enabled = problem.Length == 0;
            }
            finally { _loading = false; }
        }

        private void Commit()
        {
            LibraryEntry e = Gather();
            string problem;
            e.FileName = LibraryRules.BuildName(e, out problem);
            if (problem.Length > 0) { _problem.Text = problem; return; }
            double price = Num.Parse(e.Price);
            if (e.Price.Length > 0 && double.IsNaN(price)) { _problem.Text = "Price should be a number."; return; }
            if (e.Mass.Length > 0 && double.IsNaN(Num.Parse(e.Mass))) { _problem.Text = "Mass should be a number."; return; }
            if (e.Description.Length == 0) e.Description = LibraryRules.AutoDescription(e);
            e.Source = "spreadsheet";
            Result = e;
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
