using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace DriveUp
{
    static class Program
    {
        /// <summary>
        /// Name of the single-instance lock and of the "show" message. The test build
        /// (DriveUP.dev.exe) has its own, so it never touches a running release copy.
        /// </summary>
        public static readonly string Instance =
            Path.GetFileNameWithoutExtension(Application.ExecutablePath).EndsWith(".dev", StringComparison.OrdinalIgnoreCase)
                ? "DriveUP.Dev" : "DriveUP";

        /// <summary>A mark on the main window, for a second start to find it by.</summary>
        public static readonly string WindowMark = Instance + ".Window";

        /// <summary>The saved settings' lock, the same for every session and for the release and test builds.</summary>
        const string StoreMutex = @"Global\DriveUP.SettingsStore";

        [DllImport("user32.dll")]
        static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll")]
        static extern bool SetDefaultDllDirectories(uint flags);

        [StructLayout(LayoutKind.Sequential)]
        struct COPYDATASTRUCT
        {
            public IntPtr dwData;
            public int cbData;
            public IntPtr lpData;
        }

        [DllImport("user32.dll")]
        static extern IntPtr SendMessageTimeout(IntPtr hwnd, int msg, IntPtr wParam, ref COPYDATASTRUCT data, int flags, int timeoutMs, out IntPtr result);

        /// <summary>Marks the WM_COPYDATA that carries paths to a running DriveUP.</summary>
        public const int PathsTag = 0x44555031;   // "DUP1"

        /// <summary>
        /// DriveUP.exe              - open the window
        /// DriveUP.exe /tab:N       - open on tab N (1..4); brings up a running instance on that tab
        /// DriveUP.exe path...      - open the Install tab with these folders / .inf / .zip / .cab
        /// DriveUP.exe /restore - put every setting changed by the Tuning tab back, then exit
        /// </summary>
        [STAThread]
        static int Main(string[] args)
        {
            // Elevated process: DLLs that LoadLibrary is asked for by name come from System32 only
            // (a DLL planted next to the exe, e.g. in Downloads, is never picked up).
            try { SetDefaultDllDirectories(0x800 /* LOAD_LIBRARY_SEARCH_SYSTEM32 */); } catch (EntryPointNotFoundException) { }

            int tab = 0;
            foreach (string a in args)
                if (a.StartsWith("/tab:", StringComparison.OrdinalIgnoreCase)) int.TryParse(a.Substring(5), out tab);
            var paths = args.Where(a => !a.StartsWith("/")).Select(UserShell.Unmapped).Where(a => File.Exists(a) || Directory.Exists(a)).Select(Path.GetFullPath).ToArray();

            // A failure on a background thread ends the program: it says why instead of just disappearing.
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            {
                var ex = e.ExceptionObject as Exception;
                if (ex != null) MessageBox.Show(ex.Message + "\n\n" + ex.GetType().Name + ": " + (ex.StackTrace ?? "").Split('\n')[0].Trim(), "DriveUP", MessageBoxButtons.OK, MessageBoxIcon.Error);
            };
            Settings.Load();
            L.Init();
            ProxyLogin.Install();
            // DriveUP.exe /restore: puts every changed setting back without opening the window
            // (for when something went wrong and the tab is out of reach).
            if (args.Any(a => a.Equals("/restore", StringComparison.OrdinalIgnoreCase)))
            {
                bool alone, aloneEverywhere;
                using (var lockWindow = new Mutex(true, @"Local\" + Instance + ".SingleInstance", out alone))
                using (var lockStore = new Mutex(true, StoreMutex, out aloneEverywhere))
                {
                    if (!alone || !aloneEverywhere)
                    {
                        MessageBox.Show(L.T("Закройте окно DriveUP и запустите возврат снова — или верните всё в окне: «Оптимизация» → «Изменено» → «Вернуть всё».",
                                            "Close the DriveUP window and run the return again — or return everything in the window: Tuning → Changed → Return all."),
                            "DriveUP", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return 1;
                    }
                    // A network card a killed run left switched off comes back on first.
                    try { if (SafePath.Elevated) NicRestart.Recover(); } catch { }
                    return Tuner.ReturnAll();
                }
            }

            bool first;
            using (var mutex = new Mutex(true, @"Local\" + Instance + ".SingleInstance", out first))
            {
                if (!first)
                {
                    // Already running: bring that window up instead (and hand it the files, if any).
                    if (paths.Length > 0) SendPaths(paths);
                    else PostMessage((IntPtr)0xFFFF /* HWND_BROADCAST */, MainForm.ShowMessage, (IntPtr)tab, IntPtr.Zero);
                    return 0;
                }
                // One copy on the whole computer: the saved old states of the settings are one list for the machine, and
                // two copies (another user's session, or DriveUP.exe next to DriveUP.dev.exe) each wrote back their own
                // and erased the other's — what one of them changed could then never be returned.
                bool firstEverywhere;
                Mutex store = null;
                // An elevated copy's lock may not even be opened by an unelevated one: taken, too.
                try { store = new Mutex(true, StoreMutex, out firstEverywhere); }
                catch (UnauthorizedAccessException) { firstEverywhere = false; }
                if (!firstEverywhere)
                {
                    if (store != null) store.Dispose();
                    MessageBox.Show(L.T("DriveUP уже открыт — у другого пользователя этого компьютера или второй копией. Закройте его и запустите снова.",
                                        "DriveUP is already open — by another user of this computer or as a second copy. Close it and start again."),
                        "DriveUP", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return 1;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                MainForm form = null;
                bool telling = false;
                Application.ThreadException += (s, e) =>
                {
                    // One at a time: an error in painting would open a window on every frame.
                    if (telling) return;
                    telling = true;
                    try { ThemedDialog.Info(form != null && form.IsHandleCreated && !form.IsDisposed ? form : null, L.T("Ошибка", "Error"), e.Exception.Message, true); }
                    catch (InvalidOperationException) { }   // (no desktop to show it on: a service or a remote shell)
                    finally { telling = false; }
                };

                float scale;
                using (var g = Graphics.FromHwnd(IntPtr.Zero)) scale = g.DpiX / 96f;
                Theme.Init(scale);

                new System.Threading.Thread(() =>
                {
                    // A network card a killed run left switched off comes back on first of all.
                    try { if (SafePath.Elevated) NicRestart.Recover(); } catch { }
                    SafePath.CleanStale();
                    Settings.CleanTestFiles();
                }) { IsBackground = true, Priority = System.Threading.ThreadPriority.BelowNormal }.Start();
                System.Threading.ThreadPool.QueueUserWorkItem(_ => Composer.Warm());
                // While the window is being built, the code its first pictures need.
                Ahead.Compile(typeof(UpdateRing), typeof(TabBar), typeof(TaskBar), typeof(StatusLine), typeof(Signs), typeof(FlatButton), typeof(Transition), typeof(Composer), typeof(TuneList), typeof(TuneContents), typeof(TunePage));
                form = new MainForm();
                if (tab >= 1 && tab <= 5) form.StartTab = tab - 1;
                if (paths.Length > 0) form.StartPaths = paths;
                FullText.Start();
                Application.Run(form);
                GC.KeepAlive(store);   // held for as long as the window is open
                store.Dispose();
            }
            return 0;
        }

        /// <summary>Gives the running copy the paths this start was asked to open (it shows them on the Install tab).</summary>
        static void SendPaths(string[] paths)
        {
            IntPtr window = IntPtr.Zero, res = IntPtr.Zero;
            // The running copy may still be opening its window.
            for (int i = 0; i < 20 && window == IntPtr.Zero; i++)
            {
                if (i > 0) Thread.Sleep(250);
                EnumWindows((h, p) => { if (GetProp(h, WindowMark) == IntPtr.Zero) return true; window = h; return false; }, IntPtr.Zero);
            }
            if (window != IntPtr.Zero)
            {
                string text = string.Join("\n", paths);
                IntPtr mem = Marshal.StringToHGlobalUni(text);
                try
                {
                    var cds = new COPYDATASTRUCT { dwData = (IntPtr)PathsTag, cbData = (text.Length + 1) * 2, lpData = mem };
                    // Not for ever: a running copy that hangs (or sits in a modal loop) must not hang this start too.
                    SendMessageTimeout(window, 0x4A /* WM_COPYDATA */, IntPtr.Zero, ref cds, 0x0002 /* SMTO_ABORTIFHUNG */, 10000, out res);
                }
                finally { Marshal.FreeHGlobal(mem); }
                if (res != IntPtr.Zero) return;
            }
            MessageBox.Show(L.T("DriveUP уже открыт, но не отвечает. Добавьте файлы в его окне на вкладке «Установка».", "DriveUP is already open but does not answer. Add the files in its window, on the Install tab."),
                "DriveUP", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        delegate bool WindowVisitor(IntPtr window, IntPtr param);
        [DllImport("user32.dll")] static extern bool EnumWindows(WindowVisitor visit, IntPtr param);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetProp(IntPtr window, string name);
    }
}
