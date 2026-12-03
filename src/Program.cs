// Mastercraft Sync - start, single instance, per-user install and uninstall.
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Mastercraft Sync")]
[assembly: AssemblyDescription("Sends your Mastercraft data to getmastercraft.com after every log out.")]
[assembly: AssemblyCompany("Mastercraft")]
[assembly: AssemblyProduct("Mastercraft Sync")]
[assembly: AssemblyCopyright("© 2026 Mastercraft Sync authors. GPL-3.0-or-later")]
[assembly: AssemblyVersion("1.3.3.0")]
[assembly: AssemblyFileVersion("1.3.3.0")]
[assembly: AssemblyInformationalVersion("1.3.3")]
[assembly: ComVisible(false)]

namespace MastercraftSync
{
    static class Program
    {
        const string MutexName = @"Local\MastercraftSync.Instance";
        const string ShowEvent = @"Local\MastercraftSync.Show";
        const string QuitEvent = @"Local\MastercraftSync.Quit";
        static MainForm _form;

        [STAThread]
        static int Main(string[] args)
        {
            string a0 = args.Length > 0 ? args[0].ToLowerInvariant() : "";
            if (a0 == "--make-icon" && args.Length > 1) { Theme.WriteIco(args[1]); return 0; }
            try { SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Theme.LoadFonts();

            if (a0 == "--shot" && args.Length > 1) // dev: draw the window into a PNG
            {
                // A copy of the settings in a temp folder and no site at all: a screenshot must never change the real
                // settings (a "revoked" answer would clear the real token) nor send anything.
                string real = Settings.Dir, tmp = Path.Combine(Path.GetTempPath(), "mcsync-shot-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                Directory.CreateDirectory(tmp);
                try { File.Copy(Path.Combine(real, "settings.json"), Path.Combine(tmp, "settings.json")); } catch { }
                Settings.DirOverride = tmp;
                Api.RestBase = "http://127.0.0.1:9/offline";
                var f = new MainForm(args.Length > 2 && args[2] == "setup", true);
                f.CreateControl();
                if (args.Length > 2 && args[2] == "linking") f.DemoLink();
                if (args.Length > 2 && args[2] == "update") f.DemoUpdate();
                if (args.Length > 2 && args[2] == "linked") f.DemoLinked();
                for (int i = 0; i < 4; i++)
                {
                    using (var b = new System.Drawing.Bitmap(f.Width, f.Height)) f.DrawToBitmap(b, new System.Drawing.Rectangle(0, 0, f.Width, f.Height));
                    Application.DoEvents(); Thread.Sleep(args.Length > 3 ? int.Parse(args[3]) / 4 : 50); Application.DoEvents();
                }
                using (var b = new System.Drawing.Bitmap(f.Width, f.Height)) { f.DrawToBitmap(b, new System.Drawing.Rectangle(0, 0, f.Width, f.Height)); b.Save(args[1]); }
                f.Quit();
                try { Directory.Delete(tmp, true); } catch { }
                return 0;
            }
            if (a0 == "--uninstall") return Installer.Uninstall(args.Length > 1 && args[1] == "--quiet") ? 0 : 1;

            if (a0 == "--install") // silent install (same as pressing Install)
            {
                string err = Installer.Install(!(args.Length > 1 && args[1] == "--no-startup"));
                if (err != null) MessageBox.Show(err, "Mastercraft Sync", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return err == null ? 0 : 1;
            }
            Installer.CleanParked(); // 1.3.2: a copy left in temp by an earlier uninstall
            bool setup = !Installer.IsInstalledCopy && a0 != "--here";
            if (setup)
            {
                Application.Run(new MainForm(true, false));
                return 0;
            }

            bool first;
            using (var m = new Mutex(true, MutexName, out first))
            {
                if (!first)
                {
                    try { using (var e = EventWaitHandle.OpenExisting(ShowEvent)) e.Set(); } catch { }
                    return 0;
                }
                using (var show = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEvent))
                using (var quit = new EventWaitHandle(false, EventResetMode.AutoReset, QuitEvent))
                {
                    _form = new MainForm(false, a0 == "--tray");
                    if (Array.IndexOf(args, "--link") >= 0) _form.AutoAction = "link";       // support/testing: same as pressing the button
                    if (Array.IndexOf(args, "--sync-now") >= 0) _form.AutoAction = "sync";
                    var t = new Thread(delegate ()
                    {
                        var hs = new WaitHandle[] { show, quit };
                        while (true)
                        {
                            int i = WaitHandle.WaitAny(hs);
                            try
                            {
                                if (i == 0) _form.BeginInvoke((MethodInvoker)delegate { _form.ShowMe(); });
                                else { _form.BeginInvoke((MethodInvoker)delegate { _form.Quit(); }); return; }
                            }
                            catch { }
                        }
                    }) { IsBackground = true };
                    t.Start();
                    Application.Run(_form);
                }
                m.ReleaseMutex();
            }
            return 0;
        }

        // Ask a running copy to close (before an update or uninstall) and wait for it.
        public static void StopRunning()
        {
            try { using (var e = EventWaitHandle.OpenExisting(QuitEvent)) e.Set(); } catch { return; }
            for (int i = 0; i < 50; i++)
            {
                try
                {
                    bool free;
                    using (var m = new Mutex(false, MutexName, out free)) { if (m.WaitOne(0)) { m.ReleaseMutex(); return; } }
                }
                catch (AbandonedMutexException) { return; }
                Thread.Sleep(100);
            }
        }

        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    }

    static class Installer
    {
        // 1.3.2: autostart is a normal shortcut in the user's Startup folder (shell:startup), no registry Run value.
        // The old Run value from 1.3.1 and older is still read (so an update keeps the choice) and always removed.
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string UninstKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\MastercraftSync";
        const string RunName = "Mastercraft Sync";

        public static string Dir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Mastercraft Sync"); } }
        public static string ExePath { get { return Path.Combine(Dir, "MastercraftSync.exe"); } }
        static string Shortcut { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Mastercraft Sync.lnk"); } }
        static string StartupLink { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "Mastercraft Sync.lnk"); } }

        public static bool IsInstalledCopy
        {
            get { return string.Equals(Path.GetFullPath(Application.ExecutablePath), Path.GetFullPath(ExePath), StringComparison.OrdinalIgnoreCase); }
        }

        static bool OldRunValue
        {
            get { try { using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue(RunName) != null; } catch { return false; } }
        }
        static void DropOldRunValue()
        {
            try { using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true)) if (k != null && k.GetValue(RunName) != null) k.DeleteValue(RunName); } catch { }
        }

        public static bool Startup { get { return File.Exists(StartupLink) || OldRunValue; } }

        public static void SetStartup(bool on)
        {
            DropOldRunValue();
            if (on) Link.Save(StartupLink, IsInstalledCopy ? ExePath : Application.ExecutablePath, "--tray");
            else { try { if (File.Exists(StartupLink)) File.Delete(StartupLink); } catch { } }
        }

        // Copy to %LOCALAPPDATA%\Programs\Mastercraft Sync, add the Start menu entry and the Apps entry, then start it.
        public static string Install(bool startup)
        {
            try
            {
                Program.StopRunning();
                Directory.CreateDirectory(Dir);
                string me = Application.ExecutablePath;
                Exception last = null;
                for (int i = 0; i < 20; i++)
                {
                    try { File.Copy(me, ExePath, true); last = null; break; }
                    catch (IOException e) { last = e; Thread.Sleep(250); }
                }
                if (last != null) throw last;

                using (var k = Registry.CurrentUser.CreateSubKey(UninstKey))
                {
                    k.SetValue("DisplayName", "Mastercraft Sync");
                    k.SetValue("DisplayVersion", Api.Version);
                    k.SetValue("Publisher", "Mastercraft");
                    k.SetValue("DisplayIcon", ExePath + ",0");
                    k.SetValue("InstallLocation", Dir);
                    k.SetValue("UninstallString", "\"" + ExePath + "\" --uninstall");
                    k.SetValue("QuietUninstallString", "\"" + ExePath + "\" --uninstall --quiet");
                    k.SetValue("URLInfoAbout", Api.Site + "/how-it-works/");
                    k.SetValue("HelpLink", Api.UpdatePage);
                    k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                    k.SetValue("EstimatedSize", (int)(new FileInfo(ExePath).Length / 1024) + 1, RegistryValueKind.DWord);
                    k.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
                }
                Link.Save(Shortcut, ExePath, null);
                SetStartup(startup);
                Process.Start(new ProcessStartInfo(ExePath) { UseShellExecute = false, WorkingDirectory = Dir });
                return null;
            }
            catch (Exception e) { return "Could not install: " + e.Message; }
        }

        public static bool Uninstall(bool quiet)
        {
            if (!quiet && MessageBox.Show("Remove Mastercraft Sync from this PC? Your data stays on getmastercraft.com.", "Mastercraft Sync", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
                return false;
            Program.StopRunning();
            try
            {
                var s = Settings.Load();
                if (s.Linked) Api.Unlink(s); // free the PC slot on the site
            }
            catch { }
            DropOldRunValue();
            try { if (File.Exists(StartupLink)) File.Delete(StartupLink); } catch { }
            try { Registry.CurrentUser.DeleteSubKeyTree(UninstKey, false); } catch { }
            try { if (File.Exists(Shortcut)) File.Delete(Shortcut); } catch { }
            try { if (Directory.Exists(Settings.Dir)) Directory.Delete(Settings.Dir, true); } catch { }
            // 1.3.2: no shell, no helper process. Windows lets a running exe be renamed on the same drive, so the
            // exe steps out of its folder into the user's temp folder (removed on the next Sync start, or by disk
            // cleanup) and the empty program folder is deleted. If that is not possible the folder simply stays.
            bool gone = RemoveProgramFolder();
            if (!quiet) MessageBox.Show(gone ? "Mastercraft Sync is removed." : "Mastercraft Sync is removed. You can delete this folder yourself:\n" + Dir,
                "Mastercraft Sync", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return true;
        }

        static bool RemoveProgramFolder()
        {
            try
            {
                if (!Directory.Exists(Dir)) return true;
                if (IsInstalledCopy && File.Exists(ExePath))
                {
                    string parked = Path.Combine(Path.GetTempPath(), "MastercraftSync-removed-" + DateTime.Now.ToString("yyyyMMddHHmmss") + ".exe");
                    try { File.Move(ExePath, parked); } catch { }
                }
                Directory.Delete(Dir, true);
                return true;
            }
            catch { return false; }
        }

        // A copy parked in temp by an earlier uninstall is deleted when Sync starts again (it no longer runs).
        public static void CleanParked()
        {
            try
            {
                foreach (string f in Directory.GetFiles(Path.GetTempPath(), "MastercraftSync-removed-*.exe"))
                    try { File.Delete(f); } catch { }
            }
            catch { }
        }
    }

    // Shortcuts through Windows' own ShellLink object (IShellLinkW), no script host.
    static class Link
    {
        [ComImport, Guid("00021401-0000-0000-C000-000000000046")] class CShellLink { }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
        interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder f, int cch, IntPtr fd, int flags);
            void GetIDList(out IntPtr pidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder s, int cch);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string s);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder s, int cch);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string s);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder s, int cch);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string s);
            void GetHotkey(out short k);
            void SetHotkey(short k);
            void GetShowCmd(out int c);
            void SetShowCmd(int c);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder s, int cch, out int i);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string s, int i);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string s, int r);
            void Resolve(IntPtr hwnd, int flags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string s);
        }

        public static void Save(string lnk, string target, string args)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(lnk));
                var l = (IShellLinkW)new CShellLink();
                l.SetPath(target);
                if (!string.IsNullOrEmpty(args)) l.SetArguments(args);
                l.SetWorkingDirectory(Path.GetDirectoryName(target));
                l.SetDescription("Sends your Mastercraft data to getmastercraft.com");
                l.SetIconLocation(target, 0);
                ((System.Runtime.InteropServices.ComTypes.IPersistFile)l).Save(lnk, true);
                Marshal.FinalReleaseComObject(l);
            }
            catch { }
        }
    }
}
