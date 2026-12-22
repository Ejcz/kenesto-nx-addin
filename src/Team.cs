// Team.cs - forgotten check-out reminder and the background newer-version check.
// Both run on the Notifier thread and never call NX Open.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace KenestoNX
{
    internal static class Reminder
    {
        private static bool _showing;

        /// Files in the library folders that could be checked out to you: the spreadsheets and the vehicles/systems
        /// list always; every library part too when opened from the menu (that takes longer).
        private static List<string> LibraryFiles(bool allParts)
        {
            List<string> l = new List<string>();
            try
            {
                string sys = SystemsList.Path_;
                if (sys.Length > 0 && File.Exists(sys) && Drive.IsOnKenestoDrive(sys)) l.Add(sys);
                foreach (string root in LibraryStore.Roots())
                {
                    if (!Directory.Exists(root) || !Drive.IsOnKenestoDrive(root)) continue;
                    foreach (string f in Directory.GetFiles(root, "*.*", SearchOption.AllDirectories))
                    {
                        string ext = Path.GetExtension(f).ToLowerInvariant();
                        if (ext == ".xlsx" || ext == ".csv" || (allParts && ext == ".prt")) l.Add(f);
                    }
                }
            }
            catch (Exception ex) { Log.Error("My Check-Outs: listing library files", ex); }
            return l;
        }

        /// Lists parts still checked out to you. manual = opened from the menu (always shows a result).
        public static void Show(bool manual)
        {
            if (_showing) return;
            if (Config.MyKenestoName.Length == 0)
            {
                if (manual) MessageBox.Show("The add-in doesn't know your Kenesto name yet. Check something out once, then try again.", "Kenesto");
                return;
            }
            List<string> paths = CheckoutLog.All();
            lock (AddIn.OpenKenestoParts) foreach (string p in AddIn.OpenKenestoParts) if (!paths.Contains(p)) paths.Add(p);
            foreach (string p in LibraryFiles(manual)) if (!paths.Contains(p)) paths.Add(p);
            if (paths.Count == 0)
            {
                if (manual) MessageBox.Show("Nothing is checked out to you through the add-in.", "Kenesto");
                return;
            }

            ProgressForm pf = manual ? new ProgressForm("My Check-Outs") : null;
            if (pf != null) pf.Show();
            Dictionary<string, DriveStatus> st;
            try
            {
                st = Drive.GetStatuses(paths, delegate (int d, int n) { if (pf != null) pf.Step("Reading Kenesto status... " + d + " of " + n, d, n); });
            }
            finally { if (pf != null) pf.Close(); }

            List<string> mine = new List<string>();
            foreach (string p in paths)
            {
                DriveStatus s;
                if (!st.TryGetValue(p, out s) || !s.Available) continue;
                if (s.CheckedOutByMe) mine.Add(p);
                else CheckoutLog.Remove(p);   // checked in elsewhere: forget it
            }
            if (!manual)
            {
                // Don't nag about parts that are open in NX right now.
                lock (AddIn.OpenKenestoParts) mine.RemoveAll(delegate (string p) { return AddIn.OpenKenestoParts.Contains(p); });
            }
            if (mine.Count == 0)
            {
                if (manual) MessageBox.Show("Nothing is checked out to you.", "Kenesto");
                return;
            }
            _showing = true;
            ReminderForm f = new ReminderForm(mine, manual);
            f.FormClosed += delegate { _showing = false; };
            f.Show();
        }
    }

    internal class ReminderForm : ScaledForm
    {
        private readonly CheckedListBox _list;
        private readonly Label _info;
        private readonly List<string> _paths;

        public ReminderForm(List<string> paths, bool manual)
        {
            _paths = paths;
            Text = "Kenesto - Parts checked out to you";
            Width = 720; Height = 440;
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            Font = new Font("Segoe UI", 9.5f);

            Label head = new Label();
            head.Dock = DockStyle.Top; head.Height = 58; head.Padding = new Padding(10, 10, 10, 0);
            head.Text = (manual ? "" : "Reminder: ") + "these parts are still checked out to you, so teammates can't edit them.\n" +
                        "Check in the ones you're done with, or undo the check-out if you didn't change them.";

            _list = new CheckedListBox();
            _list.Dock = DockStyle.Fill; _list.CheckOnClick = true; _list.IntegralHeight = false;
            foreach (string p in paths) _list.Items.Add(Path.GetFileName(p) + "      " + Path.GetDirectoryName(p), true);

            _info = new Label();
            _info.Dock = DockStyle.Bottom; _info.Height = 24; _info.Padding = new Padding(10, 4, 0, 0);

            FlowLayoutPanel bar = new FlowLayoutPanel();
            bar.Dock = DockStyle.Bottom; bar.Height = 44; bar.Padding = new Padding(8);
            Button checkIn = new Button(); checkIn.Text = "Check In selected"; checkIn.AutoSize = true;
            checkIn.Click += delegate { Run(true); };
            Button undo = new Button(); undo.Text = "Undo check-out of selected"; undo.AutoSize = true;
            undo.Click += delegate { Run(false); };
            Button keep = new Button(); keep.Text = "Keep checked out"; keep.AutoSize = true;
            keep.Click += delegate { Close(); };
            bar.Controls.Add(checkIn); bar.Controls.Add(undo); bar.Controls.Add(keep);

            Controls.Add(_list); Controls.Add(head); Controls.Add(_info); Controls.Add(bar);
            Shown += delegate { Front.Bring(this); };
        }

        private void Run(bool checkIn)
        {
            List<string> sel = new List<string>();
            for (int i = 0; i < _list.Items.Count; i++) if (_list.GetItemChecked(i)) sel.Add(_paths[i]);
            if (sel.Count == 0) return;
            if (!checkIn && MessageBox.Show(this, "Undo the check-out of " + sel.Count + " part(s)? Changes saved since checking out will be lost.",
                                             Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            Enabled = false;
            StringBuilder ok = new StringBuilder(), bad = new StringBuilder();
            foreach (string p in sel)
            {
                _info.Text = (checkIn ? "Checking in " : "Undoing check-out of ") + Path.GetFileName(p) + "...";
                Application.DoEvents();
                string err;
                string used = checkIn
                    ? Drive.InvokeKenestoItem(p, Handle, out err, "Check In")
                    : Drive.InvokeKenestoItem(p, Handle, out err, "Undo Check Out", "Discard Check Out", "Cancel Check Out", "Undo Checkout", "Discard Checkout", "Release Check Out");
                if (used == null) { bad.AppendLine(Path.GetFileName(p) + ": " + err); continue; }
                DriveStatus s = Drive.GetStatus(p);
                DateTime end = DateTime.Now.AddSeconds(Config.ConfirmSeconds);
                while (s.IsCheckedOut && DateTime.Now < end) { Application.DoEvents(); System.Threading.Thread.Sleep(600); s = Drive.GetStatus(p); }
                if (s.IsCheckedOut) bad.AppendLine(Path.GetFileName(p) + ": still checked out after " + Config.ConfirmSeconds + " s");
                else { ok.AppendLine(Path.GetFileName(p)); CheckoutLog.Remove(p); }
            }
            Enabled = true;
            _info.Text = "";
            MessageBox.Show(this, (ok.Length > 0 ? (checkIn ? "Checked in:\n" : "Check-out undone:\n") + ok + "\n" : "") +
                                  (bad.Length > 0 ? "Problems:\n" + bad : ""), Text, MessageBoxButtons.OK,
                            bad.Length > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
            if (bad.Length == 0) Close();
        }
    }

    /// Every few minutes, checks whether open parts have newer versions in Kenesto.
    internal static class VersionWatch
    {
        private static Timer _timer;
        private static DateTime _last = DateTime.Now;
        private static readonly HashSet<string> _alerted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static bool _busy;

        public static void Start()
        {
            if (_timer != null) return;
            _timer = new Timer();
            _timer.Interval = 60000;   // look at the setting once a minute
            _timer.Tick += delegate { Tick(); };
            _timer.Start();
        }

        private static void Tick()
        {
            int minutes = Config.NewVersionCheckMinutes;
            if (minutes <= 0 || _busy || (DateTime.Now - _last).TotalMinutes < minutes) return;
            _last = DateTime.Now;
            List<string> paths;
            lock (AddIn.OpenKenestoParts) paths = new List<string>(AddIn.OpenKenestoParts);
            if (paths.Count == 0) return;
            _busy = true;
            try
            {
                Dictionary<string, DriveStatus> st = Drive.GetStatuses(paths, null);
                List<string> lines = new List<string>();
                foreach (string p in paths)
                {
                    DriveStatus s;
                    if (!st.TryGetValue(p, out s) || !s.Available) continue;
                    bool newerInKenesto = s.IsLatest == false;
                    bool newerOnDisk = AddIn.KnownChangedSinceLoad(p);
                    if (!newerInKenesto && !newerOnDisk) continue;
                    string key = p + "|" + s.Version + "|" + newerOnDisk;
                    if (!_alerted.Add(key)) continue;
                    lines.Add(Path.GetFileName(p) + (newerInKenesto ? "  -  Kenesto has a newer version than " + s.Version
                                                                    : "  -  a newer copy is on K: than the one open in NX"));
                }
                if (lines.Count == 0) return;
                Log.Info("Newer versions available for " + lines.Count + " open part(s)");
                string msg = "Teammates have checked in newer versions of parts you have open:\r\n\r\n   " +
                             string.Join("\r\n   ", lines.ToArray()) +
                             "\r\n\r\nUse Kenesto > Refresh to Latest (or Force Refresh All) to load them." +
                             "\r\n\r\nTo turn these alerts off, set NewVersionCheckMinutes=0 in Kenesto > Settings.";
                new WarningForm("Newer versions available", msg, null).Show();
            }
            catch (Exception ex) { Log.Error("Newer-version check failed", ex); }
            finally { _busy = false; }
        }
    }
}
