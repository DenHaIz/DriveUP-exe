using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace DriveUp
{
    /// <summary>
    /// One run of changes (a mode, a fix, a return). What every setting used to do for itself — telling all windows,
    /// activating the power plan, refreshing policies, waiting for a service — is done once, at the end: on a slow or
    /// managed PC those shared parts, not the settings, took seconds for each of the forty rows.
    /// </summary>
    static class TuneBatch
    {
        static readonly object sync = new object();
        static int depth;
        static readonly List<KeyValuePair<string, Action>> later = new List<KeyValuePair<string, Action>>();
        static readonly List<ManualResetEvent> running = new List<ManualResetEvent>();
        static volatile bool restart;

        /// <summary>Something only takes effect after a restart although its row does not say so (a service that would not stop).</summary>
        public static bool NeedsRestart { get { return restart; } set { restart = value; } }

        public static IDisposable Begin()
        {
            lock (sync) if (depth++ == 0) restart = false;
            return new Run();
        }

        class Run : IDisposable
        {
            bool done;
            public void Dispose()
            {
                if (done) return;
                done = true;
                lock (sync) if (--depth > 0) return;
                Finish();
            }
        }

        /// <summary>Once at the end of the run, however many settings ask for it (the last one's work counts); at once outside a run.</summary>
        public static void AtEnd(string key, Action work)
        {
            lock (sync)
                if (depth > 0)
                {
                    later.RemoveAll(x => x.Key == key);
                    later.Add(new KeyValuePair<string, Action>(key, work));
                    return;
                }
            work();
        }

        /// <summary>Work that can wait on something else (a service stopping): beside the run, which waits for it a little at the end.</summary>
        public static void Beside(Action work)
        {
            ManualResetEvent done = null;
            lock (sync) if (depth > 0) running.Add(done = new ManualResetEvent(false));
            if (done == null) { work(); return; }
            var t = new Thread(() =>
            {
                try { work(); } catch { }
                finally { done.Set(); }
            }) { IsBackground = true, Name = "Tune beside" };
            t.Start();
        }

        static void Finish()
        {
            KeyValuePair<string, Action>[] work;
            ManualResetEvent[] wait;
            lock (sync)
            {
                work = later.ToArray();
                wait = running.ToArray();
                later.Clear();
                running.Clear();
            }
            foreach (var w in work)
                try { w.Value(); } catch { }
            // Services: up to 8 seconds for all of them together; a slower one goes on by itself.
            DateTime end = DateTime.UtcNow.AddSeconds(8);
            foreach (var e in wait)
                if (!e.WaitOne((int)Math.Max(0, (end - DateTime.UtcNow).TotalMilliseconds))) restart = true;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool SendNotifyMessageW(IntPtr window, int msg, IntPtr wParam, IntPtr lParam);

        /// <summary>
        /// Tells every window that a SystemParametersInfo setting changed. SPIF_SENDCHANGE does the same but waits for
        /// each window with no time limit: one "not responding" program held the whole run until it was closed.
        /// </summary>
        public static void Announce(int action)
        {
            AtEnd("spi" + action, () => SendNotifyMessageW(new IntPtr(0xFFFF), 0x1A /* WM_SETTINGCHANGE */, new IntPtr(action), IntPtr.Zero));
        }
    }

    /// <summary>
    /// How many kinds of cores the processor has (Intel hybrids: efficient and performance ones; some Core Ultra also
    /// low-power ones). Windows keeps separate power settings for each kind: the names without a number are only for the
    /// least powerful kind.
    /// </summary>
    static class CpuKinds
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetLogicalProcessorInformationEx(int relationship, IntPtr buffer, ref int length);

        static int count;
        /// <summary>Tests: this many instead of the real number.</summary>
        public static int TestCount;

        public static int Count
        {
            get
            {
                if (TestCount > 0) return TestCount;
                if (count == 0) count = Read();
                return count;
            }
        }

        static int Read()
        {
            int len = 0;
            GetLogicalProcessorInformationEx(0 /* RelationProcessorCore */, IntPtr.Zero, ref len);
            if (len <= 0) return 1;
            IntPtr buf = Marshal.AllocHGlobal(len);
            try
            {
                if (!GetLogicalProcessorInformationEx(0, buf, ref len)) return 1;
                var data = new byte[len];
                Marshal.Copy(buf, data, 0, len);
                return Parse(data);
            }
            finally { Marshal.FreeHGlobal(buf); }
        }

        /// <summary>SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX records: relationship, size, PROCESSOR_RELATIONSHIP { Flags, EfficiencyClass … }.</summary>
        public static int Parse(byte[] data)
        {
            var kinds = new HashSet<byte>();
            for (int at = 0; at + 10 <= data.Length; )
            {
                int size = BitConverter.ToInt32(data, at + 4);
                if (size < 10) break;
                if (BitConverter.ToInt32(data, at) == 0) kinds.Add(data[at + 9]);
                at += size;
            }
            return Math.Max(1, kinds.Count);
        }
    }
}
