using System;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;

namespace DriveUp
{
    /// <summary>
    /// Proxies that ask who you are (407). First the Windows account DriveUP runs as (company proxies: Kerberos / NTLM,
    /// no password leaves the PC); when the proxy refuses that or wants a password of its own, the person types it into
    /// Windows' own sign-in window. It is kept in memory until DriveUP closes and is never written anywhere.
    /// </summary>
    static class ProxyLogin
    {
        class Logins : ICredentials
        {
            /// <summary>Typed logins, each for the proxy (host:port) that refused.</summary>
            readonly System.Collections.Generic.Dictionary<string, NetworkCredential> typed = new System.Collections.Generic.Dictionary<string, NetworkCredential>(StringComparer.OrdinalIgnoreCase);
            /// <summary>The proxy that asked last, and the one that refused last (whose login the window asks for).</summary>
            volatile string asked = "";
            public volatile string RefusedBy = "";

            public void Refused() { RefusedBy = asked; }
            public void Keep(NetworkCredential login) { lock (typed) typed[RefusedBy] = login; }
            public bool Has(string proxy) { lock (typed) return typed.ContainsKey(proxy); }

            public NetworkCredential GetCredential(Uri uri, string type)
            {
                asked = uri != null ? uri.Authority : "";
                NetworkCredential login;
                // Only the proxy it was typed for gets it: on another network a stranger's proxy would collect the password.
                lock (typed) if (typed.TryGetValue(uri != null ? uri.Authority : "", out login)) return login;
                // The Windows account only where it is proven without sending the password: never as Basic or Digest.
                bool windows = "Negotiate".Equals(type, StringComparison.OrdinalIgnoreCase) || "NTLM".Equals(type, StringComparison.OrdinalIgnoreCase) ||
                               "Kerberos".Equals(type, StringComparison.OrdinalIgnoreCase);
                return windows ? CredentialCache.DefaultNetworkCredentials : null;
            }
        }

        static readonly Logins logins = new Logins();
        static volatile bool needed;

        /// <summary>A proxy refused the last request (407): the sign-in is offered.</summary>
        public static bool Needed { get { return needed; } }
        public static bool HasTyped { get { return logins.Has(logins.RefusedBy); } }

        /// <summary>Once at start: every web request of the program uses Windows' proxy settings with these logins.</summary>
        public static void Install()
        {
            try
            {
                var p = WebRequest.DefaultWebProxy;
                if (p != null) p.Credentials = logins;
                // Another network, another proxy (or none): the offer to sign in is about the old one.
                System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += (s, e) => needed = false;
            }
            catch { }
        }

        /// <summary>Called wherever a request's error is put into words.</summary>
        public static void Refused() { logins.Refused(); needed = true; }

        public static void Set(string user, string password)
        {
            string domain = "";
            int i = user.IndexOf('\\');
            if (i > 0) { domain = user.Substring(0, i); user = user.Substring(i + 1); }
            logins.Keep(new NetworkCredential(user, password, domain));
            needed = false;
        }

        // ---------- Windows' sign-in window ----------

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct CREDUI_INFO { public int Size; public IntPtr Parent; public string Message, Caption; public IntPtr Banner; }
        [DllImport("credui.dll", CharSet = CharSet.Unicode)]
        static extern int CredUIPromptForWindowsCredentialsW(ref CREDUI_INFO info, int error, ref uint package, IntPtr inBuf, uint inLen, out IntPtr outBuf, out uint outLen, IntPtr save, int flags);
        [DllImport("credui.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CredUnPackAuthenticationBufferW(int flags, IntPtr buf, uint len, StringBuilder user, ref int userLen, StringBuilder domain, ref int domainLen, StringBuilder password, ref int passwordLen);
        [DllImport("ole32.dll")] static extern void CoTaskMemFree(IntPtr p);
        [DllImport("kernel32.dll", EntryPoint = "RtlZeroMemory")] static extern void ZeroMemory(IntPtr p, IntPtr len);

        /// <summary>Asks for the proxy's user name and password; false when the person closed the window.</summary>
        public static bool Ask(IntPtr owner)
        {
            var info = new CREDUI_INFO
            {
                Parent = owner,
                Caption = L.T("Вход на прокси-сервер", "Proxy sign-in") + (logins.RefusedBy.Length > 0 ? " " + logins.RefusedBy : ""),
                Message = L.T("Имя и пароль для выхода в интернет. DriveUP забудет их, когда закроется.", "The name and password for Internet access. DriveUP forgets them when it closes."),
            };
            info.Size = Marshal.SizeOf(typeof(CREDUI_INFO));
            uint package = 0, len;
            IntPtr buf;
            if (CredUIPromptForWindowsCredentialsW(ref info, HasTyped ? 1326 /* wrong name or password */ : 0, ref package, IntPtr.Zero, 0, out buf, out len, IntPtr.Zero, 1 /* GENERIC */) != 0) return false;
            try
            {
                int u = 514, d = 338, p = 514;
                var user = new StringBuilder(u);
                var domain = new StringBuilder(d);
                var password = new StringBuilder(p);
                if (!CredUnPackAuthenticationBufferW(0, buf, len, user, ref u, domain, ref d, password, ref p) || user.Length == 0) return false;
                Set(domain.Length > 0 ? domain + "\\" + user : user.ToString(), password.ToString());
                password.Clear();
                return true;
            }
            finally
            {
                if (buf != IntPtr.Zero)
                {
                    ZeroMemory(buf, (IntPtr)(long)len);
                    CoTaskMemFree(buf);
                }
            }
        }
    }
}
