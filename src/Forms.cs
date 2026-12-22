// Forms.cs - small windows used by the add-in. All of them run on the Notifier thread.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace KenestoNX
{
    internal static class Front
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        public static void Bring(Form f)
        {
            try
            {
                if (f.WindowState == FormWindowState.Minimized) f.WindowState = FormWindowState.Normal;
                f.BringToFront();
                f.Activate();
                SetForegroundWindow(f.Handle);
            }
            catch { }
        }
    }


    /// High-DPI: NX lets Windows draw text at the screen's real size but WinForms still lays out in 96-dpi pixels,
    /// so labels and buttons get cut off. Measure how big the text really is and scale the layout by that much.
    /// Base for the add-in's windows: scales the layout to the screen's text size when it's first shown.
    internal class ScaledForm : Form
    {
        protected override void OnLoad(EventArgs e)
        {
            UiScale.Apply(this);
            base.OnLoad(e);
        }
    }

    internal static class UiScale
    {
        public static float Factor(Control c)
        {
            try
            {
                float expected = c.Font.GetHeight(96f);
                float actual = TextRenderer.MeasureText("Mg", c.Font).Height;
                float f = actual / expected;
                return f < 1.1f ? 1f : Math.Min(f, 3f);
            }
            catch { return 1f; }
        }

        /// Call at the end of a form's constructor, after the controls are laid out at 96 dpi.
        public static void Apply(Form form)
        {
            float f = Factor(form);
            if (f == 1f) return;
            form.Scale(new System.Drawing.SizeF(f, f));
            ScaleGrids(form, f);
            // keep it on screen and centred
            Rectangle wa = Screen.FromControl(form).WorkingArea;
            if (form.Width > wa.Width) form.Width = wa.Width;
            if (form.Height > wa.Height) form.Height = wa.Height;
            if (form.StartPosition == FormStartPosition.CenterScreen || form.StartPosition == FormStartPosition.CenterParent)
                form.Location = new Point(wa.Left + (wa.Width - form.Width) / 2, wa.Top + (wa.Height - form.Height) / 2);
        }

        private static void ScaleGrids(Control parent, float f)
        {
            foreach (Control c in parent.Controls)
            {
                DataGridView g = c as DataGridView;
                if (g != null)
                {
                    foreach (DataGridViewColumn col in g.Columns) col.Width = (int)(col.Width * f);
                    g.RowTemplate.Height = (int)(g.RowTemplate.Height * f);
                    foreach (DataGridViewRow row in g.Rows) row.Height = (int)(row.Height * f);
                    g.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
                }
                ScaleGrids(c, f);
            }
        }
    }

    internal class ProgressForm : ScaledForm
    {
        private readonly Label _label;
        private readonly ProgressBar _bar;
        private readonly Button _skip;
        public volatile bool Cancelled;
        public volatile bool SkipRequested;

        public ProgressForm(string title)
        {
            Text = "Kenesto - " + title;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            ShowInTaskbar = false;
            ClientSize = new Size(520, 130);

            _label = new Label();
            _label.SetBounds(12, 12, 496, 48);
            _label.Text = "Working...";
            _bar = new ProgressBar();
            _bar.SetBounds(12, 64, 496, 18);
            _bar.Style = ProgressBarStyle.Continuous;

            _skip = new Button();
            _skip.Text = "Check in now";
            _skip.SetBounds(296, 94, 120, 26);
            _skip.Visible = false;
            _skip.Click += delegate { SkipRequested = true; };

            Button cancel = new Button();
            cancel.Text = "Cancel";
            cancel.SetBounds(424, 94, 84, 26);
            cancel.Click += delegate { Cancelled = true; _label.Text = "Cancelling after the current step..."; };

            Controls.Add(_label); Controls.Add(_bar); Controls.Add(_skip); Controls.Add(cancel);
            Shown += delegate { Front.Bring(this); };
        }

        public void Step(string text, int done, int total)
        {
            _label.Text = text;
            _bar.Maximum = Math.Max(1, total);
            _bar.Value = Math.Max(0, Math.Min(done, _bar.Maximum));
            Application.DoEvents();
        }

        public void ShowSkip(bool show, string label)
        {
            _skip.Text = label;
            _skip.Visible = show;
            SkipRequested = false;
            Application.DoEvents();
        }

        public void Pump() { Application.DoEvents(); }
    }

    internal class StatusRow
    {
        public string Path;
        public string Name;
        public bool ModifiedInNx;
        public bool OnKenesto;
    }

    /// Non-blocking window listing the Kenesto status of parts, filled in one row at a time.
    internal class StatusForm : ScaledForm
    {
        private readonly DataGridView _grid;
        private readonly Label _footer;
        private readonly List<StatusRow> _rows;
        private readonly Timer _timer;
        private int _next;

        public StatusForm(string title, List<StatusRow> rows)
        {
            _rows = rows;
            Text = "Kenesto status - " + title;
            Width = 1100; Height = 520;
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = true;

            _grid = new DataGridView();
            _grid.Dock = DockStyle.Fill;
            _grid.ReadOnly = true;
            _grid.AllowUserToAddRows = false;
            _grid.AllowUserToDeleteRows = false;
            _grid.RowHeadersVisible = false;
            _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.DisplayedCells;
            foreach (string c in new string[] { "Part", "Version", "Latest", "Checked out by", "Owner", "Locked by", "Changed in NX", "Folder" })
                _grid.Columns.Add(c.Replace(" ", ""), c);
            foreach (StatusRow r in rows)
            {
                int i = _grid.Rows.Add(r.Name, r.OnKenesto ? "..." : "-", "", "", "", "", r.ModifiedInNx ? "yes (unsaved)" : "", System.IO.Path.GetDirectoryName(r.Path));
                _grid.Rows[i].Tag = r;
                if (!r.OnKenesto) _grid.Rows[i].Cells[3].Value = "(not on Kenesto Drive)";
            }
            _grid.CellDoubleClick += delegate (object s, DataGridViewCellEventArgs e)
            {
                if (e.RowIndex >= 0) Drive.ShowInExplorer(((StatusRow)_grid.Rows[e.RowIndex].Tag).Path);
            };

            FlowLayoutPanel bar = new FlowLayoutPanel();
            bar.Dock = DockStyle.Bottom; bar.Height = 40; bar.Padding = new Padding(6);
            Button refresh = new Button(); refresh.Text = "Refresh"; refresh.AutoSize = true;
            refresh.Click += delegate { Restart(); };
            Button explorer = new Button(); explorer.Text = "Show in Explorer"; explorer.AutoSize = true;
            explorer.Click += delegate
            {
                if (_grid.SelectedRows.Count > 0) Drive.ShowInExplorer(((StatusRow)_grid.SelectedRows[0].Tag).Path);
            };
            Button close = new Button(); close.Text = "Close"; close.AutoSize = true;
            close.Click += delegate { Close(); };
            _footer = new Label(); _footer.AutoSize = true; _footer.Padding = new Padding(12, 6, 0, 0);
            bar.Controls.Add(refresh); bar.Controls.Add(explorer); bar.Controls.Add(close); bar.Controls.Add(_footer);

            Controls.Add(_grid);
            Controls.Add(bar);

            _timer = new Timer();
            _timer.Interval = 30;
            _timer.Tick += delegate { NextRow(); };
            // Created on a background thread: make sure it appears in front of NX.
            TopMost = true;
            Shown += delegate
            {
                Front.Bring(this);
                BeginInvoke((MethodInvoker)delegate { TopMost = false; });
                _timer.Start();
            };
            FormClosed += delegate { _timer.Stop(); _timer.Dispose(); };
        }

        private void Restart()
        {
            _next = 0;
            foreach (DataGridViewRow row in _grid.Rows)
                if (((StatusRow)row.Tag).OnKenesto) row.Cells[1].Value = "...";
            _timer.Start();
        }

        private void NextRow()
        {
            while (_next < _rows.Count && !_rows[_next].OnKenesto) _next++;
            if (_next >= _rows.Count)
            {
                _timer.Stop();
                _footer.Text = "Done. Green = checked out by you, red = checked out by someone else, yellow = newer version in Kenesto. Double-click a row to show the file.";
                return;
            }
            _footer.Text = "Reading " + (_next + 1) + " of " + _rows.Count + "...";
            StatusRow r = _rows[_next];
            DataGridViewRow row = _grid.Rows[_next];
            _next++;
            DriveStatus st = Drive.GetStatus(r.Path);
            if (!st.Available)
            {
                row.Cells[1].Value = "?";
                row.Cells[3].Value = "(no answer from Kenesto Drive)";
                return;
            }
            row.Cells[1].Value = st.Version;
            row.Cells[2].Value = st.IsLatest == true ? "yes" : st.IsLatest == false ? "NO - newer exists" : "";
            row.Cells[3].Value = st.IsCheckedOut ? st.CheckedOutBy : "-";
            row.Cells[4].Value = st.Owner;
            row.Cells[5].Value = st.LockedBy;
            Color c = Color.White;
            if (st.IsLatest == false) c = Color.FromArgb(255, 246, 200);
            if (st.CheckedOutByMe) c = Color.FromArgb(214, 245, 214);
            if (st.CheckedOutByOther) c = Color.FromArgb(255, 214, 214);
            row.DefaultCellStyle.BackColor = c;
        }
    }

    /// A pop-up warning with optional action buttons.
    internal class WarningForm : ScaledForm
    {
        public WarningForm(string title, string message, List<KeyValuePair<string, Action>> actions)
        {
            Text = "Kenesto - " + title;
            Width = 620; Height = 330;
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            ShowInTaskbar = true;

            TextBox box = new TextBox();
            box.Multiline = true; box.ReadOnly = true; box.ScrollBars = ScrollBars.Vertical;
            box.Dock = DockStyle.Fill; box.Text = message; box.Font = new Font("Segoe UI", 9.5f);
            box.BackColor = SystemColors.Window;

            FlowLayoutPanel bar = new FlowLayoutPanel();
            bar.Dock = DockStyle.Bottom; bar.Height = 42; bar.Padding = new Padding(6);
            bar.FlowDirection = FlowDirection.RightToLeft;
            Button close = new Button(); close.Text = "Close"; close.AutoSize = true;
            close.Click += delegate { Close(); };
            bar.Controls.Add(close);
            if (actions != null)
            {
                foreach (KeyValuePair<string, Action> a in actions)
                {
                    Action act = a.Value;
                    Button b = new Button(); b.Text = a.Key; b.AutoSize = true;
                    b.Click += delegate
                    {
                        Close();
                        try { act(); } catch (Exception ex) { Log.Error("Warning action failed", ex); }
                    };
                    bar.Controls.Add(b);
                }
            }
            Controls.Add(box);
            Controls.Add(bar);
            Shown += delegate { box.SelectionLength = 0; Front.Bring(this); };
        }
    }
}
