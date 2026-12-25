using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.Win32;

namespace DriveUp
{
    /// <summary>
    /// The one way DriveUP restarts the PC. Every tab goes through here: a firmware update staged on one tab is
    /// flashed by a restart asked for on any other, and without the charger that restart must not begin.
    /// </summary>
    static class Restart
    {
        /// <summary>The volatile key of <see cref="PendingRestart"/>: gone after a real restart, kept when only DriveUP is closed.</summary>
        const string Session = @"SOFTWARE\DriveUP.Session";
        static volatile bool firmware;
        static bool asking;

        /// <summary>A firmware (BIOS) update was handed to Windows: the next restart flashes it. Any thread.</summary>
        public static void FirmwareStaged()
        {
            firmware = true;
            PendingRestart.Mark(true);
            try
            {
                using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var k = hklm.CreateSubKey(Session, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryOptions.Volatile))
                    k.SetValue("Firmware", 1, RegistryValueKind.DWord);
            }
            catch { }
        }

        /// <summary>
        /// The next restart flashes firmware: staged by DriveUP since Windows started, or by Windows itself (the
        /// firmware device then waits for a restart, problem 14). UI thread (reads the shared device list).
        /// </summary>
        public static bool FirmwarePending
        {
            get
            {
                if (firmware) return true;
                try
                {
                    using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                    using (var k = hklm.OpenSubKey(Session))
                        if (k != null && k.GetValue("Firmware") != null) return true;
                }
                catch { }
                return Inventory.Devices.Any(d => d.Problem == 14 && Firmware.Is(d));
            }
        }

        /// <summary>
        /// Asks to restart and restarts. message: why, in the page's own words; null: what
        /// <see cref="PendingRestart"/> knows. The firmware note and the charger check are added here. UI thread.
        /// </summary>
        public static void Ask(IHost host, string message)
        {
            // Two jobs that end together ask once.
            if (asking || host.Window.IsDisposed) return;
            if (string.IsNullOrEmpty(message))
            {
                string why = PendingRestart.Reason();
                message = L.T("Windows ждёт перезагрузки", "Windows is waiting for a restart") + (why != null ? ": " + why : "") + ".\n" +
                          L.T("Сохраните открытые документы и перезагрузите компьютер.", "Save your open documents and restart the PC.");
            }
            asking = true;
            try
            {
                if (ThemedDialog.Confirm(host.Window, L.T("Нужна перезагрузка", "Restart needed"),
                        message + (FirmwarePending ? Firmware.RestartNote : ""), L.T("Перезагрузить", "Restart now"), "@refresh", false))
                    Now(host);
            }
            finally { asking = false; }
        }

        /// <summary>
        /// Restarts without asking again (the person has just said yes). Not while an install runs, and not into a
        /// firmware flash without the charger. UI thread.
        /// </summary>
        public static void Now(IHost host)
        {
            // Behind a hung install nothing else can start, and a restart is what helps: then it is not held back.
            if (!Abandoned.Any && !host.CanStartOperation()) return;
            string problem = FirmwarePending ? Firmware.PowerProblem() : null;
            if (problem != null)
            {
                ThemedDialog.Info(host.Window, L.T("Сначала подключите зарядку", "Plug in the charger first"), problem, true);
                return;
            }
            try { UserShell.RestartPc(); }
            catch (Exception ex) { host.ShowToast(L.T("Перезагрузка не началась: ", "The restart did not start: ") + ex.Message, ToastKind.Error); }
        }
    }

    /// <summary>
    /// Threads DriveUP stopped waiting for: a hung driver install, an installer that outlived its time limit. While
    /// one lives, a second install or a driver removal must not start on top of it. Any thread.
    /// </summary>
    static class Abandoned
    {
        static readonly List<Thread> threads = new List<Thread>();

        public static void Add(Thread t)
        {
            if (t == null) return;
            lock (threads) if (!threads.Contains(t)) threads.Add(t);
        }

        public static bool Any
        {
            get
            {
                lock (threads)
                {
                    threads.RemoveAll(t => !t.IsAlive);
                    return threads.Count > 0;
                }
            }
        }
    }
}
