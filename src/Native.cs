using System;
using System.Runtime.InteropServices;

namespace DriveUp
{
    static class Native
    {
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        public static extern int SetWindowTheme(IntPtr hwnd, string subAppName, string subIdList);
    }
}
