// FileIndex.cs - finds .prt files on Kenesto Drive by file name (for the health check).
// Walking the drive is slow, so the list is cached for a day in %LOCALAPPDATA%\KenestoNX.
// Runs on the Notifier thread.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace KenestoNX
{
    internal static class FileIndex
    {
        private static Dictionary<string, List<string>> _byName;
        private static string _rootsKey = "";
        private static DateTime _builtAt = DateTime.MinValue;

        public static DateTime BuiltAt { get { return _builtAt; } }

        private static string CacheFile(string key)
        {
            int h = 17;
            foreach (char c in key.ToLowerInvariant()) h = unchecked(h * 31 + c);
            return Path.Combine(Path.GetDirectoryName(Log.FilePath), "file-index-" + ((uint)h).ToString("x8") + ".txt");
        }

        /// Makes sure the index for these folders exists (from cache if younger than a day, unless rebuild).
        public static void Ensure(List<string> roots, bool rebuild, ProgressForm pf)
        {
            string key = string.Join("|", roots.ToArray());
            if (!rebuild && _byName != null && key == _rootsKey && (DateTime.Now - _builtAt).TotalHours < 24) return;
            string cache = CacheFile(key);
            if (!rebuild && File.Exists(cache) && (DateTime.Now - File.GetLastWriteTime(cache)).TotalHours < 24)
            {
                try
                {
                    Load(File.ReadAllLines(cache));
                    _rootsKey = key; _builtAt = File.GetLastWriteTime(cache);
                    Log.Info("File index loaded from cache: " + Count() + " files");
                    return;
                }
                catch (Exception ex) { Log.Error("Could not read file index cache", ex); }
            }

            List<string> files = new List<string>();
            foreach (string r in roots)
            {
                if (!Directory.Exists(r)) { Log.Warn("Search folder not found: " + r); continue; }
                Walk(r, files, pf);
                if (pf != null && pf.Cancelled) break;
            }
            Load(files);
            _rootsKey = key; _builtAt = DateTime.Now;
            try { File.WriteAllLines(cache, files.ToArray()); } catch { }
            Log.Info("File index built: " + files.Count + " .prt files under " + key);
        }

        private static void Walk(string dir, List<string> files, ProgressForm pf)
        {
            Stack<string> todo = new Stack<string>();
            todo.Push(dir);
            int dirs = 0;
            while (todo.Count > 0)
            {
                if (pf != null && pf.Cancelled) return;
                string d = todo.Pop();
                dirs++;
                try { foreach (string f in Directory.GetFiles(d, "*.prt")) files.Add(f); } catch { }
                try { foreach (string s in Directory.GetDirectories(d)) todo.Push(s); } catch { }
                if (pf != null && dirs % 10 == 0)
                    pf.Step("Listing part files on Kenesto Drive... " + files.Count + " found (" + dirs + " folders)\n" + d, dirs % 100, 100);
            }
        }

        private static void Load(IEnumerable<string> files)
        {
            Dictionary<string, List<string>> map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (string f in files)
            {
                if (string.IsNullOrEmpty(f)) continue;
                string name = Path.GetFileName(f);
                List<string> l;
                if (!map.TryGetValue(name, out l)) { l = new List<string>(); map[name] = l; }
                l.Add(f);
            }
            _byName = map;
        }

        public static int Count()
        {
            int n = 0;
            if (_byName != null) foreach (List<string> l in _byName.Values) n += l.Count;
            return n;
        }

        /// Files on Kenesto Drive with this file name (e.g. "bracket.prt").
        public static List<string> Find(string fileName)
        {
            List<string> l;
            if (_byName != null && _byName.TryGetValue(fileName, out l)) return new List<string>(l);
            return new List<string>();
        }
    }

    /// Remembers which files the add-in checked out, across NX sessions (for the reminder).
    internal static class CheckoutLog
    {
        private static readonly object _lock = new object();
        private static string FilePath { get { return Path.Combine(Path.GetDirectoryName(Log.FilePath), "checked-out.txt"); } }

        public static List<string> All()
        {
            lock (_lock)
            {
                List<string> l = new List<string>();
                try { if (File.Exists(FilePath)) foreach (string s in File.ReadAllLines(FilePath)) if (s.Trim().Length > 0) l.Add(s.Trim()); }
                catch { }
                return l;
            }
        }

        public static void Add(string path) { Change(path, true); }
        public static void Remove(string path) { Change(path, false); }

        private static void Change(string path, bool add)
        {
            lock (_lock)
            {
                List<string> l = All();
                l.RemoveAll(delegate (string s) { return string.Equals(s, path, StringComparison.OrdinalIgnoreCase); });
                if (add) l.Add(path);
                try { File.WriteAllLines(FilePath, l.ToArray()); } catch { }
            }
        }
    }
}
