using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;

namespace DriveUp
{
    /// <summary>A driver Windows Update (the Microsoft catalog) offers for this PC.</summary>
    class DriverUpdate
    {
        public object Com;
        public string Id = "", Title = "", Model = "", ClassKey = "", HardwareId = "", VersionText = "";
        public DateTime? Date;
        public long Size = -1;
        public Device Device;
        public bool Checked = true;
        /// <summary>Older by date than what the device runs on: shown, but not ticked by itself.</summary>
        public bool Older;
        /// <summary>Text shown while installing ("downloading…", "installed", an error).</summary>
        public string Status = "";
        public bool Installed, Failed;

        public string DisplayName
        {
            get { return Model.Length > 0 ? Model : Title; }
        }
    }

    class UpdateResult
    {
        public readonly List<DriverUpdate> Installed = new List<DriverUpdate>();
        public readonly List<DriverUpdate> Failed = new List<DriverUpdate>();
        public bool RebootRequired;
        public string Error;
    }

    // WUA callbacks: BeginDownload/BeginInstall want them; progress itself is polled from the job.
    // Public, so that COM can see them (non-public types are never visible to COM).
    [ComImport, Guid("8C3F1CDD-6173-4591-AEBD-A56A53CA77C1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IDownloadProgressChangedCallback
    {
        void Invoke([MarshalAs(UnmanagedType.IUnknown)] object job, [MarshalAs(UnmanagedType.IUnknown)] object args);
    }

    [ComImport, Guid("77254866-9F5B-4C8E-B9E2-C77A8530D64B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IDownloadCompletedCallback
    {
        void Invoke([MarshalAs(UnmanagedType.IUnknown)] object job, [MarshalAs(UnmanagedType.IUnknown)] object args);
    }

    [ComImport, Guid("88AEE058-D4B0-4725-A2F1-814A67AE964C"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface ISearchCompletedCallback
    {
        void Invoke([MarshalAs(UnmanagedType.IUnknown)] object job, [MarshalAs(UnmanagedType.IUnknown)] object args);
    }

    [ComImport, Guid("E01402D5-F8DA-43BA-A012-38894BD048F1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IInstallationProgressChangedCallback
    {
        void Invoke([MarshalAs(UnmanagedType.IUnknown)] object job, [MarshalAs(UnmanagedType.IUnknown)] object args);
    }

    [ComImport, Guid("45F4F6F3-D602-4F98-9A8A-3EFA152AD2D3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IInstallationCompletedCallback
    {
        void Invoke([MarshalAs(UnmanagedType.IUnknown)] object job, [MarshalAs(UnmanagedType.IUnknown)] object args);
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public class WuCallbacks : IDownloadProgressChangedCallback, IDownloadCompletedCallback,
        IInstallationProgressChangedCallback, IInstallationCompletedCallback, ISearchCompletedCallback
    {
        void ISearchCompletedCallback.Invoke(object job, object args) { }
        void IDownloadProgressChangedCallback.Invoke(object job, object args) { }
        void IDownloadCompletedCallback.Invoke(object job, object args) { }
        void IInstallationProgressChangedCallback.Invoke(object job, object args) { }
        void IInstallationCompletedCallback.Invoke(object job, object args) { }
    }

    /// <summary>
    /// Driver updates through the Windows Update Agent: the same catalog Windows Settings uses, so
    /// everything offered is signed and meant for this hardware. Searches go to Microsoft's servers
    /// directly (not a company WSUS, which usually carries no drivers), falling back to the default.
    /// </summary>
    static class WinUpdate
    {
        static volatile bool abort;

        /// <summary>Asks Windows Update to stop the download / install that is running (it finishes or rolls back the current one).</summary>
        public static void RequestAbort() { abort = true; }

        /// <summary>Called on the UI thread before an install starts: a stop asked for after this point is kept.</summary>
        public static void ResetAbort() { abort = LeftInstalling = false; }

        /// <summary>The last install was left (stopped, or past its time) while Windows Update was still putting drivers in place.</summary>
        public static volatile bool LeftInstalling;

        /// <summary>Nobody waits for this job any more, but as long as it runs no other install or removal may start.</summary>
        static void LeaveBehind(dynamic job)
        {
            LeftInstalling = true;
            var th = new Thread(() =>
            {
                // (A call that never returns keeps the thread alive: right, the agent is stuck then.)
                try { while (!(bool)job.IsCompleted) Thread.Sleep(1000); } catch { }
            }) { IsBackground = true, Name = "wu-left" };
            th.SetApartmentState(ApartmentState.MTA);
            th.Start();
            Abandoned.Add(th);
        }

        static Exception Cancelled() { return new OperationCanceledException(L.T("операция отменена", "the operation was cancelled")); }

        const string Criteria = "IsInstalled=0 and Type='Driver' and IsHidden=0";

        static dynamic NewSession()
        {
            var t = Type.GetTypeFromProgID("Microsoft.Update.Session");
            if (t == null) throw new InvalidOperationException(L.T("Служба Windows Update недоступна", "Windows Update is not available"));
            dynamic session = Activator.CreateInstance(t);
            try { session.ClientApplicationID = "DriveUP"; } catch { }
            return session;
        }

        /// <summary>
        /// How long a search may take. Usually half a minute to two; with no answer from Microsoft's servers
        /// (network, proxy, the agent busy with its own scan or a pending restart) a search never completes.
        /// </summary>
        public static TimeSpan SearchLimit = TimeSpan.FromMinutes(4);

        class SearchRun
        {
            public volatile bool GiveUp;
        }

        /// <summary>
        /// Watches a download or install job: no move at all for too long, the whole thing far too long, or no end a
        /// minute after "stop" was asked — then it is given up (asked to abort, and left behind: after RequestAbort the
        /// agent's End calls can block for good). Before, a stuck agent kept the ring spinning and the window open forever.
        /// </summary>
        class Stall
        {
            readonly TimeSpan still, limit;
            readonly DateTime started = DateTime.UtcNow;
            DateTime moved = DateTime.UtcNow, abortAt = DateTime.MinValue;
            string last;

            public Stall(TimeSpan still, TimeSpan limit)
            {
                this.still = still;
                this.limit = limit;
            }

            public void Saw(string state)
            {
                if (state == last) return;
                last = state;
                moved = DateTime.UtcNow;
            }

            public void Check(dynamic job, string what)
            {
                var now = DateTime.UtcNow;
                if (abort)
                {
                    if (abortAt == DateTime.MinValue) abortAt = now;
                    else if (now - abortAt > TimeSpan.FromSeconds(60)) throw Cancelled();
                    return;
                }
                if (now - moved < still && now - started < limit) return;
                try { job.RequestAbort(); } catch { }
                throw new TimeoutException(string.Format(L.T("Windows Update завис: {0} не продвигается {1} мин — перезагрузите компьютер и попробуйте снова",
                                                             "Windows Update is stuck: {0} has not moved for {1} min — restart the PC and try again"),
                    what, (int)Math.Round((now - (now - started >= limit ? started : moved)).TotalMinutes)));
            }
        }

        /// <summary>
        /// Takes from half a minute to a few minutes, at most SearchLimit. The agent is called on a worker thread
        /// that is simply left behind at the limit: after RequestAbort even EndSearch and CleanUp can block for good.
        /// </summary>
        public static List<DriverUpdate> Search(Func<bool> stop = null)
        {
            var run = new SearchRun();
            List<DriverUpdate> list = null;
            Exception error = null;
            var th = new Thread(() =>
            {
                try { list = SearchNow(run); }
                catch (Exception ex) { error = ex; }
            }) { IsBackground = true, Name = "wu-search" };
            th.SetApartmentState(ApartmentState.MTA);
            th.Start();
            // Stopped by the person: the agent's job is asked to abort and left behind, like at the time limit.
            var until = DateTime.UtcNow + SearchLimit;
            bool ended;
            while (!(ended = th.Join(200)) && DateTime.UtcNow < until)
                if (stop != null && stop())
                {
                    run.GiveUp = true;
                    throw Cancelled();
                }
            if (!ended)
            {
                run.GiveUp = true;
                throw new TimeoutException(L.T("Windows Update не ответил за " + (int)SearchLimit.TotalMinutes + " мин — проверьте интернет или попробуйте позже",
                                               "Windows Update did not answer in " + (int)SearchLimit.TotalMinutes + " min — check the Internet connection or try later"));
            }
            if (error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
            return list;
        }

        static List<DriverUpdate> SearchNow(SearchRun run)
        {
            dynamic session = NewSession();
            dynamic searcher = session.CreateUpdateSearcher();
            searcher.Online = true;
            var cb = new WuCallbacks();
            dynamic job;
            bool direct = true;
            try
            {
                searcher.ServerSelection = 2;   // ssWindowsUpdate
                job = searcher.BeginSearch(Criteria, cb, null);
            }
            catch (COMException)
            {
                // Policy may forbid going to Windows Update directly: use whatever this PC is set up for. Only the
                // setting-up falls back — a network or agent error during the search itself is reported as such
                // (searching again on a WSUS server, which has no drivers, said "all up to date").
                direct = false;
                searcher = session.CreateUpdateSearcher();
                searcher.Online = true;
                job = searcher.BeginSearch(Criteria, cb, null);
            }
            dynamic result;
            try { result = SearchAsync(searcher, job, run); }
            catch (COMException ex)
            {
                // The same refusal may come only with the answer: these codes mean policy and nothing else.
                if (!direct || run.GiveUp || !RefusedByPolicy(ex.ErrorCode)) throw;
                searcher = session.CreateUpdateSearcher();
                searcher.Online = true;
                job = searcher.BeginSearch(Criteria, cb, null);
                result = SearchAsync(searcher, job, run);
            }
            if (result == null) return null;   // given up: nobody waits for it any more

            // 4 = failed, 5 = aborted: not the same as "nothing found".
            int rc = 2;
            try { rc = (int)result.ResultCode; } catch { }
            if (rc == 4 || rc == 5)
                throw new InvalidOperationException(L.T("Windows Update не смог завершить поиск — попробуйте позже", "Windows Update could not finish the search — try later"));

            var list = new List<DriverUpdate>();
            var seen = new HashSet<string>();
            foreach (dynamic u in result.Updates)
            {
                var d = new DriverUpdate { Com = u };
                try { d.Id = (string)u.Identity.UpdateID; } catch { }
                if (d.Id.Length > 0 && !seen.Add(d.Id)) continue;
                d.Title = Str(() => u.Title);
                d.Model = Str(() => u.DriverModel);
                d.ClassKey = Str(() => u.DriverClass);
                d.HardwareId = Str(() => u.DriverHardwareID);
                try { d.Date = ((DateTime)u.DriverVerDate).Date; } catch { }
                try { d.Size = Convert.ToInt64(u.MaxDownloadSize); } catch { }
                d.VersionText = VersionFromTitle(d.Title);
                // BIOS / UEFI: flashed at the restart and only on mains power — never ticked by itself.
                d.Checked = !Firmware.Is(d);
                list.Add(d);
            }
            return list;
        }

        /// <summary>Policy keeps this PC from going to Windows Update directly.</summary>
        static bool RefusedByPolicy(int hr)
        {
            return (uint)hr == 0x8024500C /* WU_E_REDIRECTOR_CONNECT_POLICY */ || (uint)hr == 0x8024002E /* WU_E_WU_DISABLED */;
        }

        /// <summary>
        /// Windows Update itself waits for a restart: it may refuse to install until then. Asked on a thread of its own
        /// and for at most 3 seconds (a stuck agent must not freeze the window); no answer counts as "no".
        /// </summary>
        public static bool RestartPending()
        {
            bool pending = false;
            var th = new Thread(() =>
            {
                try
                {
                    dynamic info = Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.SystemInfo"));
                    pending = (bool)info.RebootRequired;
                }
                catch { }
            }) { IsBackground = true, Name = "wu-restart" };
            th.SetApartmentState(ApartmentState.MTA);
            th.Start();
            return th.Join(3000) && pending;
        }

        /// <summary>The search as a job, so that it can be aborted when the caller gives up (null then).</summary>
        static dynamic SearchAsync(dynamic searcher, dynamic job, SearchRun run)
        {
            while (!(bool)job.IsCompleted)
            {
                if (run.GiveUp)
                {
                    try { job.RequestAbort(); } catch { }
                    return null;
                }
                Thread.Sleep(200);
            }
            try { return searcher.EndSearch(job); }
            finally { try { job.CleanUp(); } catch { } }
        }

        static string Str(Func<object> get)
        {
            try
            {
                var v = get();
                return v == null ? "" : v.ToString().Trim();
            }
            catch { return ""; }
        }

        /// <summary>Titles look like "Intel - Display - 31.0.101.4502": the version is the dotted number at the end ("802.11ac" is none).</summary>
        public static string VersionFromTitle(string title)
        {
            var m = Regex.Match(title ?? "", @"(?<![\d.])(\d+(?:\.\d+){1,3})\)?\s*$");
            return m.Success && m.Groups[1].Value != "802.11" ? m.Groups[1].Value : "";
        }

        /// <summary>
        /// Downloads, then installs. <paramref name="progress"/>(phase, 0..1, index): phase 0 = download,
        /// 1 = install; index = the update being worked on. Needs administrator rights.
        /// </summary>
        public static UpdateResult Install(List<DriverUpdate> updates, Action<int, float, int> progress)
        {
            var result = new UpdateResult();
            dynamic session = NewSession();
            var collType = Type.GetTypeFromProgID("Microsoft.Update.UpdateColl");
            dynamic toDownload = Activator.CreateInstance(collType);
            foreach (var u in updates)
            {
                dynamic com = u.Com;
                try { if (!(bool)com.EulaAccepted) com.AcceptEula(); } catch { }
                toDownload.Add(com);
            }

            if (abort) throw Cancelled();
            // ----- download -----
            progress(0, 0, 0);
            dynamic downloader = session.CreateUpdateDownloader();
            downloader.Updates = toDownload;
            dynamic dres = null;
            var cb = new WuCallbacks();
            // Always the asynchronous call: the synchronous one (once a fallback for old agents) has no timeout and
            // cannot be stopped. Every supported Windows has BeginDownload; its error is the result.
            dynamic job = downloader.BeginDownload(cb, cb, null);
            {
                var watch = new Stall(TimeSpan.FromMinutes(20), TimeSpan.FromHours(3));
                while (!(bool)job.IsCompleted)
                {
                    if (abort) { try { job.RequestAbort(); } catch { } }
                    try
                    {
                        dynamic pr = job.GetProgress();
                        int pct = (int)pr.PercentComplete, idx = (int)pr.CurrentUpdateIndex;
                        progress(0, pct / 100f, idx);
                        watch.Saw(pct + "|" + idx + "|" + Convert.ToInt64(pr.TotalBytesDownloaded));
                    }
                    catch { }
                    watch.Check(job, L.T("скачивание", "the download"));
                    Thread.Sleep(150);
                }
                dres = downloader.EndDownload(job);
            }
            progress(0, 1, updates.Count - 1);

            if (abort) throw Cancelled();
            dynamic toInstall = Activator.CreateInstance(collType);
            var installing = new List<DriverUpdate>();
            for (int i = 0; i < updates.Count; i++)
            {
                dynamic com = updates[i].Com;
                bool ok = false;
                try { ok = (bool)com.IsDownloaded; } catch { }
                if (ok)
                {
                    toInstall.Add(com);
                    installing.Add(updates[i]);
                }
                else
                {
                    int hr = 0;
                    try { hr = (int)dres.GetUpdateResult(i).HResult; } catch { }
                    updates[i].Failed = true;
                    updates[i].Status = L.T("Не скачалось", "Download failed") + (hr != 0 ? ": " + ErrorText(hr) : "");
                    result.Failed.Add(updates[i]);
                }
            }
            if (installing.Count == 0) return result;

            // ----- install -----
            progress(1, 0, 0);
            dynamic installer = session.CreateUpdateInstaller();
            try { installer.AllowSourcePrompts = false; } catch { }
            installer.Updates = toInstall;
            dynamic ires;
            dynamic ijob = installer.BeginInstall(cb, cb, null);
            {
                // A big graphics driver can sit on one step for many minutes: only half an hour without any move counts as stuck.
                var watch = new Stall(TimeSpan.FromMinutes(30), TimeSpan.FromHours(3));
                while (!(bool)ijob.IsCompleted)
                {
                    if (abort) { try { ijob.RequestAbort(); } catch { } }
                    try
                    {
                        dynamic pr = ijob.GetProgress();
                        int idx = (int)pr.CurrentUpdateIndex, pct = (int)pr.PercentComplete;
                        progress(1, pct / 100f, updates.IndexOf(installing[Math.Max(0, Math.Min(installing.Count - 1, idx))]));
                        watch.Saw(pct + "|" + idx + "|" + (int)pr.CurrentUpdatePercentComplete);
                    }
                    catch { }
                    try { watch.Check(ijob, L.T("установка", "the installation")); }
                    catch
                    {
                        // Stopped or stuck: what the agent already installed stays installed (and may need a restart).
                        Finished(ijob, installing, result);
                        LeaveBehind(ijob);
                        throw;
                    }
                    Thread.Sleep(150);
                }
                try { ires = installer.EndInstall(ijob); }
                catch
                {
                    // The agent died at the very end: what it already installed is still told (and may need a restart).
                    Finished(ijob, installing, result);
                    throw;
                }
            }
            progress(1, 1, updates.Count - 1);

            try { result.RebootRequired = (bool)ires.RebootRequired; } catch { }
            for (int i = 0; i < installing.Count; i++)
            {
                var u = installing[i];
                int code = 4, hr = 0;
                try
                {
                    dynamic r = ires.GetUpdateResult(i);
                    code = (int)r.ResultCode;
                    hr = (int)r.HResult;
                    if ((bool)r.RebootRequired) result.RebootRequired = true;
                }
                catch { }
                // 2 = succeeded, 3 = succeeded with errors
                if (code == 2 || code == 3)
                {
                    u.Installed = true;
                    // 3: in place, but Windows Update reported a problem on the way — said, not hidden.
                    u.Status = code == 2 ? L.T("Установлено", "Installed")
                        : L.T("Установлено с ошибками", "Installed with errors") + (hr != 0 ? ": " + ErrorText(hr) : "");
                    result.Installed.Add(u);
                }
                else
                {
                    u.Failed = true;
                    u.Status = L.T("Ошибка: ", "Error: ") + (hr != 0 ? ErrorText(hr) : L.T("установка не удалась", "installation failed"));
                    result.Failed.Add(u);
                }
            }
            return result;
        }

        /// <summary>After a stop in the middle of an install: marks the updates the agent had already installed.</summary>
        static void Finished(dynamic ijob, List<DriverUpdate> installing, UpdateResult result)
        {
            try
            {
                dynamic pr = ijob.GetProgress();
                for (int i = 0; i < installing.Count; i++)
                {
                    int code = 0;
                    bool reboot = false;
                    try
                    {
                        dynamic r = pr.GetUpdateResult(i);
                        code = (int)r.ResultCode;
                        reboot = (bool)r.RebootRequired;
                    }
                    catch { }
                    if (code != 2 && code != 3) continue;
                    var u = installing[i];
                    u.Installed = true;
                    u.Status = L.T("Установлено", "Installed");
                    if (!result.Installed.Contains(u)) result.Installed.Add(u);
                    if (reboot) result.RebootRequired = true;
                }
            }
            catch { }
        }

        /// <summary>Plain words for the Windows Update errors people actually meet.</summary>
        public static string ErrorText(int hr)
        {
            switch ((uint)hr)
            {
                case 0x80240044: return L.T("нужны права администратора", "administrator rights are needed");
                case 0x8024402C:
                case 0x80072EE7:
                case 0x80072EFD:
                case 0x80072EFE:
                case 0x8024401C:
                case 0x80072EE2: return L.T("нет связи с Windows Update — проверьте интернет", "cannot reach Windows Update — check the Internet connection");
                case 0x8024001E: return L.T("служба Windows Update останавливается — попробуйте ещё раз", "Windows Update is stopping — try again");
                case 0x80240016: return L.T("Windows уже устанавливает другие обновления или ждёт перезагрузки — перезагрузите компьютер и попробуйте снова",
                                           "Windows is already installing other updates or waits for a restart — restart the PC and try again");
                case 0x8024000B: return L.T("операция отменена", "the operation was cancelled");
                case 0x80070422: return L.T("служба Windows Update отключена", "the Windows Update service is disabled");
                case 0x80244022:
                case 0x8024401F: return L.T("сервер Windows Update недоступен — попробуйте позже", "the Windows Update server is unavailable — try later");
                case 0x8024002E:
                case 0x80240438:
                case 0x8024500C: return L.T("доступ к Windows Update закрыт политикой", "access to Windows Update is blocked by policy");
                default: return L.T("код ", "code ") + "0x" + ((uint)hr).ToString("X8", CultureInfo.InvariantCulture);
            }
        }

        public static string ErrorText(Exception ex)
        {
            var com = ex as COMException;
            if (com != null) return ErrorText(com.ErrorCode);
            var cast = ex as InvalidCastException;
            return cast != null ? L.T("ответ Windows Update не распознан", "unexpected answer from Windows Update") : NetError.Describe(ex);
        }
    }
}
