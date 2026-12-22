// KenestoNX-Setup.exe - installs the Kenesto add-in for NX 2306 for the current Windows user.
//
//   KenestoNX-Setup.exe                    window with Install / Uninstall
//   KenestoNX-Setup.exe /install /quiet    install without any window (exit code 0 = OK)
//   KenestoNX-Setup.exe /uninstall [/quiet]
//
// No admin rights needed: files go to %LOCALAPPDATA%\Programs\KenestoNX and NX finds the add-in
// through its custom_dirs.dat list (the one named by UGII_CUSTOM_DIRECTORY_FILE, created if needed).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace KenestoNXSetup
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            bool quiet = Has(args, "/quiet") || Has(args, "/q");
            bool uninstall = Has(args, "/uninstall");
            bool install = Has(args, "/install");
            if (quiet)
            {
                StringBuilder log = new StringBuilder();
                bool ok = uninstall ? Installer.Uninstall(delegate (string s) { log.AppendLine(s); })
                                    : Installer.Install(delegate (string s) { log.AppendLine(s); });
                try { File.WriteAllText(Path.Combine(Path.GetTempPath(), "KenestoNX-Setup.log"), log.ToString()); } catch { }
                return ok ? 0 : 1;
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new SetupForm(uninstall && !install));
            return 0;
        }

        private static bool Has(string[] args, string flag)
        {
            foreach (string a in args) if (string.Equals(a, flag, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
    }

    internal static class Installer
    {
        public const string AppName = "Kenesto add-in for NX";
        public const string Version = "1.5.8";
        private const string EnvVar = "UGII_CUSTOM_DIRECTORY_FILE";
        private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\KenestoNX";

        public static string InstallDir
        {
            get { return Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"), "KenestoNX"); }
        }

        /// The folder NX is told about; it contains "startup" and "application".
        public static string AddInDir { get { return Path.Combine(InstallDir, "KenestoNX"); } }
        private static string InfoFile { get { return Path.Combine(InstallDir, "install-info.txt"); } }
        private static string SetupCopy { get { return Path.Combine(InstallDir, "KenestoNX-Setup.exe"); } }

        public static bool IsInstalled { get { return File.Exists(Path.Combine(Path.Combine(AddInDir, "startup"), "KenestoNX.dll")); } }

        public static bool NxRunning
        {
            get
            {
                try { return Process.GetProcessesByName("ugraf").Length > 0; } catch { return false; }
            }
        }

        public static bool DriveRunning
        {
            get
            {
                try
                {
                    foreach (Process p in Process.GetProcesses())
                        if (p.ProcessName.IndexOf("kenesto", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                }
                catch { }
                return false;
            }
        }

        public static string NxBaseDir
        {
            get
            {
                string b = Environment.GetEnvironmentVariable("UGII_BASE_DIR", EnvironmentVariableTarget.Machine);
                if (string.IsNullOrEmpty(b)) b = Environment.GetEnvironmentVariable("UGII_BASE_DIR", EnvironmentVariableTarget.User);
                if (string.IsNullOrEmpty(b)) b = Environment.GetEnvironmentVariable("UGII_BASE_DIR");
                if (string.IsNullOrEmpty(b))
                {
                    string guess = @"C:\Program Files\Siemens\NX2306";
                    if (Directory.Exists(guess)) b = guess;
                }
                return b ?? "";
            }
        }

        // ------------------------------------------------------------------ install

        public static bool Install(Action<string> log)
        {
            try
            {
                log("Installing " + AppName + " " + Version + " for " + Environment.UserName);
                if (NxRunning) { log("NX is running. Close NX and try again."); return false; }

                string nx = NxBaseDir;
                if (nx.Length == 0) log("Warning: NX 2306 was not found on this computer (no UGII_BASE_DIR). Installing anyway.");
                else if (nx.IndexOf("2306", StringComparison.Ordinal) < 0)
                    log("Warning: NX here is '" + nx + "'. This add-in is built for NX 2306 and may not load in other versions.");
                if (!DriveRunning) log("Note: Kenesto Drive doesn't seem to be running. The add-in needs it, but installing works without it.");

                // 1. Files
                int n = 0;
                Assembly me = Assembly.GetExecutingAssembly();
                foreach (string res in me.GetManifestResourceNames())
                {
                    if (!res.StartsWith("payload/", StringComparison.Ordinal)) continue;
                    string rel = res.Substring("payload/".Length).Replace('/', Path.DirectorySeparatorChar);
                    string dest = Path.Combine(AddInDir, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    using (Stream s = me.GetManifestResourceStream(res))
                    using (FileStream f = new FileStream(dest, FileMode.Create, FileAccess.Write))
                        s.CopyTo(f);
                    n++;
                }
                log("Copied " + n + " files to " + AddInDir);

                // Keep a copy of this program for uninstalling.
                string self = Assembly.GetExecutingAssembly().Location;
                if (!string.Equals(Path.GetFullPath(self), Path.GetFullPath(SetupCopy), StringComparison.OrdinalIgnoreCase))
                    File.Copy(self, SetupCopy, true);

                // 2. Tell NX about the add-in folder.
                bool createdVar;
                string listFile = Register(log, out createdVar);
                Info info = Info.Load();
                info.CustomDirsFile = listFile;
                if (createdVar) info.CreatedEnvVar = true;
                info.Save();

                // 3. Windows "Installed apps" entry.
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(UninstallKey))
                {
                    k.SetValue("DisplayName", AppName);
                    k.SetValue("DisplayVersion", Version);
                    k.SetValue("Publisher", "KenestoNX");
                    k.SetValue("InstallLocation", InstallDir);
                    k.SetValue("DisplayIcon", SetupCopy);
                    k.SetValue("UninstallString", "\"" + SetupCopy + "\" /uninstall");
                    k.SetValue("QuietUninstallString", "\"" + SetupCopy + "\" /uninstall /quiet");
                    k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                    k.SetValue("EstimatedSize", 600, RegistryValueKind.DWord);
                }
                log("Added to Windows' list of installed apps.");
                log("");
                log("Done. Start NX: the Kenesto tab appears on the ribbon.");
                log("If it doesn't, right-click an empty part of the ribbon and tick Kenesto.");
                return true;
            }
            catch (IOException ex)
            {
                log("Could not write the add-in files: " + ex.Message);
                log("If NX is running, close it and try again.");
                return false;
            }
            catch (Exception ex)
            {
                log("Install failed: " + ex.Message);
                return false;
            }
        }

        /// Adds AddInDir to NX's custom_dirs.dat; returns the file used.
        private static string Register(Action<string> log, out bool createdVar)
        {
            createdVar = false;
            string file = Environment.GetEnvironmentVariable(EnvVar, EnvironmentVariableTarget.User);
            if (string.IsNullOrEmpty(file)) file = Environment.GetEnvironmentVariable(EnvVar, EnvironmentVariableTarget.Machine);
            if (string.IsNullOrEmpty(file)) file = Environment.GetEnvironmentVariable(EnvVar);

            List<string> lines = new List<string>();
            if (string.IsNullOrEmpty(file))
            {
                // No list file yet: start our own from NX's default list, and point NX at it for this user.
                file = Path.Combine(InstallDir, "custom_dirs.dat");
                string nxDefault = NxBaseDir.Length > 0 ? Path.Combine(Path.Combine(Path.Combine(NxBaseDir, "UGII"), "menus"), "custom_dirs.dat") : "";
                if (nxDefault.Length > 0 && File.Exists(nxDefault))
                {
                    lines.AddRange(File.ReadAllLines(nxDefault));
                    log("Started NX's add-on list from " + nxDefault);
                }
                Environment.SetEnvironmentVariable(EnvVar, file, EnvironmentVariableTarget.User);
                createdVar = true;
                log("Set " + EnvVar + " for your Windows user to " + file);
            }
            else if (File.Exists(file))
            {
                lines.AddRange(File.ReadAllLines(file));
                string backup = file + ".before-kenestonx";
                if (!File.Exists(backup)) { File.Copy(file, backup); log("Backed up " + file); }
            }

            // Remove older Kenesto add-in entries (e.g. a copy run from another folder) so NX loads only one.
            List<string> keep = new List<string>();
            foreach (string l in lines)
            {
                string t = l.Trim().TrimEnd('\\');
                if (t.EndsWith("\\KenestoNX", StringComparison.OrdinalIgnoreCase))
                {
                    if (!string.Equals(t, AddInDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                    {
                        log("Removed an older Kenesto add-in entry: " + t);
                        // Bring that copy's settings (e.g. your Kenesto name) along.
                        try
                        {
                            string oldIni = Path.Combine(t, "KenestoNX.ini"), newIni = Path.Combine(AddInDir, "KenestoNX.ini");
                            if (File.Exists(oldIni) && !File.Exists(newIni)) { File.Copy(oldIni, newIni); log("Kept your settings from the older copy."); }
                        }
                        catch { }
                    }
                    continue;
                }
                keep.Add(l);
            }
            keep.Add(AddInDir);
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllLines(file, keep.ToArray());
            log("Registered the add-in in " + file);
            return file;
        }

        // ------------------------------------------------------------------ uninstall

        public static bool Uninstall(Action<string> log)
        {
            try
            {
                log("Removing " + AppName);
                if (NxRunning) { log("NX is running. Close NX and try again."); return false; }
                Info info = Info.Load();

                string file = info.CustomDirsFile;
                if (string.IsNullOrEmpty(file)) file = Environment.GetEnvironmentVariable(EnvVar, EnvironmentVariableTarget.User);
                if (!string.IsNullOrEmpty(file) && File.Exists(file))
                {
                    List<string> keep = new List<string>();
                    foreach (string l in File.ReadAllLines(file))
                        if (!string.Equals(l.Trim().TrimEnd('\\'), AddInDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) keep.Add(l);
                    File.WriteAllLines(file, keep.ToArray());
                    log("Removed the add-in from " + file);
                }
                if (info.CreatedEnvVar)
                {
                    string cur = Environment.GetEnvironmentVariable(EnvVar, EnvironmentVariableTarget.User);
                    if (string.Equals(cur, Path.Combine(InstallDir, "custom_dirs.dat"), StringComparison.OrdinalIgnoreCase))
                    {
                        Environment.SetEnvironmentVariable(EnvVar, null, EnvironmentVariableTarget.User);
                        log("Removed " + EnvVar + " (it was set by this installer).");
                    }
                }
                try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey); } catch { }

                if (Directory.Exists(AddInDir)) Directory.Delete(AddInDir, true);
                log("Deleted the add-in files.");

                // This program may be running from the install folder: delete the rest after it exits.
                string d = InstallDir;
                string cmd = "/c for /l %i in (1,1,60) do (if exist \"" + d + "\" (ping -n 3 127.0.0.1 >nul & rmdir /s /q \"" + d + "\" 2>nul))";
                ProcessStartInfo psi = new ProcessStartInfo("cmd.exe", cmd);
                psi.CreateNoWindow = true; psi.UseShellExecute = false;
                psi.WorkingDirectory = Path.GetTempPath();
                try { Process.Start(psi); }
                catch (Exception ex) { log("Note: couldn't schedule removal of " + d + " (" + ex.Message + "). You can delete that folder yourself."); }
                log("Done.");
                return true;
            }
            catch (Exception ex)
            {
                log("Uninstall failed: " + ex.Message);
                return false;
            }
        }

        // ------------------------------------------------------------------ install record

        private class Info
        {
            public string CustomDirsFile = "";
            public bool CreatedEnvVar;

            public static Info Load()
            {
                Info i = new Info();
                try
                {
                    if (!File.Exists(InfoFile)) return i;
                    foreach (string l in File.ReadAllLines(InfoFile))
                    {
                        int eq = l.IndexOf('=');
                        if (eq <= 0) continue;
                        string k = l.Substring(0, eq), v = l.Substring(eq + 1);
                        if (k == "CustomDirsFile") i.CustomDirsFile = v;
                        if (k == "CreatedEnvVar") i.CreatedEnvVar = v == "true";
                    }
                }
                catch { }
                return i;
            }

            public void Save()
            {
                Directory.CreateDirectory(InstallDir);
                File.WriteAllLines(InfoFile, new string[] {
                    "Version=" + Version,
                    "CustomDirsFile=" + CustomDirsFile,
                    "CreatedEnvVar=" + (CreatedEnvVar ? "true" : "false")
                });
            }
        }
    }

    internal class SetupForm : Form
    {
        private readonly TextBox _log;
        private readonly Button _install, _uninstall, _close;

        public SetupForm(bool uninstallMode)
        {
            Text = Installer.AppName + " - Setup";
            ClientSize = new Size(620, 430);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Segoe UI", 9.5f);
            try { Icon = Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location); } catch { }

            Panel header = new Panel();
            header.SetBounds(0, 0, 620, 70);
            header.BackColor = Color.FromArgb(0, 94, 130);
            Label title = new Label();
            title.Text = Installer.AppName + "  " + Installer.Version;
            title.ForeColor = Color.White;
            title.Font = new Font("Segoe UI Semibold", 15f);
            title.SetBounds(18, 10, 590, 32);
            Label sub = new Label();
            sub.Text = "Check in/out, Kenesto status, BOM and library tools inside Siemens NX 2306, through Kenesto Drive";
            sub.ForeColor = Color.FromArgb(220, 235, 245);
            sub.SetBounds(20, 42, 590, 20);
            header.Controls.Add(title); header.Controls.Add(sub);

            Label where = new Label();
            where.Text = "Installs for your Windows user only (no admin rights needed) into:\n" + Installer.InstallDir;
            where.SetBounds(18, 82, 590, 40);

            _log = new TextBox();
            _log.Multiline = true; _log.ReadOnly = true; _log.ScrollBars = ScrollBars.Vertical;
            _log.BackColor = Color.White;
            _log.SetBounds(18, 128, 584, 238);

            _install = new Button(); _install.Text = Installer.IsInstalled ? "Reinstall / Update" : "Install";
            _install.SetBounds(18, 380, 150, 32);
            _install.Click += delegate { Run(true); };
            _uninstall = new Button(); _uninstall.Text = "Uninstall";
            _uninstall.SetBounds(176, 380, 110, 32);
            _uninstall.Enabled = Installer.IsInstalled;
            _uninstall.Click += delegate
            {
                if (MessageBox.Show(this, "Remove the Kenesto add-in from NX for your user?", Text,
                                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes) Run(false);
            };
            _close = new Button(); _close.Text = "Close";
            _close.SetBounds(512, 380, 90, 32);
            _close.Click += delegate { Close(); };

            Controls.Add(header); Controls.Add(where); Controls.Add(_log);
            Controls.Add(_install); Controls.Add(_uninstall); Controls.Add(_close);

            Write(Installer.IsInstalled ? "The add-in is already installed. Install again to update it; your settings are kept."
                                        : "Click Install. Close NX first.");
            Write("Requirements: NX 2306, Kenesto Drive (with its K: drive), and an NX license that allows in-house add-ins.");
            if (Installer.NxRunning) Write("\r\nNX is running now: close it before installing.");
            if (uninstallMode) { _install.Enabled = false; Write("\r\nClick Uninstall to remove the add-in."); }
        }

        private void Write(string s)
        {
            _log.AppendText(s + "\r\n");
            Application.DoEvents();
        }

        private void Run(bool install)
        {
            _install.Enabled = _uninstall.Enabled = false;
            _log.Clear();
            Cursor = Cursors.WaitCursor;
            bool ok;
            try { ok = install ? Installer.Install(Write) : Installer.Uninstall(Write); }
            finally { Cursor = Cursors.Default; }
            _install.Enabled = true;
            _install.Text = Installer.IsInstalled ? "Reinstall / Update" : "Install";
            _uninstall.Enabled = Installer.IsInstalled;
            if (ok) MessageBox.Show(this, install ? "Installed. Start NX to use the Kenesto tab." : "The add-in was removed.",
                                    Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            else MessageBox.Show(this, "That didn't work. The details are in the window.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
