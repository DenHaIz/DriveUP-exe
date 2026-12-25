using Microsoft.Win32;

namespace DriveUp
{
    /// <summary>
    /// Whether Windows waits for a restart, and why. Counted: Windows Update, component servicing and what DriveUP
    /// itself did since Windows started. Not counted: PendingFileRenameOperations alone — antiviruses and the printer
    /// driver leave files there for weeks, and "restart needed" would never go away.
    /// </summary>
    static class PendingRestart
    {
        const string Wu = @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired";
        const string Cbs = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending";
        /// <summary>A volatile key: Windows drops it by itself when it really restarts (Fast Startup's shutdown does not count).</summary>
        const string Own = @"SOFTWARE\DriveUP.Session";

        /// <summary>DriveUP installed something or changed a setting that works only after a restart. Any thread.</summary>
        public static void Mark(bool driver)
        {
            try
            {
                using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var k = hklm.CreateSubKey(Own, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryOptions.Volatile))
                    k.SetValue(driver ? "Driver" : "Settings", 1, RegistryValueKind.DWord);
            }
            catch { }
        }

        /// <summary>Why a restart is waited for, in a few words; null when it is not. Registry reads only.</summary>
        public static string Reason()
        {
            try
            {
                using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                {
                    using (var k = hklm.OpenSubKey(Own))
                    {
                        if (k != null && k.GetValue("Driver") != null) return L.T("установлены драйверы", "drivers were installed");
                        bool settings = k != null && k.GetValue("Settings") != null;
                        if (Exists(hklm, Wu) || Exists(hklm, Cbs)) return L.T("обновления Windows", "Windows updates");
                        return settings ? L.T("изменены настройки", "settings were changed") : null;
                    }
                }
            }
            catch { return null; }
        }

        static bool Exists(RegistryKey root, string path)
        {
            using (var k = root.OpenSubKey(path)) return k != null;
        }
    }
}
