// Drive.cs - talks to Kenesto Drive the same way Windows Explorer does:
//   * reads the hover tooltip Drive provides (version, checked out by, ...)
//   * triggers items in Drive's right-click menu (Check Out, Check In, ...)
//   * asks Windows to refresh folders (same as Explorer's refresh button)
// All methods here must run on an STA thread (see Notifier).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace KenestoNX
{
    internal class DriveStatus
    {
        public string Path;
        public bool Available;            // Drive answered with a tooltip
        public string Version = "";       // e.g. "1 (Latest)"
        public int VersionNumber = -1;
        public bool? IsLatest;            // null = Drive did not say
        public string Owner = "";
        public string CheckedOutBy = "";
        public string LockedBy = "";
        public string Category = "";
        public string IsCached = "";
        public string Identifier = "";
        public string Raw = "";

        public bool IsCheckedOut { get { return CheckedOutBy.Length > 0; } }

        public bool CheckedOutByMe
        {
            get
            {
                string me = Config.MyKenestoName;
                return IsCheckedOut && me.Length > 0 && string.Equals(CheckedOutBy, me, StringComparison.OrdinalIgnoreCase);
            }
        }

        public bool CheckedOutByOther
        {
            get
            {
                string me = Config.MyKenestoName;
                return IsCheckedOut && me.Length > 0 && !string.Equals(CheckedOutBy, me, StringComparison.OrdinalIgnoreCase);
            }
        }

        public string Summary()
        {
            if (!Available) return "no Kenesto information (is Kenesto Drive running?)";
            List<string> parts = new List<string>();
            if (Version.Length > 0) parts.Add("version " + Version);
            parts.Add(IsCheckedOut ? "checked out by " + CheckedOutBy : "not checked out");
            if (LockedBy.Length > 0) parts.Add("locked by " + LockedBy);
            return string.Join(", ", parts.ToArray());
        }
    }

    internal static class Drive
    {
        // ------------------------------------------------------------------ status

        private static readonly Dictionary<string, bool> _driveCache = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        /// True when the file is on a Kenesto Drive volume (or under a root set in the settings file).
        public static bool IsOnKenestoDrive(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            foreach (string root in Config.ExtraDriveRoots)
                if (path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return true;
            string r;
            try { r = System.IO.Path.GetPathRoot(path); } catch { return false; }
            if (string.IsNullOrEmpty(r)) return false;
            lock (_driveCache)
            {
                bool k;
                if (_driveCache.TryGetValue(r, out k)) return k;
                k = false;
                try
                {
                    DriveInfo d = new DriveInfo(r);
                    if (d.IsReady && d.VolumeLabel.IndexOf("kenesto", StringComparison.OrdinalIgnoreCase) >= 0) k = true;
                }
                catch { }
                _driveCache[r] = k;
                return k;
            }
        }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int GetInfoTipFn(IntPtr self, uint flags, out IntPtr tip);

        private static readonly Dictionary<string, KeyValuePair<DateTime, DriveStatus>> _cache =
            new Dictionary<string, KeyValuePair<DateTime, DriveStatus>>(StringComparer.OrdinalIgnoreCase);

        /// The last status read for this file, if it is younger than maxAgeSeconds; otherwise null.
        public static DriveStatus Cached(string path, int maxAgeSeconds)
        {
            lock (_cache)
            {
                KeyValuePair<DateTime, DriveStatus> e;
                if (_cache.TryGetValue(path, out e) && (DateTime.Now - e.Key).TotalSeconds <= maxAgeSeconds) return e.Value;
            }
            return null;
        }

        /// Reads many files' status using a few threads at once (each needs its own STA thread).
        public static Dictionary<string, DriveStatus> GetStatuses(IList<string> paths, Action<int, int> progress)
        {
            Dictionary<string, DriveStatus> result = new Dictionary<string, DriveStatus>(StringComparer.OrdinalIgnoreCase);
            object gate = new object();
            int next = 0, done = 0;
            int workers = Math.Max(1, Math.Min(4, paths.Count));
            List<Thread> threads = new List<Thread>();
            for (int w = 0; w < workers; w++)
            {
                Thread t = new Thread(delegate ()
                {
                    while (true)
                    {
                        int i;
                        lock (gate) { if (next >= paths.Count) return; i = next++; }
                        DriveStatus st;
                        try { st = GetStatus(paths[i]); }
                        catch (Exception ex) { Log.Error("Status read failed for " + paths[i], ex); st = new DriveStatus(); st.Path = paths[i]; }
                        lock (gate) { result[paths[i]] = st; done++; }
                    }
                });
                t.SetApartmentState(ApartmentState.STA);
                t.IsBackground = true;
                t.Start();
                threads.Add(t);
            }
            while (true)
            {
                bool alive = false;
                foreach (Thread t in threads) if (t.IsAlive) { alive = true; break; }
                int d; lock (gate) d = done;
                if (progress != null) progress(d, paths.Count);
                if (!alive) break;
                Thread.Sleep(60);
            }
            return result;
        }

        /// Reads Drive's hover tooltip for a file and parses it.
        public static DriveStatus GetStatus(string path)
        {
            DriveStatus st = ReadStatus(path);
            if (st.Available) lock (_cache) _cache[path] = new KeyValuePair<DateTime, DriveStatus>(DateTime.Now, st);
            return st;
        }

        private static DriveStatus ReadStatus(string path)
        {
            DriveStatus st = new DriveStatus();
            st.Path = path;
            string err;
            IntPtr qi = ShellObjects.GetUIObjectPtr(path, ShellObjects.IID_IQueryInfo, IntPtr.Zero, out err);
            if (qi == IntPtr.Zero)
            {
                Log.Info("Status: no tooltip object for " + path + " (" + err + ")");
                return st;
            }
            try
            {
                // Kenesto's handler is a .NET object; inside NX (also .NET) a normal interface
                // cast fails, so call the COM function table directly. Slot 3 = GetInfoTip.
                IntPtr vtable = Marshal.ReadIntPtr(qi);
                GetInfoTipFn fn = (GetInfoTipFn)Marshal.GetDelegateForFunctionPointer(
                    Marshal.ReadIntPtr(vtable, 3 * IntPtr.Size), typeof(GetInfoTipFn));
                IntPtr tip;
                int hr = fn(qi, 0, out tip);
                string text = tip != IntPtr.Zero ? Marshal.PtrToStringUni(tip) : null;
                if (tip != IntPtr.Zero) Marshal.FreeCoTaskMem(tip);
                if (hr != 0 || string.IsNullOrEmpty(text)) return st;
                Parse(st, text);
            }
            catch (Exception ex)
            {
                Log.Error("Status: reading tooltip failed for " + path, ex);
            }
            finally { Marshal.Release(qi); }
            return st;
        }

        private static void Parse(DriveStatus st, string text)
        {
            st.Raw = text;
            foreach (string rawLine in text.Replace("\r", "").Split('\n'))
            {
                string line = rawLine.Trim();
                int colon = line.IndexOf(':');
                if (colon <= 0) continue;
                string key = line.Substring(0, colon).Trim().ToLowerInvariant().Replace(" ", "");
                string val = line.Substring(colon + 1).Trim();
                switch (key)
                {
                    case "version":
                        st.Available = true;
                        st.Version = val;
                        int n = 0, i = 0;
                        while (i < val.Length && char.IsDigit(val[i])) { n = n * 10 + (val[i] - '0'); i++; }
                        if (i > 0) st.VersionNumber = n;
                        if (val.IndexOf("latest", StringComparison.OrdinalIgnoreCase) >= 0) st.IsLatest = true;
                        else if (val.IndexOf("(", StringComparison.Ordinal) >= 0) st.IsLatest = false;
                        break;
                    case "owner": st.Available = true; st.Owner = val; break;
                    case "checkedoutby": st.Available = true; st.CheckedOutBy = val; break;
                    case "lockedby": st.Available = true; st.LockedBy = val; break;
                    case "category": st.Category = val; break;
                    case "iscached": st.IsCached = val; break;
                    case "identifier": st.Identifier = val; break;
                    case "name": st.Available = true; break;
                }
            }
        }

        // ------------------------------------------------------------------ menu

        /// Lists the labels in the "Kenesto" submenu of the file's right-click menu.
        public static List<string> KenestoMenuItems(string path, IntPtr owner)
        {
            List<string> items = new List<string>();
            using (ShellMenu m = ShellMenu.Open(path, owner))
            {
                if (m == null) return items;
                IntPtr sub = m.FindSubmenu("Kenesto");
                if (sub != IntPtr.Zero) items.AddRange(m.Labels(sub));
            }
            return items;
        }

        /// Triggers the first matching item in the file's "Kenesto" right-click submenu.
        /// Returns the label that was clicked, or null (with a reason) if none matched.
        public static string InvokeKenestoItem(string path, IntPtr owner, out string error, params string[] candidateLabels)
        {
            error = null;
            using (ShellMenu m = ShellMenu.Open(path, owner))
            {
                if (m == null) { error = "Windows could not build the right-click menu for this file."; return null; }
                IntPtr sub = m.FindSubmenu("Kenesto");
                if (sub == IntPtr.Zero) { error = "The file's right-click menu has no Kenesto section (is it on Kenesto Drive, and is Drive running?)."; return null; }
                foreach (string label in candidateLabels)
                {
                    uint id = m.FindItem(sub, label);
                    if (id == 0) continue;
                    Log.Info("Invoking Kenesto menu item '" + label + "' on " + path);
                    int hr = m.Invoke(id, owner);
                    if (hr != 0) { error = "Kenesto Drive refused '" + label + "' (code 0x" + hr.ToString("X8") + ")."; return null; }
                    return label;
                }
                error = "Kenesto's menu for this file has no '" + string.Join("' or '", candidateLabels) +
                        "' item. Items available: " + string.Join(", ", m.Labels(sub).ToArray());
                return null;
            }
        }

        // ------------------------------------------------------------------ refresh

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern void SHChangeNotify(int wEventId, uint uFlags, string dwItem1, IntPtr dwItem2);

        private const int SHCNE_UPDATEDIR = 0x00001000, SHCNE_UPDATEITEM = 0x00002000;
        private const uint SHCNF_PATHW = 0x0005, SHCNF_FLUSH = 0x1000;

        /// Does what Explorer's refresh button does for the given files' folders.
        public static void RefreshFolders(IEnumerable<string> files)
        {
            HashSet<string> folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string f in files)
            {
                string d = System.IO.Path.GetDirectoryName(f);
                if (!string.IsNullOrEmpty(d)) folders.Add(d);
            }
            foreach (string folder in folders)
            {
                try
                {
                    SHChangeNotify(SHCNE_UPDATEDIR, SHCNF_PATHW | SHCNF_FLUSH, folder, IntPtr.Zero);
                    // Re-reading the folder makes Drive's virtual file system fetch a fresh listing.
                    foreach (string f in Directory.GetFiles(folder))
                        SHChangeNotify(SHCNE_UPDATEITEM, SHCNF_PATHW, f, IntPtr.Zero);
                }
                catch (Exception ex) { Log.Error("Refresh failed for folder " + folder, ex); }
            }
        }

        public static void ShowInExplorer(string path)
        {
            try { Process.Start("explorer.exe", "/select,\"" + path + "\""); }
            catch (Exception ex) { Log.Error("Could not open Explorer for " + path, ex); }
        }
    }

    // ---------------------------------------------------------------------- shell plumbing

    internal static class ShellObjects
    {
        [ComImport, Guid("000214E6-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IShellFolder
        {
            [PreserveSig] int ParseDisplayName(IntPtr hwnd, IntPtr pbc, [MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr pchEaten, out IntPtr ppidl, IntPtr pdwAttributes);
            [PreserveSig] int EnumObjects(IntPtr hwnd, int grfFlags, out IntPtr ppenum);
            [PreserveSig] int BindToObject(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);
            [PreserveSig] int BindToStorage(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);
            [PreserveSig] int CompareIDs(IntPtr lParam, IntPtr pidl1, IntPtr pidl2);
            [PreserveSig] int CreateViewObject(IntPtr hwndOwner, ref Guid riid, out IntPtr ppv);
            [PreserveSig] int GetAttributesOf(uint cidl, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] apidl, ref uint rgfInOut);
            [PreserveSig] int GetUIObjectOf(IntPtr hwndOwner, uint cidl, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] apidl, ref Guid riid, IntPtr rgfReserved, out IntPtr ppv);
            [PreserveSig] int GetDisplayNameOf(IntPtr pidl, uint uFlags, IntPtr pName);
            [PreserveSig] int SetNameOf(IntPtr hwnd, IntPtr pidl, [MarshalAs(UnmanagedType.LPWStr)] string name, uint uFlags, out IntPtr ppidlOut);
        }

        internal static readonly Guid IID_IQueryInfo = new Guid("00021500-0000-0000-C000-000000000046");
        internal static readonly Guid IID_IContextMenu = new Guid("000214E4-0000-0000-C000-000000000046");

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHParseDisplayName(string name, IntPtr bindCtx, out IntPtr pidl, uint sfgaoIn, out uint sfgaoOut);

        [DllImport("shell32.dll")]
        private static extern int SHBindToParent(IntPtr pidl, ref Guid riid, out IntPtr ppv, out IntPtr ppidlLast);

        /// Returns a raw COM pointer (caller must Marshal.Release) to a shell UI object for a file.
        internal static IntPtr GetUIObjectPtr(string path, Guid iid, IntPtr owner, out string error)
        {
            error = null;
            IntPtr pidl = IntPtr.Zero, folderPtr = IntPtr.Zero, objPtr = IntPtr.Zero;
            IShellFolder folder = null;
            try
            {
                uint dummy;
                int hr = SHParseDisplayName(path, IntPtr.Zero, out pidl, 0, out dummy);
                if (hr != 0) { error = "SHParseDisplayName 0x" + hr.ToString("X8"); return IntPtr.Zero; }
                Guid iidFolder = typeof(IShellFolder).GUID;
                IntPtr child;
                hr = SHBindToParent(pidl, ref iidFolder, out folderPtr, out child);
                if (hr != 0) { error = "SHBindToParent 0x" + hr.ToString("X8"); return IntPtr.Zero; }
                folder = (IShellFolder)Marshal.GetObjectForIUnknown(folderPtr);
                hr = folder.GetUIObjectOf(owner, 1, new IntPtr[] { child }, ref iid, IntPtr.Zero, out objPtr);
                if (hr != 0) { error = "GetUIObjectOf 0x" + hr.ToString("X8"); return IntPtr.Zero; }
                return objPtr;
            }
            finally
            {
                if (folder != null && Marshal.IsComObject(folder)) Marshal.ReleaseComObject(folder);
                if (folderPtr != IntPtr.Zero) Marshal.Release(folderPtr);
                if (pidl != IntPtr.Zero) Marshal.FreeCoTaskMem(pidl);
            }
        }
    }

    /// A file's Explorer right-click menu, built once so items can be found and clicked.
    internal sealed class ShellMenu : IDisposable
    {
        [ComImport, Guid("000214E4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IContextMenu
        {
            [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);
            [PreserveSig] int InvokeCommand(IntPtr pici);
            [PreserveSig] int GetCommandString(UIntPtr idCmd, uint uType, IntPtr pReserved, IntPtr pszName, uint cchMax);
        }

        [ComImport, Guid("000214F4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IContextMenu2
        {
            [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);
            [PreserveSig] int InvokeCommand(IntPtr pici);
            [PreserveSig] int GetCommandString(UIntPtr idCmd, uint uType, IntPtr pReserved, IntPtr pszName, uint cchMax);
            [PreserveSig] int HandleMenuMsg(uint uMsg, IntPtr wParam, IntPtr lParam);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct CMINVOKECOMMANDINFO
        {
            public int cbSize;
            public uint fMask;
            public IntPtr hwnd;
            public IntPtr lpVerb;
            public IntPtr lpParameters;
            public IntPtr lpDirectory;
            public int nShow;
            public uint dwHotKey;
            public IntPtr hIcon;
        }

        [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
        [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr hMenu);
        [DllImport("user32.dll")] private static extern int GetMenuItemCount(IntPtr hMenu);
        [DllImport("user32.dll")] private static extern uint GetMenuItemID(IntPtr hMenu, int pos);
        [DllImport("user32.dll")] private static extern IntPtr GetSubMenu(IntPtr hMenu, int pos);
        [DllImport("user32.dll")] private static extern uint GetMenuState(IntPtr hMenu, uint id, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetMenuString(IntPtr hMenu, uint id, StringBuilder text, int max, uint flags);

        private const uint MF_BYPOSITION = 0x400, MF_SEPARATOR = 0x800, MF_GRAYED = 0x1, MF_DISABLED = 0x2;
        private const uint ID_FIRST = 1, ID_LAST = 0x7FFF, WM_INITMENUPOPUP = 0x117;

        private object _obj;
        private IContextMenu _cm;
        private IContextMenu2 _cm2;
        private IntPtr _menu;

        private ShellMenu() { }

        public static ShellMenu Open(string path, IntPtr owner)
        {
            string err;
            IntPtr p = ShellObjects.GetUIObjectPtr(path, ShellObjects.IID_IContextMenu, owner, out err);
            if (p == IntPtr.Zero) { Log.Info("Menu: " + err + " for " + path); return null; }
            ShellMenu m = new ShellMenu();
            try
            {
                m._obj = Marshal.GetObjectForIUnknown(p);
                m._cm = (IContextMenu)m._obj;
                m._cm2 = m._obj as IContextMenu2;
                m._menu = CreatePopupMenu();
                int hr = m._cm.QueryContextMenu(m._menu, 0, ID_FIRST, ID_LAST, 0);
                if (hr < 0) { Log.Info("Menu: QueryContextMenu 0x" + hr.ToString("X8")); m.Dispose(); return null; }
                return m;
            }
            catch (Exception ex)
            {
                Log.Error("Menu: could not build menu for " + path, ex);
                m.Dispose();
                return null;
            }
            finally { Marshal.Release(p); }
        }

        internal static string Normalize(string s)
        {
            if (s == null) return "";
            s = s.Replace("&", "").Trim();
            while (s.EndsWith(".")) s = s.Substring(0, s.Length - 1).TrimEnd();
            int tab = s.IndexOf('\t');
            if (tab >= 0) s = s.Substring(0, tab);
            return s.Replace(" ", "").Replace("-", "").ToLowerInvariant();
        }

        private string Label(IntPtr menu, int pos)
        {
            StringBuilder sb = new StringBuilder(512);
            GetMenuString(menu, (uint)pos, sb, sb.Capacity, MF_BYPOSITION);
            return sb.ToString();
        }

        private void Init(IntPtr sub, int pos)
        {
            if (_cm2 != null) { try { _cm2.HandleMenuMsg(WM_INITMENUPOPUP, sub, new IntPtr(pos)); } catch { } }
        }

        public IntPtr FindSubmenu(string label)
        {
            string want = Normalize(label);
            int n = GetMenuItemCount(_menu);
            for (int i = 0; i < n; i++)
            {
                IntPtr sub = GetSubMenu(_menu, i);
                if (sub == IntPtr.Zero) continue;
                if (Normalize(Label(_menu, i)) == want) { Init(sub, i); return sub; }
            }
            return IntPtr.Zero;
        }

        /// Returns the command id of an enabled item with this label, or 0.
        public uint FindItem(IntPtr menu, string label)
        {
            string want = Normalize(label);
            int n = GetMenuItemCount(menu);
            for (int i = 0; i < n; i++)
            {
                if (GetSubMenu(menu, i) != IntPtr.Zero) continue;
                uint state = GetMenuState(menu, (uint)i, MF_BYPOSITION);
                if ((state & MF_SEPARATOR) != 0) continue;
                if (Normalize(Label(menu, i)) != want) continue;
                if ((state & (MF_GRAYED | MF_DISABLED)) != 0) return 0;
                uint id = GetMenuItemID(menu, i);
                if (id == 0xFFFFFFFF || id < ID_FIRST || id > ID_LAST) return 0;
                return id;
            }
            return 0;
        }

        public List<string> Labels(IntPtr menu)
        {
            List<string> list = new List<string>();
            int n = GetMenuItemCount(menu);
            for (int i = 0; i < n; i++)
            {
                uint state = GetMenuState(menu, (uint)i, MF_BYPOSITION);
                if ((state & MF_SEPARATOR) != 0 && GetSubMenu(menu, i) == IntPtr.Zero) continue;
                string l = Label(menu, i).Replace("&", "").Trim();
                if (l.Length > 0) list.Add(l);
            }
            return list;
        }

        public int Invoke(uint id, IntPtr owner)
        {
            CMINVOKECOMMANDINFO ci = new CMINVOKECOMMANDINFO();
            ci.cbSize = Marshal.SizeOf(typeof(CMINVOKECOMMANDINFO));
            ci.hwnd = owner;
            ci.lpVerb = new IntPtr((int)(id - ID_FIRST)); // command offset, not a string
            ci.nShow = 1; // SW_SHOWNORMAL
            IntPtr p = Marshal.AllocHGlobal(ci.cbSize);
            try
            {
                Marshal.StructureToPtr(ci, p, false);
                return _cm.InvokeCommand(p);
            }
            finally { Marshal.FreeHGlobal(p); }
        }

        public void Dispose()
        {
            if (_menu != IntPtr.Zero) { DestroyMenu(_menu); _menu = IntPtr.Zero; }
            if (_obj != null && Marshal.IsComObject(_obj)) Marshal.ReleaseComObject(_obj);
            _obj = null; _cm = null; _cm2 = null;
        }
    }
}
