// Support.cs - settings, logging and threading helpers.

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace KenestoNX
{
    /// Settings, stored in KenestoNX.ini next to the "startup" folder.
    internal static class Config
    {
        private static readonly object _lock = new object();
        private static Dictionary<string, string> _values;

        public static string AddInRoot
        {
            get
            {
                string dll = Assembly.GetExecutingAssembly().Location;
                string startup = Path.GetDirectoryName(dll);
                string root = Path.GetDirectoryName(startup);
                return string.IsNullOrEmpty(root) ? startup : root;
            }
        }

        public static string FilePath { get { return Path.Combine(AddInRoot, "KenestoNX.ini"); } }

        private static readonly string[] Defaults = {
            "; Kenesto add-in for NX - settings. Lines starting with ; are comments.",
            "; Your name exactly as Kenesto shows it in 'Checked Out By'. Learned automatically after your first check-out.",
            "MyKenestoName=",
            "; Before checking in a part you just saved, wait up to this many seconds for Drive to show a new version (0 = don't wait).",
            "WaitForUploadSeconds=30",
            "; After clicking a Drive command, wait up to this many seconds for the status to change.",
            "ConfirmSeconds=20",
            "; Warn when you open parts that someone else has checked out or that are not the latest version.",
            "WarnOnOpen=true",
            "; Warn when you start changing a part that you have not checked out.",
            "WarnOnModify=false",
            "; Refresh to Latest also reloads parts with unsaved NX changes when they are not checked out to you",
            "; (those changes can't be saved back anyway). Parts checked out to you are never discarded.",
            "RefreshDiscardsReadOnlyChanges=true",
            "; Extra folders to treat as Kenesto Drive, separated by | (normally not needed: K: is detected by its label).",
            "ExtraDriveRoots=",
            "; Remind you about parts still checked out to you (when NX starts and when you close your last Kenesto part).",
            "CheckOutReminder=true",
            "; Check open parts for newer versions in Kenesto every this many minutes (0 = off).",
            "NewVersionCheckMinutes=15",
            "; Folders the Health Check searches for replacement files, separated by | (empty = the team folder of the displayed part).",
            "SearchRoots=",
            "; Library folders, separated by | (also searched by the Health Check). Found automatically from an 'LRI Libraries' folder.",
            "LibraryRoots=",
            "; Extra library codes as CODE:Name separated by | (added to the built-in ones), e.g. LibraryVendors=SW:Swagelok|PA:Parker",
            "LibraryVendors=",
            "LibraryMaterials=",
            "LibraryTypes=",
            "LibraryPortTypes=",
            "; The vehicles/systems spreadsheet. Empty = Libraries\\Organization\\Vehicles and Systems.csv on Kenesto Drive (or next to the library folder if that doesn't exist).",
            "SystemsFile=",
            "; Show the work part's Kenesto status in NX's status bar (bottom of the window).",
            "StatusLine=true",
            "; Write the internal names of right-click menus to the log (for troubleshooting).",
            "LogContextMenus=true",
        };

        private static void Load()
        {
            if (_values != null) return;
            _values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!File.Exists(FilePath)) File.WriteAllLines(FilePath, Defaults);
            }
            catch (Exception ex) { Log.Error("Could not create settings file " + FilePath, ex); }
            IEnumerable<string> lines = Defaults;
            try { if (File.Exists(FilePath)) lines = File.ReadAllLines(FilePath); } catch { }
            foreach (string d in Defaults) Parse(d);   // defaults first
            foreach (string l in lines) Parse(l);       // then the user's values
        }

        private static void Parse(string line)
        {
            string t = line.Trim();
            if (t.Length == 0 || t.StartsWith(";") || t.StartsWith("#")) return;
            int eq = t.IndexOf('=');
            if (eq <= 0) return;
            _values[t.Substring(0, eq).Trim()] = t.Substring(eq + 1).Trim();
        }

        public static string Get(string key)
        {
            lock (_lock) { Load(); string v; return _values.TryGetValue(key, out v) ? v : ""; }
        }

        public static void Set(string key, string value)
        {
            lock (_lock)
            {
                Load();
                _values[key] = value;
                try
                {
                    List<string> lines = new List<string>(File.Exists(FilePath) ? File.ReadAllLines(FilePath) : Defaults);
                    bool done = false;
                    for (int i = 0; i < lines.Count; i++)
                    {
                        string t = lines[i].Trim();
                        if (t.StartsWith(key + "=", StringComparison.OrdinalIgnoreCase)) { lines[i] = key + "=" + value; done = true; break; }
                    }
                    if (!done) lines.Add(key + "=" + value);
                    File.WriteAllLines(FilePath, lines.ToArray());
                }
                catch (Exception ex) { Log.Error("Could not save setting " + key, ex); }
            }
        }

        public static void Reload() { lock (_lock) { _values = null; } }

        private static int Int(string key, int def) { int v; return int.TryParse(Get(key), out v) ? v : def; }
        private static bool Bool(string key) { string v = Get(key).ToLowerInvariant(); return v == "true" || v == "1" || v == "yes"; }

        public static string MyKenestoName { get { return Get("MyKenestoName"); } }
        public static int WaitForUploadSeconds { get { return Math.Max(0, Int("WaitForUploadSeconds", 30)); } }
        public static int ConfirmSeconds { get { return Math.Max(3, Int("ConfirmSeconds", 20)); } }
        public static bool WarnOnOpen { get { return Bool("WarnOnOpen"); } }
        public static bool WarnOnModify { get { return Bool("WarnOnModify"); } }
        public static bool LogContextMenus { get { return Bool("LogContextMenus"); } }
        public static bool StatusLine { get { return Bool("StatusLine"); } }
        public static bool RefreshDiscardsReadOnlyChanges { get { return Bool("RefreshDiscardsReadOnlyChanges"); } }
        public static bool CheckOutReminder { get { return Bool("CheckOutReminder"); } }
        public static int NewVersionCheckMinutes { get { return Math.Max(0, Int("NewVersionCheckMinutes", 15)); } }

        public static string[] ExtraDriveRoots
        {
            get
            {
                List<string> r = new List<string>();
                foreach (string s in Get("ExtraDriveRoots").Split('|'))
                    if (s.Trim().Length > 0) r.Add(s.Trim());
                return r.ToArray();
            }
        }
    }

    internal static class Log
    {
        private static readonly object _lock = new object();

        public static string FilePath
        {
            get
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KenestoNX");
                try { Directory.CreateDirectory(dir); } catch { }
                return Path.Combine(dir, "KenestoNX.log");
            }
        }

        private static void Write(string level, string msg)
        {
            lock (_lock)
            {
                try
                {
                    string f = FilePath;
                    FileInfo fi = new FileInfo(f);
                    if (fi.Exists && fi.Length > 2 * 1024 * 1024)
                    {
                        string old = f + ".old";
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(f, old);
                    }
                    File.AppendAllText(f, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " [" + level + "] " + msg + Environment.NewLine);
                }
                catch { }
            }
        }

        public static void Info(string msg) { Write("INFO", msg); }
        public static void Warn(string msg) { Write("WARN", msg); }
        public static void Error(string msg, Exception ex) { Write("ERROR", msg + (ex != null ? " :: " + ex : "")); }
    }

    /// Runs a function on a fresh STA thread and waits for it (Windows shell calls need STA).

    /// One long-lived background STA thread with a message loop, for work that must not block NX:
    /// status checks, warning pop-ups and the status window.
    internal static class Notifier
    {
        private static Thread _thread;
        private static Form _host;
        private static readonly ManualResetEvent _ready = new ManualResetEvent(false);
        private static readonly object _lock = new object();

        private static void Ensure()
        {
            lock (_lock)
            {
                if (_thread != null) return;
                _thread = new Thread(delegate ()
                {
                    _host = new Form();
                    _host.ShowInTaskbar = false;
                    _host.FormBorderStyle = FormBorderStyle.None;
                    _host.Opacity = 0;
                    _host.Size = new System.Drawing.Size(1, 1);
                    IntPtr h = _host.Handle; // create the window handle so Invoke works
                    _ready.Set();
                    Application.Run();
                });
                _thread.SetApartmentState(ApartmentState.STA);
                _thread.IsBackground = true;
                _thread.Name = "KenestoNX background";
                _thread.Start();
            }
            _ready.WaitOne();
        }

        public static void Post(Action a)
        {
            Ensure();
            _host.BeginInvoke((MethodInvoker)delegate
            {
                try { a(); }
                catch (Exception ex) { Log.Error("Background task failed", ex); }
            });
        }

        /// Runs work on the background thread and waits for the result.
        /// Never call NX Open from inside the function: NX is waiting.
        public static T Invoke<T>(Func<T> f)
        {
            Ensure();
            T result = default(T);
            Exception failure = null;
            _host.Invoke((MethodInvoker)delegate
            {
                try { result = f(); }
                catch (Exception ex) { failure = ex; }
            });
            if (failure != null) throw new Exception(failure.Message, failure);
            return result;
        }

        private static readonly Dictionary<string, System.Windows.Forms.Timer> _timers = new Dictionary<string, System.Windows.Forms.Timer>();

        /// Runs the action once, 'ms' after the last call with the same key (groups bursts of events).
        public static void Debounce(string key, int ms, Action a)
        {
            Post(delegate
            {
                System.Windows.Forms.Timer t;
                if (!_timers.TryGetValue(key, out t))
                {
                    t = new System.Windows.Forms.Timer();
                    _timers[key] = t;
                }
                t.Stop();
                t.Interval = ms;
                t.Tag = a;
                t.Tick -= OnTick;
                t.Tick += OnTick;
                t.Start();
            });
        }

        private static void OnTick(object sender, EventArgs e)
        {
            System.Windows.Forms.Timer t = (System.Windows.Forms.Timer)sender;
            t.Stop();
            Action a = t.Tag as Action;
            if (a == null) return;
            try { a(); } catch (Exception ex) { Log.Error("Background task failed", ex); }
        }
    }
}
