using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace DriveUp
{
    /// <summary>
    /// The Windows this runs on: native processor architecture (not the process's — under x64 emulation on ARM64 the
    /// environment says AMD64) and the build number (Environment.OSVersion without a manifest entry says 9200).
    /// </summary>
    static class OsInfo
    {
        const ushort IMAGE_FILE_MACHINE_I386 = 0x014C, IMAGE_FILE_MACHINE_AMD64 = 0x8664, IMAGE_FILE_MACHINE_ARM64 = 0xAA64;

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool IsWow64Process2(IntPtr process, out ushort processMachine, out ushort nativeMachine);

        /// <summary>"amd64", "x86" or "arm64" — the names INF decorations, catalogs and downloads use.</summary>
        public static readonly string Native = DetectNative();
        public static bool Arm64 { get { return Native == "arm64"; } }
        public static bool X64 { get { return Native == "amd64"; } }

        /// <summary>Build number (19045, 22631, 26100, 26200, 26300…); 0 when unknown.</summary>
        public static readonly int Build = ReadBuild();

        static string DetectNative()
        {
            try
            {
                ushort proc, native;
                if (IsWow64Process2(Process.GetCurrentProcess().Handle, out proc, out native))
                {
                    if (native == IMAGE_FILE_MACHINE_ARM64) return "arm64";
                    if (native == IMAGE_FILE_MACHINE_AMD64) return "amd64";
                    if (native == IMAGE_FILE_MACHINE_I386) return "x86";
                }
            }
            catch { }   // before Windows 10 1511: no IsWow64Process2 (and no ARM64)
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Environment"))
                {
                    string a = k != null ? Convert.ToString(k.GetValue("PROCESSOR_ARCHITECTURE")) : "";
                    if (string.Equals(a, "ARM64", StringComparison.OrdinalIgnoreCase)) return "arm64";
                }
            }
            catch { }
            return Environment.Is64BitOperatingSystem ? "amd64" : "x86";
        }

        static int ReadBuild()
        {
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    int b;
                    if (k != null && int.TryParse(Convert.ToString(k.GetValue("CurrentBuildNumber")), out b)) return b;
                }
            }
            catch { }
            return 0;
        }
    }
}
