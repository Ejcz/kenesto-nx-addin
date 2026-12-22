// HealthCheck.cs - finds parts used from outside Kenesto Drive (desktop/local copies) and fixes them.
//
// Looks at: components of the displayed assembly (loaded or not), every part loaded in NX,
// interpart expressions, and linked (WAVE) geometry. For each outside file it searches Kenesto
// Drive for files with the same name and lets the user choose the replacement.
// Runs on NX's thread; file searching runs on the Notifier thread.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using NXOpen;
using NXOpen.Assemblies;
using NXOpen.BlockStyler;
using NXOpen.Features;
using NXOpen.UF;
using NXOpen.Utilities;

namespace KenestoNX
{
    internal class HealthUsage
    {
        public string Kind;          // Component, Expression, Linked geometry, Broken link, Loaded
        public string Where;         // human description of where it is used
        public Component Comp;       // for Kind == Component
        public BasePart Referencer;  // part holding the expression / link
        public string RefString;     // interpart reference text as NX reports it
        public string Result = "";
    }

    internal class HealthProblem
    {
        public string OutsidePath;
        public string FileName;
        public readonly List<HealthUsage> Usages = new List<HealthUsage>();
        public List<string> Candidates = new List<string>();
        public string Chosen = "";
        public string Result = "";
    }

    internal static class HealthCheck
    {
        // ------------------------------------------------------------------ scanning (NX thread)

        public static List<HealthProblem> Scan(Session s)
        {
            Dictionary<string, HealthProblem> found = new Dictionary<string, HealthProblem>(StringComparer.OrdinalIgnoreCase);
            Func<string, HealthProblem> get = delegate (string path)
            {
                HealthProblem p;
                if (!found.TryGetValue(path, out p))
                {
                    p = new HealthProblem();
                    p.OutsidePath = path;
                    p.FileName = Path.GetFileName(path);
                    found[path] = p;
                }
                return p;
            };

            // 1. Components of the displayed assembly
            BasePart display = s.Parts.BaseDisplay;
            _notFound = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            _loadTried = false;
            _unloadedLogged = 0;
            List<string> missingFromLog = ReadSyslogMissing(s);
            _visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (display != null && display.ComponentAssembly != null && display.ComponentAssembly.RootComponent != null)
            {
                LoadUnloaded(display);
                _visited.Add(SafePath(display));
                ScanComponents(display.ComponentAssembly.RootComponent, display.Leaf, get);
            }
            // 1b. Other assemblies in session that aren't part of the displayed one
            //     (e.g. loaded because the displayed part links to them) - their missing components count too.
            foreach (BasePart bp in s.Parts)
            {
                string bpp = SafePath(bp);
                if (bpp.Length == 0 || _visited.Contains(bpp)) continue;
                if (NotLoaded(bp)) continue;
                try
                {
                    Component root = null;
                    try { root = bp.ComponentAssembly != null ? bp.ComponentAssembly.RootComponent : null; }
                    catch (NXException)
                    {
                        // "Part is only partially loaded": load it fully (nothing is saved), then look again.
                        try { PartLoadStatus pls = bp.LoadThisPartFully(); if (pls != null) pls.Dispose(); } catch { }
                        try { root = bp.ComponentAssembly != null ? bp.ComponentAssembly.RootComponent : null; }
                        catch (NXException) { Log.Info("Health check: skipped partially loaded " + bpp); continue; }
                    }
                    if (root == null) continue;
                    _visited.Add(bpp);
                    ScanComponents(root, bp.Leaf + " (loaded, not in the displayed assembly)", get);
                }
                catch (Exception ex) { Log.Error("Health check: components of " + bpp, ex); }
            }
            // 1c. Files NX reported as missing in its log that weren't matched to a component above
            foreach (string mp in missingFromLog)
            {
                bool known = found.ContainsKey(mp);
                if (!known) foreach (string k in found.Keys) if (string.Equals(Path.GetFileName(k), Path.GetFileName(mp), StringComparison.OrdinalIgnoreCase)) { known = true; break; }
                if (known) continue;
                HealthUsage mu = new HealthUsage();
                mu.Kind = "Missing";
                mu.Where = "NX couldn't find this file when loading (NX log). The assembly that uses it isn't loaded far enough to show where; open the assemblies listed in NX's load warning";
                get(mp).Usages.Add(mu);
            }

            // Leaf name -> loaded part, to resolve references by name
            Dictionary<string, BasePart> byLeaf = new Dictionary<string, BasePart>(StringComparer.OrdinalIgnoreCase);
            List<BasePart> loaded = new List<BasePart>();
            foreach (BasePart bp in s.Parts)
            {
                loaded.Add(bp);
                try { byLeaf[bp.Leaf] = bp; byLeaf[Path.GetFileName(bp.FullPath)] = bp; } catch { }
            }

            // 2. Interpart expressions and 3. linked geometry, in every loaded part
            UFSession uf = UFSession.GetUFSession();
            foreach (BasePart bp in loaded)
            {
                string bpPath = SafePath(bp);
                try
                {
                    foreach (string r in bp.Expressions.GetInterpartReferences())
                    {
                        string target = ResolveReference(r, byLeaf);
                        if (target.Length > 0 && IsOutside(target))
                        {
                            HealthUsage u = new HealthUsage();
                            u.Kind = "Expression";
                            u.Where = "interpart expressions in " + bp.Leaf;
                            u.Referencer = bp; u.RefString = r;
                            get(target).Usages.Add(u);
                        }
                    }
                }
                catch (Exception ex) { Log.Error("Health check: expressions of " + bpPath, ex); }

                Part part = bp as Part;
                if (part == null) continue;
                try
                {
                    foreach (Feature f in part.Features)
                    {
                        string ft = "";
                        try { ft = f.FeatureType ?? ""; } catch { }
                        if (ft.IndexOf("LINK", StringComparison.OrdinalIgnoreCase) < 0 &&
                            ft.IndexOf("EXTRACT", StringComparison.OrdinalIgnoreCase) < 0 &&
                            ft.IndexOf("WAVE", StringComparison.OrdinalIgnoreCase) < 0) continue;
                        string fname = f.GetFeatureName();
                        bool broken = false;
                        try { uf.Wave.IsLinkBroken(f.Tag, out broken); } catch { }
                        if (broken)
                        {
                            try
                            {
                                string srcPart, srcObj;
                                uf.Wave.AskBrokenLinkSourcePart(f.Tag, out srcPart, out srcObj);
                                if (!string.IsNullOrEmpty(srcPart) && IsOutside(srcPart))
                                {
                                    HealthUsage u = new HealthUsage();
                                    u.Kind = "Broken link";
                                    u.Where = fname + " in " + bp.Leaf + " (link is broken)";
                                    u.Referencer = bp;
                                    get(srcPart).Usages.Add(u);
                                }
                            }
                            catch { }
                            continue;
                        }
                        try
                        {
                            Tag src;
                            uf.Wave.AskLinkSource(f.Tag, false, out src);
                            if (src == Tag.Null) continue;
                            Tag owner;
                            uf.Obj.AskOwningPart(src, out owner);
                            BasePart ownerPart = NXObjectManager.Get(owner) as BasePart;
                            string op = SafePath(ownerPart);
                            if (op.Length > 0 && IsOutside(op))
                            {
                                HealthUsage u = new HealthUsage();
                                u.Kind = "Linked geometry";
                                u.Where = fname + " in " + bp.Leaf;
                                u.Referencer = bp;
                                get(op).Usages.Add(u);
                            }
                        }
                        catch { }
                    }
                }
                catch (Exception ex) { Log.Error("Health check: linked geometry of " + bpPath, ex); }
            }

            // 4. Anything else loaded from outside Kenesto Drive
            foreach (BasePart bp in loaded)
            {
                string p = SafePath(bp);
                if (p.Length == 0 || found.ContainsKey(p)) continue;
                if (NotLoaded(bp))
                {
                    if (Drive.IsOnKenestoDrive(p) || FoundByName(found, p)) continue;
                    HealthUsage nu = new HealthUsage();
                    nu.Kind = "Missing";
                    nu.Where = "NX couldn't find this file (Loaded Parts shows it as Not Loaded). Display the assembly that uses it and run Health Check again to replace it";
                    get(p).Usages.Add(nu);
                    continue;
                }
                if (!IsOutside(p)) continue;
                HealthUsage u = new HealthUsage();
                u.Kind = "Loaded";
                u.Where = "loaded in NX (opened directly, or by something the check can't trace)";
                get(p).Usages.Add(u);
            }

            List<HealthProblem> list = new List<HealthProblem>(found.Values);
            list.Sort(delegate (HealthProblem a, HealthProblem b) { return string.Compare(a.FileName, b.FileName, StringComparison.OrdinalIgnoreCase); });
            Log.Info("Health check: " + list.Count + " file(s) used from outside Kenesto Drive");
            return list;
        }

        // file name -> full path NX reported as not found (from the load status)
        private static Dictionary<string, string> _notFound = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static bool _loadTried;
        private static int _unloadedLogged;
        private static HashSet<string> _visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// .prt paths outside Kenesto Drive that NX's log mentions and that don't exist on this computer:
        /// files NX looked for while loading and couldn't find (e.g. saved from someone else's desktop).
        private static List<string> ReadSyslogMissing(Session s)
        {
            List<string> result = new List<string>();
            try
            {
                string log = s.LogFile.FileName;
                if (string.IsNullOrEmpty(log) || !File.Exists(log)) return result;
                string text;
                using (FileStream fs = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (StreamReader r = new StreamReader(fs)) text = r.ReadToEnd();
                HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, @"[A-Za-z]:\\[^\r\n""<>|*?:]*?\.prt\b(?!\.)", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                {
                    string p = m.Value.Trim();
                    if (!seen.Add(p) || Drive.IsOnKenestoDrive(p)) continue;
                    bool exists = false;
                    try { exists = File.Exists(p); } catch { }
                    if (exists) continue;
                    result.Add(p);
                    _notFound[Path.GetFileName(p)] = p;
                }
                // NX also logs "Adding load status for <name>.prt - Failed to find file ..." with just the name.
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, @"Adding load status for (.+?\.prt) - Failed to find file", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                {
                    string n = m.Groups[1].Value.Trim();
                    if (!seen.Add(n) || Drive.IsOnKenestoDrive(n)) continue;
                    bool nowLoaded = false;
                    foreach (BasePart bp in s.Parts)
                        if (string.Equals(Path.GetFileName(SafePath(bp)), Path.GetFileName(n), StringComparison.OrdinalIgnoreCase) && !NotLoaded(bp)) { nowLoaded = true; break; }
                    if (nowLoaded) continue;
                    result.Add(n);
                }
                if (result.Count > 0) Log.Info("Health check: NX's log mentions " + result.Count + " missing file(s) outside Kenesto Drive:\n   " + string.Join("\n   ", result.ToArray()));
            }
            catch (Exception ex) { Log.Error("Health check: reading NX's log", ex); }
            return result;
        }

        private static void CollectUnloaded(Component c, List<Component> list)
        {
            foreach (Component child in c.GetChildren())
            {
                if (child.IsSuppressed) continue;
                if (IsUnloaded(child)) list.Add(child);
                else CollectUnloaded(child, list);
            }
        }

        /// Components NX didn't load are invisible to the check (no file location, no children).
        /// Offer to load them; the ones whose files can't be found are reported with the path NX was looking for.
        private static void LoadUnloaded(BasePart display)
        {
            List<Component> unloaded = new List<Component>();
            CollectUnloaded(display.ComponentAssembly.RootComponent, unloaded);
            if (unloaded.Count == 0) return;
            Log.Info("Health check: " + unloaded.Count + " component(s) not loaded");
            if (!AddIn.Ask("Health Check", unloaded.Count + " component(s) of " + display.Leaf + " aren't loaded in NX. Either their files couldn't be found " +
                "(for example a copy on someone else's computer), or the assembly was opened partially.\n\n" +
                "Load them now so they can be checked too? Nothing is saved or changed; parts that can't be found are listed as problems.\n" +
                "(Choose No to check only what's loaded; unloaded components are then listed as \"not loaded\".)"))
                return;
            _loadTried = true;
            try
            {
                ComponentAssembly.OpenComponentStatus[] st;
                PartLoadStatus ls = display.ComponentAssembly.OpenComponents(ComponentAssembly.OpenOption.WholeAssembly, unloaded.ToArray(), out st);
                if (ls != null)
                {
                    for (int i = 0; i < ls.NumberUnloadedParts; i++)
                    {
                        string n = ls.GetPartName(i) ?? "";
                        string d = "";
                        try { d = ls.GetStatusDescription(i); } catch { }
                        if (n.Length > 0) _notFound[Path.GetFileName(n)] = n;
                        Log.Info("Health check: couldn't load " + n + " (" + d + ")");
                    }
                    ls.Dispose();
                }
            }
            catch (Exception ex) { Log.Error("Health check: loading unloaded components failed", ex); }
        }

        private static void ScanComponents(Component c, string parentPath, Func<string, HealthProblem> get)
        {
            foreach (Component child in c.GetChildren())
            {
                string where = parentPath + "  >  " + child.DisplayName;
                string path = ComponentFile(child);
                bool unloaded = IsUnloaded(child);
                if (!unloaded) _visited.Add(path);
                if (unloaded && !child.IsSuppressed)
                {
                    if (_unloadedLogged++ < 200) Log.Info("Health check: component not loaded: " + where + "  [" + path + "]");
                    // Not loaded: NX may only give the file name. Use the full path from the load status if we have it.
                    string full;
                    if (path.Length > 0 && path.IndexOf('\\') < 0 && _notFound.TryGetValue(Path.GetFileName(path), out full)) path = full;
                    if (path.Length == 0) path = child.DisplayName + ".prt";
                    bool knownMissing = _loadTried || child.Prototype != null;   // an entry without a file = NX looked and failed
                    if (!Drive.IsOnKenestoDrive(path) && (knownMissing || path.IndexOf('\\') >= 0))
                    {
                        HealthUsage nu = new HealthUsage();
                        nu.Kind = "Component";
                        nu.Where = where + (knownMissing ? "  (NOT LOADED - file not found" + (path.IndexOf('\\') < 0 ? ", saved location unknown" : "") + ")" : "  (not loaded)");
                        nu.Comp = child;
                        get(path).Usages.Add(nu);
                    }
                    // NX still knows the components under a missing sub-assembly (from the parent's structure): check them too.
                    try { ScanComponents(child, where, get); } catch { }
                    continue;
                }
                if (path.Length > 0 && IsOutside(path))
                {
                    HealthUsage u = new HealthUsage();
                    u.Kind = "Component";
                    u.Where = where + (child.IsSuppressed ? "  (suppressed)" : "");
                    u.Comp = child;
                    get(path).Usages.Add(u);
                }
                ScanComponents(child, where, get);
            }
        }

        /// NX keeps an entry for a part it couldn't find (Loaded Parts shows it as "Not Loaded"); treat that as missing.
        public static bool NotLoaded(BasePart bp)
        {
            if (bp == null) return true;
            try { return bp.PartLoadState == NXOpen.PartLoadState.NotLoaded; } catch { return false; }
        }

        private static bool FoundByName(Dictionary<string, HealthProblem> found, string p)
        {
            foreach (string k in found.Keys) if (string.Equals(Path.GetFileName(k), Path.GetFileName(p), StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static bool IsUnloaded(Component c)
        {
            return c.Prototype == null || NotLoaded(c.Prototype as BasePart);
        }

        public static string ComponentFile(Component c)
        {
            BasePart part = c.Prototype as BasePart;
            if (part != null) return SafePath(part);
            try
            {
                string partName, refset, instance;
                double[] origin = new double[3], csys = new double[9];
                double[,] transform = new double[4, 4];
                UFSession.GetUFSession().Assem.AskComponentData(c.Tag, out partName, out refset, out instance, origin, csys, transform);
                return partName ?? "";
            }
            catch { return ""; }
        }

        private static string ResolveReference(string r, Dictionary<string, BasePart> byLeaf)
        {
            if (string.IsNullOrEmpty(r)) return "";
            string t = r.Trim();
            if (t.IndexOf('\\') >= 0 || t.IndexOf(':') >= 0) return t;   // already a path
            BasePart bp;
            if (byLeaf.TryGetValue(t, out bp) || byLeaf.TryGetValue(t + ".prt", out bp)) return SafePath(bp);
            return "";
        }

        public static string SafePath(BasePart bp)
        {
            if (bp == null) return "";
            try { return bp.FullPath ?? ""; } catch { return ""; }
        }

        public static bool IsOutside(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            if (path.IndexOf('\\') < 0 && path.IndexOf('/') < 0) return false; // just a name, no location
            return !Drive.IsOnKenestoDrive(path);
        }

        /// Folders searched for replacements: the setting, else the team folder of the displayed part.
        public static List<string> SearchRoots(Session s)
        {
            List<string> roots = new List<string>();
            foreach (string r in Config.Get("SearchRoots").Split('|')) if (r.Trim().Length > 0) roots.Add(r.Trim());
            foreach (string r in Config.Get("LibraryRoots").Split('|')) if (r.Trim().Length > 0 && !roots.Contains(r.Trim())) roots.Add(r.Trim());
            if (roots.Count == 0)
            {
                string disp = SafePath(s.Parts.BaseDisplay);
                if (Drive.IsOnKenestoDrive(disp))
                {
                    // K:\<organisation>\<team> - two folders below the drive
                    string root = Path.GetPathRoot(disp);
                    string[] parts = disp.Substring(root.Length).Split('\\');
                    string r = root;
                    for (int i = 0; i < Math.Min(2, parts.Length - 1); i++) r = Path.Combine(r, parts[i]);
                    roots.Add(r);
                }
            }
            return roots;
        }

        // ------------------------------------------------------------------ fixing (NX thread)

        /// Parts that must be changed (and so checked out) to fix this problem.
        public static List<BasePart> PartsToChange(HealthProblem p)
        {
            List<BasePart> l = new List<BasePart>();
            foreach (HealthUsage u in p.Usages)
            {
                BasePart b = null;
                try
                {
                    if (u.Kind == "Component" && u.Comp != null && u.Comp.Parent != null) b = u.Comp.Parent.Prototype as BasePart;
                    else if (u.Kind == "Expression") b = u.Referencer;
                }
                catch { }
                if (b != null && !l.Contains(b)) l.Add(b);
            }
            return l;
        }

        public static void Fix(Session s, HealthProblem p)
        {
            if (p.Chosen.Length == 0) { p.Result = "Choose a replacement first (right-click)."; return; }
            if (!File.Exists(p.Chosen)) { p.Result = "Replacement file not found: " + p.Chosen; return; }
            s.SetUndoMark(Session.MarkVisibility.Visible, "Kenesto health check: replace " + p.FileName);
            Log.Info("Health fix: " + p.OutsidePath + "  ->  " + p.Chosen);

            BasePart oldWork = s.Parts.BaseWork;
            BasePart display = s.Parts.BaseDisplay;
            int fixedCount = 0, manual = 0;
            try
            {
                if (display != null && oldWork != display) s.Parts.SetWork(display);

                // Components: Replace Component (all occurrences, keeping constraints)
                foreach (HealthUsage u in p.Usages)
                {
                    if (u.Kind != "Component") continue;
                    try
                    {
                        if (u.Comp == null) continue;
                        string now = "";
                        try { now = ComponentFile(u.Comp); } catch { u.Result = "replaced"; fixedCount++; continue; }
                        if (!IsOutside(now)) { u.Result = "replaced"; fixedCount++; continue; }
                        ReplaceComponentBuilder b = display.AssemblyManager.CreateReplaceComponentBuilder();
                        try
                        {
                            b.ComponentNameType = ReplaceComponentBuilder.ComponentNameOption.Maintain;
                            b.ReplaceAllOccurrences = true;
                            b.MaintainRelationships = true;
                            b.SetComponentReferenceSetType(ReplaceComponentBuilder.ComponentReferenceSet.Maintain, null);
                            b.ComponentsToReplace.Add(u.Comp);
                            b.ReplacementPart = p.Chosen;
                            b.Commit();
                        }
                        finally { b.Destroy(); }
                        u.Result = "replaced";
                        fixedCount++;
                    }
                    catch (Exception ex)
                    {
                        // Usually: an earlier "all occurrences" replace already handled this one.
                        string msg = ex.Message ?? "";
                        if (msg.IndexOf("not alive", StringComparison.OrdinalIgnoreCase) >= 0) { u.Result = "replaced"; fixedCount++; }
                        else { u.Result = "failed: " + msg; Log.Error("Replace component failed: " + u.Where, ex); }
                    }
                }

                // Interpart expressions: point them at the Kenesto Drive file
                foreach (HealthUsage u in p.Usages)
                {
                    if (u.Kind != "Expression" || u.Referencer == null) continue;
                    try
                    {
                        string from = u.RefString;
                        bool isPath = from.IndexOf('\\') >= 0 || from.IndexOf(':') >= 0;
                        string to = isPath ? p.Chosen : Path.GetFileNameWithoutExtension(p.Chosen);
                        if (isPath || !string.Equals(from, to, StringComparison.OrdinalIgnoreCase))
                            u.Referencer.Expressions.ChangeInterpartReferences(from, to);
                        u.Result = isPath ? "repointed" : "refers by name; fixed once the outside copy is closed";
                        fixedCount++;
                    }
                    catch (Exception ex) { u.Result = "failed: " + ex.Message; Log.Error("Change interpart references failed: " + u.Where, ex); }
                }
            }
            finally
            {
                try { if (oldWork != null && s.Parts.BaseWork != oldWork) s.Parts.SetWork(oldWork); } catch { }
            }

            // Swap the outside copy for the Kenesto Drive file in this session, so links and
            // name-based references find the right file.
            string swap = SwapLoadedCopy(s, p);

            foreach (HealthUsage u in p.Usages)
            {
                if (u.Kind == "Linked geometry" || u.Kind == "Broken link")
                {
                    u.Result = swap == "swapped"
                        ? "outside copy closed and Kenesto file loaded; Rescan to see if the link now follows it"
                        : "redirect by hand: open " + (u.Referencer != null ? u.Referencer.Leaf : "the part") + " and edit the linked feature";
                    manual++;
                }
                else if (u.Kind == "Loaded") u.Result = swap == "swapped" ? "replaced by the Kenesto file" : swap;
                else if (u.Kind == "Missing") { u.Result = "open the assembly that uses it, then run Health Check again to replace it"; manual++; }
            }
            p.Result = (fixedCount > 0 ? fixedCount + " fixed" : "") +
                       (manual > 0 ? (fixedCount > 0 ? ", " : "") + manual + " link(s) to check" : "") +
                       (swap == "swapped" ? "; outside copy closed" : "");
            if (p.Result.Length == 0) p.Result = swap;
            Log.Info("Health fix result for " + p.FileName + ": " + p.Result);
        }

        /// Closes the outside copy (if nothing needs it any more) and opens the chosen file instead.
        private static string SwapLoadedCopy(Session s, HealthProblem p)
        {
            BasePart outside = null;
            foreach (BasePart bp in s.Parts)
                if (string.Equals(SafePath(bp), p.OutsidePath, StringComparison.OrdinalIgnoreCase)) { outside = bp; break; }
            if (outside == null) return "swapped";
            foreach (HealthUsage u in p.Usages)
                if ((u.Kind == "Component" || u.Kind == "Expression") && u.Result.StartsWith("failed"))
                    return "outside copy left open, because not every use could be replaced";
            if (outside == s.Parts.BaseDisplay || outside == s.Parts.BaseWork)
                return "outside copy is the displayed or work part; open the Kenesto file instead";
            try
            {
                outside.Close(BasePart.CloseWholeTree.False, BasePart.CloseModified.CloseModified, null);
            }
            catch (Exception ex)
            {
                Log.Info("Outside copy still in use, not closed: " + p.OutsidePath + " (" + ex.Message + ")");
                return "outside copy is still in use by NX, so it was left open";
            }
            try
            {
                PartLoadStatus st;
                s.Parts.OpenBase(p.Chosen, out st);
                if (st != null) st.Dispose();
            }
            catch (Exception ex) { Log.Error("Could not open " + p.Chosen, ex); }
            return "swapped";
        }
    }

    // ---------------------------------------------------------------------- dialog

    internal class HealthDialog
    {
        private const int ColFile = 0, ColKind = 1, ColWhere = 2, ColReplace = 3, ColResult = 4;
        private const int MenuBrowse = 90, MenuClear = 91, MenuShowOutside = 92, MenuFixThis = 93, MenuCheckOut = 94, MenuCandidate = 100;

        private readonly Session _s;
        private List<HealthProblem> _problems;
        private readonly Dictionary<Tag, HealthProblem> _problemByNode = new Dictionary<Tag, HealthProblem>();
        private readonly Dictionary<Tag, HealthUsage> _usageByNode = new Dictionary<Tag, HealthUsage>();
        private readonly Dictionary<HealthProblem, Node> _nodeByProblem = new Dictionary<HealthProblem, Node>();
        private readonly Dictionary<HealthUsage, Node> _nodeByUsage = new Dictionary<HealthUsage, Node>();
        private BlockDialog _dlg;
        private Tree _tree;
        private UIBlock _btnFix, _btnRescan, _btnIndex;
        private readonly List<Delegate> _keep = new List<Delegate>();

        private HealthDialog(Session s) { _s = s; }

        public static string LayoutFile
        {
            get { return Path.Combine(Path.Combine(Config.AddInRoot, "application"), "kenesto_health.dlx"); }
        }

        public static void Run(Session s)
        {
            HealthDialog d = new HealthDialog(s);
            if (!d.ScanAll(false)) return;
            if (d._problems.Count == 0)
            {
                AddIn.Info("Health Check", "All good: every part in this session, every component of the displayed assembly, " +
                                           "and every interpart expression and linked geometry found comes from Kenesto Drive.");
                return;
            }
            if (!File.Exists(LayoutFile)) throw new FileNotFoundException("Dialog layout missing", LayoutFile);
            d.Show();
        }

        private bool ScanAll(bool rebuildIndex)
        {
            List<string> roots = HealthCheck.SearchRoots(_s);
            _problems = HealthCheck.Scan(_s);
            if (_problems.Count == 0 && !rebuildIndex) return true;
            if (roots.Count == 0)
            {
                AddIn.Info("Health Check", "Couldn't tell which Kenesto Drive folder to search for replacements (the displayed part isn't on Kenesto Drive).\n\n" +
                                           "Set SearchRoots in Kenesto > Settings, e.g. SearchRoots=K:\\rocket.illinois.edu\\Liquid Rocketry at Illinois");
            }
            else
            {
                bool cancelled = Notifier.Invoke(delegate
                {
                    ProgressForm pf = new ProgressForm("Health Check");
                    pf.Show();
                    try { FileIndex.Ensure(roots, rebuildIndex, pf); return pf.Cancelled; }
                    finally { pf.Close(); }
                });
                if (cancelled) Log.Info("Health check: file listing cancelled; matches may be incomplete");
            }
            foreach (HealthProblem p in _problems)
            {
                p.Candidates = FileIndex.Find(p.FileName);
                p.Candidates.RemoveAll(delegate (string c) { return HealthCheck.IsOutside(c); });
                p.Chosen = p.Candidates.Count == 1 ? p.Candidates[0] : "";
            }
            return true;
        }

        private void Show()
        {
            _dlg = UI.GetUI().CreateDialog(LayoutFile);
            BlockDialog.Initialize init = OnInitialize;
            BlockDialog.DialogShown shown = OnShown;
            BlockDialog.Update update = OnUpdate;
            _keep.Add(init); _keep.Add(shown); _keep.Add(update);
            _dlg.AddInitializeHandler(init);
            _dlg.AddDialogShownHandler(shown);
            _dlg.AddUpdateHandler(update);
            try { _dlg.Launch(); }
            finally { _dlg.Dispose(); _dlg = null; }
        }

        private void OnInitialize()
        {
            try
            {
                CompositeBlock top = _dlg.TopBlock;
                _tree = (Tree)top.FindBlock("treeHealth");
                _btnFix = top.FindBlock("btnFix");
                _btnRescan = top.FindBlock("btnRescan");
                _btnIndex = top.FindBlock("btnIndex");
                Tree.OnMenuCallback menu = OnMenu;
                Tree.OnMenuSelectionCallback pick = OnMenuSelection;
                Tree.ToolTipTextCallback tip = OnToolTip;
                _keep.Add(menu); _keep.Add(pick); _keep.Add(tip);
                _tree.SetOnMenuHandler(menu);
                _tree.SetOnMenuSelectionHandler(pick);
                _tree.SetToolTipTextHandler(tip);
            }
            catch (Exception ex) { Log.Error("Health dialog: initialize failed", ex); }
        }

        private void OnShown()
        {
            try
            {
                _tree.InsertColumn(ColFile, "Outside file", 220);
                _tree.InsertColumn(ColKind, "Used as", 110);
                _tree.InsertColumn(ColWhere, "Where", 300);
                _tree.InsertColumn(ColReplace, "Replace with (Kenesto Drive)", 320);
                _tree.InsertColumn(ColResult, "Result", 220);
                _tree.SetColumnResizePolicy(ColReplace, Tree.ColumnResizePolicy.ResizeWithTree);
                Fill();
            }
            catch (Exception ex) { Log.Error("Health dialog: filling failed", ex); }
        }

        private void Fill()
        {
            foreach (Node n in _nodeByProblem.Values) { try { _tree.DeleteNode(n); } catch { } }
            _problemByNode.Clear(); _usageByNode.Clear(); _nodeByProblem.Clear(); _nodeByUsage.Clear();
            foreach (HealthProblem p in _problems)
            {
                Node n = _tree.CreateNode(p.FileName);
                _tree.InsertNode(n, null, null, Tree.NodeInsertOption.Last);
                _problemByNode[n.Tag] = p;
                _nodeByProblem[p] = n;
                foreach (HealthUsage u in p.Usages)
                {
                    Node c = _tree.CreateNode("");
                    _tree.InsertNode(c, n, null, Tree.NodeInsertOption.Last);
                    _usageByNode[c.Tag] = u;
                    _nodeByUsage[u] = c;
                }
                n.Expand(Node.ExpandOption.Expand);
            }
            Refresh();
        }

        private void Refresh()
        {
            foreach (KeyValuePair<HealthProblem, Node> kv in _nodeByProblem)
            {
                HealthProblem p = kv.Key; Node n = kv.Value;
                bool done = p.Result.Length > 0 && p.Result.IndexOf("fixed", StringComparison.OrdinalIgnoreCase) >= 0;
                string icon = done ? "knx_row_mine" : p.Chosen.Length > 0 ? "knx_row_free" : "knx_row_other";
                n.DisplayIcon = icon; n.SelectedIcon = icon;
                n.SetColumnDisplayText(ColFile, p.FileName);
                n.SetColumnDisplayText(ColKind, p.Usages.Count + " use" + (p.Usages.Count == 1 ? "" : "s"));
                n.SetColumnDisplayText(ColWhere, Path.GetDirectoryName(p.OutsidePath));
                n.SetColumnDisplayText(ColReplace, p.Chosen.Length > 0 ? p.Chosen + (p.Candidates.Count == 1 ? "  (only match)" : "")
                                                 : p.Candidates.Count == 0 ? "No match found - right-click > Browse"
                                                 : p.Candidates.Count + " matches - right-click to choose");
                n.SetColumnDisplayText(ColResult, p.Result);
                foreach (HealthUsage u in p.Usages)
                {
                    Node c;
                    if (!_nodeByUsage.TryGetValue(u, out c)) continue;
                    c.SetColumnDisplayText(ColFile, "");
                    c.SetColumnDisplayText(ColKind, u.Kind);
                    c.SetColumnDisplayText(ColWhere, u.Where);
                    c.SetColumnDisplayText(ColReplace, "");
                    c.SetColumnDisplayText(ColResult, u.Result);
                }
            }
        }

        private HealthProblem ProblemOf(Node node)
        {
            if (node == null) return null;
            HealthProblem p;
            if (_problemByNode.TryGetValue(node.Tag, out p)) return p;
            HealthUsage u;
            if (_usageByNode.TryGetValue(node.Tag, out u))
                foreach (HealthProblem q in _problems) if (q.Usages.Contains(u)) return q;
            return null;
        }

        private void OnMenu(Tree tree, Node node, int column)
        {
            try
            {
                HealthProblem p = ProblemOf(node);
                if (p == null) return;
                TreeListMenu m = tree.CreateMenu();
                for (int i = 0; i < p.Candidates.Count && i < 30; i++)
                    m.AddMenuItem(MenuCandidate + i, (p.Candidates[i] == p.Chosen ? "Using: " : "Use: ") + p.Candidates[i], "knx_row_free");
                if (p.Candidates.Count > 0) m.AddSeparator();
                m.AddMenuItem(MenuBrowse, "Browse for the right file...", "knx_explorer");
                m.AddMenuItem(MenuClear, "Clear choice", "knx_undo_check_out");
                m.AddSeparator();
                m.AddMenuItem(MenuFixThis, "Fix this one", "knx_check_in");
                m.AddMenuItem(MenuCheckOut, "Check out the parts that need changing", "knx_check_out");
                m.AddMenuItem(MenuShowOutside, "Show the outside file in Explorer", "knx_explorer");
                tree.SetMenu(m);
            }
            catch (Exception ex) { Log.Error("Health dialog: menu failed", ex); }
        }

        private void OnMenuSelection(Tree tree, Node node, int id)
        {
            try
            {
                HealthProblem p = ProblemOf(node);
                if (p == null) return;
                if (id >= MenuCandidate) { p.Chosen = p.Candidates[id - MenuCandidate]; p.Result = ""; }
                else if (id == MenuClear) { p.Chosen = ""; }
                else if (id == MenuShowOutside) Drive.ShowInExplorer(p.OutsidePath);
                else if (id == MenuBrowse)
                {
                    string start = p.Candidates.Count > 0 ? Path.GetDirectoryName(p.Candidates[0]) : "";
                    if (start.Length == 0) { List<string> r = HealthCheck.SearchRoots(_s); if (r.Count > 0) start = r[0]; }
                    string picked = Notifier.Invoke(delegate
                    {
                        using (System.Windows.Forms.OpenFileDialog dlg = new System.Windows.Forms.OpenFileDialog())
                        {
                            dlg.Title = "Choose the Kenesto Drive file to use instead of " + p.FileName;
                            dlg.Filter = "NX parts (*.prt)|*.prt";
                            if (start.Length > 0) dlg.InitialDirectory = start;
                            return dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK ? dlg.FileName : "";
                        }
                    });
                    if (picked.Length > 0)
                    {
                        if (!Drive.IsOnKenestoDrive(picked)) AddIn.Info("Health Check", "That file isn't on Kenesto Drive:\n" + picked);
                        else { p.Chosen = picked; if (!p.Candidates.Contains(picked)) p.Candidates.Add(picked); p.Result = ""; }
                    }
                }
                else if (id == MenuCheckOut) { CheckOutParents(new List<HealthProblem>(new HealthProblem[] { p })); return; }
                else if (id == MenuFixThis) FixAll(new List<HealthProblem>(new HealthProblem[] { p }));
                Refresh();
            }
            catch (Exception ex)
            {
                Log.Error("Health dialog: menu action failed", ex);
                AddIn.Info("Health Check", "Something went wrong: " + ex.Message);
            }
        }

        private string OnToolTip(Tree tree, Node node, int column)
        {
            HealthProblem p;
            if (node != null && _problemByNode.TryGetValue(node.Tag, out p))
                return p.OutsidePath + "\n\nRight-click to choose the Kenesto Drive file to use instead, then Fix.";
            HealthUsage u;
            if (node != null && _usageByNode.TryGetValue(node.Tag, out u)) return u.Kind + ": " + u.Where;
            return "";
        }

        private int OnUpdate(UIBlock block)
        {
            try
            {
                string name = block != null ? block.Name : "";
                if (name == _btnRescan.Name || name == _btnIndex.Name) Rescan(name == _btnIndex.Name);
                else if (name == _btnFix.Name)
                {
                    List<HealthProblem> sel = new List<HealthProblem>();
                    foreach (Node n in _tree.GetSelectedNodes()) { HealthProblem p = ProblemOf(n); if (p != null && !sel.Contains(p)) sel.Add(p); }
                    if (sel.Count == 0) foreach (HealthProblem p in _problems) if (p.Chosen.Length > 0) sel.Add(p);
                    if (sel.Count == 0) { AddIn.Info("Health Check", "Choose a replacement for at least one file first (right-click a row)."); return 0; }
                    FixAll(sel);
                    Refresh();
                }
            }
            catch (Exception ex)
            {
                Log.Error("Health dialog: button failed", ex);
                AddIn.Info("Health Check", "Something went wrong: " + ex.Message);
            }
            return 0;
        }

        /// Scans again, keeping the replacements already chosen.
        private void Rescan(bool rebuildIndex)
        {
            Dictionary<string, string> chosen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (HealthProblem p in _problems) if (p.Chosen.Length > 0) chosen[p.OutsidePath] = p.Chosen;
            ScanAll(rebuildIndex);
            foreach (HealthProblem p in _problems) { string c; if (chosen.TryGetValue(p.OutsidePath, out c)) p.Chosen = c; }
            Fill();
            if (_problems.Count == 0) AddIn.Info("Health Check", "All fixed: nothing from outside Kenesto Drive is used any more.");
        }

        private void FixAll(List<HealthProblem> list)
        {
            List<HealthProblem> ready = new List<HealthProblem>();
            List<string> noChoice = new List<string>();
            foreach (HealthProblem p in list) if (p.Chosen.Length > 0) ready.Add(p); else noChoice.Add(p.FileName);
            if (ready.Count == 0) { AddIn.Info("Health Check", "Choose a replacement first (right-click the row)."); return; }

            // Parts that will change must be checked out, or the fix can't be saved.
            List<string> notOut = new List<string>();
            List<BasePart> change = new List<BasePart>();
            foreach (HealthProblem p in ready) foreach (BasePart b in HealthCheck.PartsToChange(p)) if (!change.Contains(b)) change.Add(b);
            List<string> paths = new List<string>();
            foreach (BasePart b in change) { string bp = HealthCheck.SafePath(b); if (Drive.IsOnKenestoDrive(bp)) paths.Add(bp); }
            if (paths.Count > 0)
            {
                Dictionary<string, DriveStatus> st = Notifier.Invoke(delegate { return Drive.GetStatuses(paths, null); });
                foreach (string bp in paths) { DriveStatus d; if (st.TryGetValue(bp, out d) && !d.CheckedOutByMe) notOut.Add(Path.GetFileName(bp)); }
            }
            StringBuilder q = new StringBuilder();
            q.AppendLine("Replace " + ready.Count + " outside file(s) with the chosen Kenesto Drive files?");
            q.AppendLine();
            foreach (HealthProblem p in ready) q.AppendLine("   " + p.FileName + "  ->  " + p.Chosen);
            if (notOut.Count > 0)
            {
                q.AppendLine();
                q.AppendLine("These parts will change but aren't checked out to you, so you won't be able to save the fix until you check them out:");
                foreach (string n in notOut) q.AppendLine("   " + n);
                q.AppendLine("(Right-click > \"Check out the parts that need changing\" first, or continue and check out later.)");
            }
            q.AppendLine();
            q.AppendLine("You can undo this with NX's Undo.");
            if (!AddIn.Ask("Health Check", q.ToString())) return;
            foreach (HealthProblem p in ready) HealthCheck.Fix(_s, p);
            if (noChoice.Count > 0) AddIn.Info("Health Check", "Skipped (no replacement chosen):\n   " + string.Join("\n   ", noChoice.ToArray()));
        }

        private void CheckOutParents(List<HealthProblem> list)
        {
            List<Target> targets = new List<Target>();
            foreach (HealthProblem p in list)
                foreach (BasePart b in HealthCheck.PartsToChange(p))
                {
                    Target t = new Target();
                    t.Path = HealthCheck.SafePath(b); t.Name = b.Leaf; t.Part = b;
                    if (t.Path.Length > 0) targets.Add(t);
                }
            if (targets.Count == 0) { AddIn.Info("Health Check", "Nothing needs checking out for this one."); return; }
            AddIn.RunCheckOut(targets);
            // Checking out can reload parts in NX, so look again.
            Rescan(false);
        }
    }
}
