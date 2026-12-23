// Mastercraft Sync - start and single instance.
// 1.3.4: the app has no install or uninstall code of its own. A normal Inno Setup installer (installer\setup.iss)
// copies it, adds the Start menu entry and removes it again. The app never copies, moves, starts or deletes itself.
using System;
using System.IO;
using System.Reflection;
using System.Resources;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("Mastercraft Sync")]
[assembly: AssemblyDescription("Mastercraft Sync - uploads the Mastercraft addon file to getmastercraft.com")]
[assembly: AssemblyCompany("Mastercraft Sync authors")]
[assembly: AssemblyProduct("Mastercraft Sync")]
[assembly: AssemblyCopyright("© 2026 Mastercraft Sync authors. GPL-3.0-or-later")]
[assembly: AssemblyVersion("1.3.5.0")]
[assembly: AssemblyFileVersion("1.3.5.0")]
[assembly: AssemblyInformationalVersion("1.3.5")]
[assembly: AssemblyMetadata("RepositoryUrl", "https://github.com/shadowblade5587/mastercraft-sync")]
[assembly: AssemblyMetadata("License", "GPL-3.0-or-later")]
[assembly: NeutralResourcesLanguage("en")]
[assembly: ComVisible(false)]
// The app's own calls load Windows libraries from the Windows folder only, never from the folder of the app.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
// Which .NET Framework the app is written for, like every app built with Visual Studio says. It also makes .NET use the
// current Windows defaults instead of those of 2010, above all for the TLS version of the connection to the site.
[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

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
            // Used by the uninstaller (installer\setup.iss), before it removes the files and the settings: unlinks this PC on the site.
            if (a0 == "--forget") return Forget();
            // A problem goes to the log (sync.log) instead of the technical error window of .NET, and the app carries on.
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            int told = 0;
            Application.ThreadException += delegate (object o, ThreadExceptionEventArgs e) { if (told++ < 20) Settings.Log("Problem: " + e.Exception); };
            AppDomain.CurrentDomain.UnhandledException += delegate (object o, UnhandledExceptionEventArgs e) { Settings.Log("Problem, the app closes: " + e.ExceptionObject); };
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Theme.LoadFonts();

#if DEVTOOLS
            if (a0 == "--shot" && args.Length > 1) // developer build only (screenshots), not in the released app: draws the window into a PNG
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
                if (args.Length > 2 && args[2] == "offline") f.DemoOffline();
                if (args.Length > 2 && args[2] == "full") f.DemoFull();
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
            Mutex one;
            try { one = new Mutex(true, MutexName, out first); }
            catch (UnauthorizedAccessException) // it runs already, started as administrator: this copy may not even ask it to show itself
            {
                MessageBox.Show("Mastercraft Sync is already running as administrator. Close it first (its icon is by the clock), then open it again the normal way.", "Mastercraft Sync", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 0;
            }
            using (var m = one)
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

        // 0: done. 2: the site could not be told, this PC may stay in its list; the uninstaller says so.
        static int Forget()
        {
            try
            {
                var s = Settings.Load();
                string key = s.GetToken();
                if (key == null) return 2; // the uninstaller asks only when it sees a key in the settings: Windows cannot open that one any more
                ApiResult r = Api.Unlink(s.Device, key, 8000);
                s.ForgetToken(); // also when the site could not be told: this PC sends nothing any more
                return r.Ok || r.Code == "revoked" ? 0 : 2;
            }
            catch { return 2; }
        }
    }

    // "Start with Windows": one shortcut in the user's own Startup folder (shell:startup), set only when the player
    // ticks it (in the installer or in the app's settings). No registry Run value: the installer removes the one
    // that 1.3.1 and older wrote.
    static class Autostart
    {
        static string StartupLink { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "Mastercraft Sync.lnk"); } }

        public static bool On { get { return File.Exists(StartupLink); } }

        // false: Windows (or another program that guards the Startup folder) did not allow it
        public static bool Set(bool on)
        {
            if (on) Link.Save(StartupLink, Application.ExecutablePath, "--tray");
            else { try { if (File.Exists(StartupLink)) File.Delete(StartupLink); } catch { } }
            return On == on;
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
