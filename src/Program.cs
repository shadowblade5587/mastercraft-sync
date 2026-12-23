// Mastercraft Sync - start and single instance.
// 1.3.4: the app has no install or uninstall code of its own. A normal Inno Setup installer (installer\setup.iss)
// copies it, adds the Start menu entry and removes it again. The app never copies, moves, starts or deletes itself.
using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("Mastercraft Sync")]
[assembly: AssemblyDescription("Mastercraft Sync - uploads the Mastercraft addon file to getmastercraft.com")]
[assembly: AssemblyCompany("Mastercraft Sync authors")]
[assembly: AssemblyProduct("Mastercraft Sync")]
[assembly: AssemblyCopyright("© 2026 Mastercraft Sync authors. GPL-3.0-or-later")]
[assembly: AssemblyVersion("1.3.4.0")]
[assembly: AssemblyFileVersion("1.3.4.0")]
[assembly: AssemblyInformationalVersion("1.3.4")]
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
            // Used by the uninstaller (installer\setup.iss), before it removes the files itself:
            // --quit closes a running Sync; --forget unlinks this PC on the site and deletes the app's own settings.
            if (a0 == "--quit") { StopRunning(); return 0; }
            if (a0 == "--forget") { Forget(); return 0; }
#if DEVTOOLS
            // Developer build only (build.ps1 icon tool / screenshots). Not in the released app.
            if (a0 == "--make-icon" && args.Length > 1) { Theme.WriteIco(args[1]); return 0; }
#endif
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Theme.LoadFonts();

#if DEVTOOLS
            if (a0 == "--shot" && args.Length > 1) // dev: draw the window into a PNG
            {
                // A copy of the settings in a temp folder and no site at all: a screenshot must never change the real
                // settings (a "revoked" answer would clear the real token) nor send anything.
                string real = Settings.Dir, tmp = Path.Combine(Path.GetTempPath(), "mcsync-shot-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                Directory.CreateDirectory(tmp);
                try { File.Copy(Path.Combine(real, "settings.json"), Path.Combine(tmp, "settings.json")); } catch { }
                Settings.DirOverride = tmp;
                Api.RestBase = "http://127.0.0.1:9/offline";
                var f = new MainForm(true);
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
#endif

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
                    _form = new MainForm(a0 == "--tray");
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

        // Uninstall: free the PC slot on the site, then delete the app's own settings folder. Nothing else.
        static void Forget()
        {
            try
            {
                var s = Settings.Load();
                if (s.Linked) Api.Unlink(s, 8000);
            }
            catch { }
            try { if (Directory.Exists(Settings.Dir)) Directory.Delete(Settings.Dir, true); } catch { }
        }


    }

    // "Start with Windows": one shortcut in the user's own Startup folder (shell:startup), set only when the player
    // ticks it (in the installer or in the app's settings). No registry Run value: the installer removes the one
    // that 1.3.1 and older wrote.
    static class Autostart
    {
        static string StartupLink { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "Mastercraft Sync.lnk"); } }

        public static bool On { get { return File.Exists(StartupLink); } }

        public static void Set(bool on)
        {
            if (on) Link.Save(StartupLink, Application.ExecutablePath, "--tray");
            else { try { if (File.Exists(StartupLink)) File.Delete(StartupLink); } catch { } }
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
