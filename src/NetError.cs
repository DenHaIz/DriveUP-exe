using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace DriveUp
{
    enum NetState { Ok, NoNetwork, NoInternet }

    /// <summary>Network trouble in plain words, and a quick look at whether the Internet is there at all.</summary>
    static class NetError
    {
        /// <summary>
        /// What went wrong, for a person: "no Internet or DNS", "check the date and time", "the proxy wants a
        /// sign-in", "not enough disk space"… Errors DriveUP raised itself keep their own text.
        /// </summary>
        public static string Describe(Exception ex)
        {
            if (ex == null) return "";
            if (ex is OperationCanceledException) return L.T("отменено", "cancelled");
            for (var e = ex; e != null; e = e.InnerException)
            {
                var we = e as WebException;
                if (we != null)
                {
                    string s = Web(we);
                    if (s != null) return s;
                }
                var se = e as SocketException;
                if (se != null)
                {
                    string s = Socket(se.SocketErrorCode);
                    if (s != null) return s;
                }
                if (DiskFull(e)) return L.T("на диске не хватает места — освободите место и повторите", "the disk is full — free some space and try again");
            }
            return ex.Message;
        }

        static string Web(WebException we)
        {
            switch (we.Status)
            {
                case WebExceptionStatus.NameResolutionFailure:
                    return L.T("нет интернета или не работает DNS: сервер не найден", "no Internet or DNS is not working: the server was not found");
                case WebExceptionStatus.ProxyNameResolutionFailure:
                    return L.T("не найден прокси-сервер из настроек Windows", "the proxy server in the Windows settings was not found");
                case WebExceptionStatus.ConnectFailure:
                    return L.T("не удалось подключиться к серверу — проверьте интернет, брандмауэр или прокси", "could not connect to the server — check the Internet, the firewall or the proxy");
                case WebExceptionStatus.Timeout:
                    return L.T("сервер не ответил вовремя — интернет слишком медленный или нестабильный", "the server did not answer in time — the Internet is too slow or unstable");
                case WebExceptionStatus.TrustFailure:
                    return L.T("сертификат сервера не принят — проверьте дату и время на компьютере или проверку HTTPS в антивирусе", "the server's certificate was not accepted — check the PC's date and time or the antivirus HTTPS scanning");
                case WebExceptionStatus.SecureChannelFailure:
                    return L.T("не удалось установить защищённое соединение — его прерывает антивирус, прокси или сеть", "a secure connection could not be set up — an antivirus, a proxy or the network breaks it");
                case WebExceptionStatus.ConnectionClosed:
                case WebExceptionStatus.ReceiveFailure:
                case WebExceptionStatus.SendFailure:
                case WebExceptionStatus.KeepAliveFailure:
                case WebExceptionStatus.PipelineFailure:
                    return L.T("соединение оборвалось — интернет нестабилен, попробуйте ещё раз", "the connection dropped — the Internet is unstable, try again");
                case WebExceptionStatus.ProtocolError:
                    var resp = we.Response as HttpWebResponse;
                    if (resp == null) return null;
                    int code = (int)resp.StatusCode;
                    if (code == 407)
                    {
                        ProxyLogin.Refused();
                        return L.T("прокси-сервер просит имя и пароль — в него можно войти", "the proxy server asks for a name and password — you can sign in to it");
                    }
                    if (code == 403) return L.T("сервер отказал в доступе (403)", "the server refused access (403)");
                    if (code == 404 || code == 410) return L.T("файла на сервере больше нет (" + code + ") — проверьте обновления заново", "the file is no longer on the server (" + code + ") — check for updates again");
                    if (code == 429) return L.T("сервер просит подождать (слишком много запросов) — попробуйте через несколько минут", "the server asks to wait (too many requests) — try again in a few minutes");
                    if (code >= 500) return L.T("сервер временно не работает (" + code + ") — попробуйте позже", "the server is down for now (" + code + ") — try later");
                    return L.T("сервер ответил ошибкой ", "the server answered with error ") + code;
            }
            return null;
        }

        static string Socket(SocketError code)
        {
            switch (code)
            {
                case SocketError.TimedOut: return L.T("сервер не ответил вовремя — интернет слишком медленный или нестабильный", "the server did not answer in time — the Internet is too slow or unstable");
                case SocketError.ConnectionReset:
                case SocketError.ConnectionAborted:
                case SocketError.NetworkReset:
                    return L.T("соединение оборвалось — интернет нестабилен, попробуйте ещё раз", "the connection dropped — the Internet is unstable, try again");
                case SocketError.NetworkDown:
                case SocketError.NetworkUnreachable:
                case SocketError.HostUnreachable:
                    return L.T("нет подключения к сети", "no network connection");
                case SocketError.HostNotFound:
                case SocketError.TryAgain:
                case SocketError.NoData:
                    return L.T("нет интернета или не работает DNS: сервер не найден", "no Internet or DNS is not working: the server was not found");
            }
            return null;
        }

        /// <summary>ERROR_DISK_FULL / ERROR_HANDLE_DISK_FULL.</summary>
        static bool DiskFull(Exception e)
        {
            if (!(e is IOException)) return false;
            int hr = Marshal.GetHRForException(e) & 0xFFFF;
            return hr == 112 || hr == 39;
        }

        /// <summary>
        /// A quick look (about 12 s at the very most) before a check: no network adapter connected; no way to the
        /// catalog's server nor to Windows' own Internet test server (DNS or TCP); or fine. Behind a proxy the
        /// direct way may be closed while the proxy works, so there it says Ok and the requests themselves tell.
        /// </summary>
        public static NetState Probe()
        {
            try { if (!NetworkInterface.GetIsNetworkAvailable()) return NetState.NoNetwork; }
            catch { }
            // Two hosts: a network that closes one of them only is not "no Internet".
            if (Reach("www.catalog.update.microsoft.com", 443, 4000) || Reach("www.msftconnecttest.com", 80, 4000)) return NetState.Ok;
            return NetState.NoInternet;
        }

        static bool Reach(string host, int port, int timeoutMs)
        {
            try
            {
                var uri = new Uri("https://" + host + "/");
                var proxy = WebRequest.DefaultWebProxy;
                if (proxy != null && !proxy.IsBypassed(uri) && proxy.GetProxy(uri) != uri) return true;
            }
            catch { }
            try
            {
                var ar = Dns.BeginGetHostAddresses(host, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(timeoutMs)) return false;
                var ips = Dns.EndGetHostAddresses(ar);
                // One address of each kind, IPv4 first: a global IPv6 address with broken IPv6 routing is common, and
                // the real requests fall back to IPv4 there.
                var tries = ips.Where(i => i.AddressFamily == AddressFamily.InterNetwork).Take(1)
                               .Concat(ips.Where(i => i.AddressFamily == AddressFamily.InterNetworkV6).Take(1)).ToList();
                foreach (var ip in tries)
                    using (var c = new TcpClient(ip.AddressFamily))
                    {
                        var cr = c.BeginConnect(ip, port, null, null);
                        bool ok = cr.AsyncWaitHandle.WaitOne(timeoutMs / 2) && c.Connected;
                        try { if (ok) c.EndConnect(cr); } catch { ok = false; }
                        if (ok) return true;
                    }
                return false;
            }
            catch { return false; }
        }

        public static string StateText(NetState s)
        {
            return s == NetState.NoNetwork
                ? L.T("нет подключения к сети — подключите кабель или Wi-Fi", "no network connection — plug in a cable or join Wi-Fi")
                : L.T("нет доступа в интернет — проверьте подключение", "no Internet access — check the connection");
        }
    }

    /// <summary>Keeps the PC from falling asleep while DriveUP is busy (a download or a driver install half done). UI thread only.</summary>
    static class KeepAwake
    {
        [DllImport("kernel32.dll")]
        static extern uint SetThreadExecutionState(uint flags);
        const uint ES_CONTINUOUS = 0x80000000, ES_SYSTEM_REQUIRED = 0x00000001;

        static bool on;

        /// <summary>
        /// The state belongs to the calling thread, so it is set and cleared on the UI thread, which lives as long
        /// as DriveUP does. Only idle sleep is held off: the screen still turns off, and the lid or Sleep still work.
        /// </summary>
        public static void Set(bool awake)
        {
            if (awake == on) return;
            on = awake;
            try { SetThreadExecutionState(awake ? ES_CONTINUOUS | ES_SYSTEM_REQUIRED : ES_CONTINUOUS); } catch { }
        }
    }
}
