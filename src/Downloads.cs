using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace DriveUp
{
    enum DownloadState { Queued, Downloading, Done, Failed }

    /// <summary>One driver from the Updates list: downloaded in the queue, installed later on the Install tab.</summary>
    class DownloadJob
    {
        public VendorUpdate Update;
        public DownloadState State;
        public long Done, Total;
        /// <summary>Bytes a second over the last few seconds (0: not known yet).</summary>
        public long Speed;
        /// <summary>The connection is being replaced (it stalled or dropped); the download goes on from where it stopped.</summary>
        public bool Reconnecting;
        public string Error = "";
        /// <summary>Cancelled by its button (a Failed job that is not an error: no warning, "download" again).</summary>
        public bool Cancelled;
        internal CancellationTokenSource Stop;
        /// <summary>The checked file: a catalog .cab, a vendor's .zip (both unpacked on the Install tab) or a vendor's installer.</summary>
        public string File;
        /// <summary>An installer's signer (O=), checked against the vendor.</summary>
        public string Signer = "";

        public bool IsInstaller
        {
            get { return File != null && File.EndsWith(".exe", StringComparison.OrdinalIgnoreCase); }
        }

        /// <summary>"45 % · 1,2 МБ/с · ещё 40 с", "45 % · переподключение…", or the bytes so far when the size is unknown.</summary>
        public string ProgressText
        {
            get
            {
                string done = Total > 0 ? (int)(Done * 100 / Total) + " %" : Done > 0 ? L.Size(Done) : "";
                if (Reconnecting)
                    return (done.Length > 0 ? done + " · " : "") + L.T("переподключение…", "reconnecting…");
                if (Speed <= 0)
                    return Total > 0 ? L.T("скачано ", "downloaded ") + done : done.Length > 0 ? done + "…" : L.T("скачивание…", "downloading…");
                string text = (done.Length > 0 ? done + " · " : "") + L.Size(Speed) + L.T("/с", "/s");
                if (Total > Done) text += " · " + Left((Total - Done) / Speed);
                return text;
            }
        }

        static string Left(long seconds)
        {
            if (seconds < 60) return L.T("ещё ", "") + Math.Max(1, seconds) + L.T(" с", " s left");
            if (seconds < 3600) return L.T("ещё ", "") + (seconds + 30) / 60 + L.T(" мин", " min left");
            return L.T("ещё ", "") + (seconds + 1800) / 3600 + L.T(" ч", " h left");
        }
    }

    /// <summary>
    /// The download queue: drivers ticked on the Updates tab are fetched one after another (catalog .cab
    /// files from Microsoft's servers, vendors' files from their own hosts, checked as for a single install)
    /// and handed to the Install tab, where they are installed together. Events come on the UI thread.
    /// </summary>
    static class Downloads
    {
        static readonly List<DownloadJob> jobs = new List<DownloadJob>();
        static SynchronizationContext ui;
        static Thread worker;
        static volatile bool closing;

        /// <summary>A job changed state or progress.</summary>
        public static event Action<DownloadJob> Changed;
        /// <summary>A job ended (Done or Failed).</summary>
        public static event Action<DownloadJob> Finished;
        /// <summary>Nothing is queued or downloading any more.</summary>
        public static event Action Idle;
        /// <summary>A driver downloaded earlier is asked for again (the Install tab's list was cleared meanwhile): give it to the Install tab once more.</summary>
        public static event Action<DownloadJob> Resend;

        /// <summary>The same driver (a new check makes new objects): by catalog ID, or by the vendor's file address.</summary>
        public static bool Same(VendorUpdate a, VendorUpdate b)
        {
            if (a == b) return true;
            if (a == null || b == null) return false;
            if (a.CatalogId.Length > 0 || b.CatalogId.Length > 0) return a.CatalogId == b.CatalogId;
            return a.FileUrl.Length > 0 && a.FileUrl == b.FileUrl;
        }

        /// <summary>The job of this update, or null.</summary>
        public static DownloadJob Of(VendorUpdate v)
        {
            lock (jobs) return jobs.LastOrDefault(j => Same(j.Update, v));
        }

        public static bool Busy
        {
            get { lock (jobs) return jobs.Any(j => j.State == DownloadState.Queued || j.State == DownloadState.Downloading); }
        }

        /// <summary>Waiting or downloading now.</summary>
        public static int Pending
        {
            get { lock (jobs) return jobs.Count(j => j.State == DownloadState.Queued || j.State == DownloadState.Downloading); }
        }

        /// <summary>Can go into the queue: a catalog driver, or a vendor's file the feed names on its own host.</summary>
        public static bool Offers(VendorUpdate v)
        {
            return v != null && (v.CatalogId.Length > 0 || VendorInstall.Offers(v));
        }

        /// <summary>
        /// Queues the updates (UI thread). Queued ones are skipped; failed ones go again; downloaded ones are
        /// given to the Install tab again (it skips what it already lists), or fetched again if the file is gone.
        /// Returns how many were added to the queue; resent: how many downloaded ones were given again.
        /// </summary>
        public static int Add(IEnumerable<VendorUpdate> updates, out int resent)
        {
            if (ui == null) ui = SynchronizationContext.Current;
            var added = new List<DownloadJob>();
            var again = new List<DownloadJob>();
            lock (jobs)
                foreach (var v in updates)
                {
                    if (!Offers(v)) continue;
                    var old = jobs.LastOrDefault(j => Same(j.Update, v));
                    if (old != null && old.State == DownloadState.Done && FileThere(old))
                    {
                        if (!again.Contains(old)) again.Add(old);
                        continue;
                    }
                    if (old != null && old.State != DownloadState.Failed && old.State != DownloadState.Done) continue;
                    if (old != null) jobs.Remove(old);
                    var job = new DownloadJob { Update = v };
                    jobs.Add(job);
                    added.Add(job);
                }
            resent = again.Count;
            foreach (var j in again) Raise(Resend, j);
            foreach (var j in added) Raise(Changed, j);
            lock (jobs)
                if (added.Count > 0 && worker == null)
                {
                    worker = new Thread(Work) { IsBackground = true, Name = "download queue" };
                    worker.SetApartmentState(ApartmentState.MTA);
                    worker.Start();
                }
            return added.Count;
        }

        /// <summary>
        /// Cancels a queued or running download (UI thread): a queued one leaves the queue, a running one is cut
        /// off and its partial file deleted. False when it had already ended.
        /// </summary>
        public static bool Cancel(DownloadJob job)
        {
            bool wasQueued;
            lock (jobs)
            {
                if (job.State != DownloadState.Queued && job.State != DownloadState.Downloading) return false;
                job.Cancelled = true;
                wasQueued = job.State == DownloadState.Queued;
                if (wasQueued)
                {
                    job.State = DownloadState.Failed;
                    job.Error = L.T("отменено", "cancelled");
                }
                else if (job.Stop != null) job.Stop.Cancel();
            }
            // A running one is reported by the worker once its connection is closed.
            if (wasQueued)
            {
                Raise(Changed, job);
                Raise(Finished, job);
            }
            return true;
        }

        /// <summary>Cancels every queued and running download (UI thread); how many were stopped.</summary>
        public static int CancelAll()
        {
            List<DownloadJob> live;
            lock (jobs) live = jobs.Where(j => j.State == DownloadState.Queued || j.State == DownloadState.Downloading).ToList();
            int n = 0;
            // The running one last: the worker then finds nothing queued and goes idle.
            foreach (var j in live.OrderBy(j => j.State == DownloadState.Downloading ? 1 : 0))
                if (Cancel(j)) n++;
            return n;
        }

        /// <summary>
        /// DriveUP closes (UI thread, before InfFiles.CleanTemp): cancels every download, the Devices tab's too, and
        /// waits up to waitMs for them to let go of their files, or gigabytes would stay in the temporary folder.
        /// No events come after it. False when one did not end in time.
        /// </summary>
        public static bool CancelAll(int waitMs)
        {
            closing = true;
            CancelAll();
            CatalogSource.StopFetches(0);   // stopped now, waited for below
            Thread w;
            lock (jobs) w = worker;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            bool ended = w == null || w.Join(waitMs);
            return CatalogSource.StopFetches((int)Math.Max(0, waitMs - clock.ElapsedMilliseconds)) && ended;
        }

        static bool FileThere(DownloadJob j)
        {
            try { return j.File != null && System.IO.File.Exists(j.File); }
            catch { return false; }
        }

        static void Work()
        {
            while (true)
            {
                DownloadJob job;
                lock (jobs)
                {
                    job = jobs.FirstOrDefault(j => j.State == DownloadState.Queued);
                    if (job == null)
                    {
                        worker = null;
                        break;
                    }
                    job.State = DownloadState.Downloading;
                    job.Stop = new CancellationTokenSource();
                }
                Post(() => Raise(Changed, job));
                var clock = System.Diagnostics.Stopwatch.StartNew();
                long lastShown = -1000;
                // (ms, bytes) of the last few seconds: the speed is taken over them.
                var samples = new Queue<KeyValuePair<long, long>>();
                Action<long, long> progress = (done, total) =>
                {
                    long now = clock.ElapsedMilliseconds;
                    job.Done = done;
                    if (total < 0)
                    {
                        // A new connection is on its way: say so at once, the speed starts over.
                        job.Reconnecting = true;
                        job.Speed = 0;
                        samples.Clear();
                        lastShown = now;
                        Post(() => Raise(Changed, job));
                        return;
                    }
                    job.Total = total;
                    bool wasReconnecting = job.Reconnecting;
                    job.Reconnecting = false;
                    if (samples.Count > 0 && done < samples.Peek().Value) samples.Clear();   // started over
                    samples.Enqueue(new KeyValuePair<long, long>(now, done));
                    while (samples.Count > 2 && now - samples.Peek().Key > 5000) samples.Dequeue();
                    var first = samples.Peek();
                    if (now - first.Key >= 1000 && done >= first.Value) job.Speed = (done - first.Value) * 1000 / (now - first.Key);
                    // Two updates a second at most.
                    if (!wasReconnecting && now - lastShown < 500) return;
                    lastShown = now;
                    Post(() => Raise(Changed, job));
                };
                string error = null, file = null, signer = null;
                try
                {
                    if (job.Update.CatalogId.Length > 0) file = CatalogSource.Download(job.Update.CatalogId, progress, job.Stop.Token);
                    else file = VendorInstall.Fetch(job.Update, progress, out signer, out error, job.Stop.Token);
                }
                catch (Exception ex) { error = NetError.Describe(ex); }
                lock (jobs)
                {
                    if (job.Cancelled)
                    {
                        // Cancelled just as it finished: the file goes too, the row offers "download" again.
                        if (file != null) InfFiles.Discard(Path.GetDirectoryName(file));
                        file = null;
                        error = L.T("отменено", "cancelled");
                    }
                    job.Stop.Dispose();
                    job.Stop = null;
                    job.File = file;
                    job.Signer = signer ?? "";
                    job.Error = error ?? "";
                    job.State = file != null && error == null ? DownloadState.Done : DownloadState.Failed;
                }
                if (job.State == DownloadState.Failed && job.Error.Length == 0) job.Error = L.T("не удалось скачать", "could not download");
                Post(() =>
                {
                    Raise(Changed, job);
                    Raise(Finished, job);
                });
            }
            Post(() => { if (!Busy && Idle != null && !closing) Idle(); });
        }

        static void Raise(Action<DownloadJob> e, DownloadJob j)
        {
            if (e != null && !closing) e(j);
        }

        static void Post(Action a)
        {
            if (closing) return;
            // The window may go away between the two: an exception here, on the worker thread, would end DriveUP with a crash.
            try
            {
                if (ui != null) ui.Post(_ => a(), null);
                else a();
            }
            catch (InvalidOperationException) { }
        }
    }
}
