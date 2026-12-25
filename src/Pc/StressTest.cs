using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace DriveUp
{
    enum StressKind { Cpu, Gpu, Ram, Disk }
    enum StressState { Idle, Waiting, Measuring, Loading, Done }

    /// <summary>One part in the test: what it is, what was measured, how it goes and how it ended. Written by the test's threads.</summary>
    class StressPart
    {
        public StressKind Kind;
        public string Id = "", Glyph = "", Device = "";
        public PcGpu Gpu;
        public DiskHealth Disk;
        public PcVolume Volume;
        /// <summary>Chosen for the test: nothing is, until the person says so.</summary>
        public bool Ticked;
        /// <summary>Goes along with "all": a USB stick or a worn disk is loaded only when it is ticked by itself.</summary>
        public bool Calm { get { return Disk == null || (!Disk.Usb && Disk.Level != HealthLevel.Warning); } }
        /// <summary>What a press on their common tick is about: the calm ones, or all when there are none.</summary>
        public static List<StressPart> Together(List<StressPart> of)
        {
            var can = of.Where(p => p.CanTick).ToList();
            var calm = can.Where(p => p.Calm).ToList();
            return calm.Count > 0 ? calm : can;
        }
        /// <summary>Why it cannot be tested ("" = it can).</summary>
        public Func<string> Unfit = () => "";
        public List<Meter> Meters = new List<Meter>();
        /// <summary>What the test did to this part so far, in numbers (null: nothing yet).</summary>
        public Func<List<PcFact>> Live;
        /// <summary>Its own speed under load, as a chart.</summary>
        public Meter Speed;
        /// <summary>How much slower it may become without a word: more for graphics that share their power with a loaded processor.</summary>
        public double MaxDrop = 0.2;

        volatile StressState state;
        public StressState State { get { return state; } set { state = value; } }
        public bool Active { get { return state == StressState.Measuring || state == StressState.Loading; } }
        public bool Locked;
        public bool CanTick { get { return !Locked && Unfit().Length == 0; } }

        public long Errors;
        /// <summary>The load ran, but what it is about was not checked whole even once.</summary>
        public bool Unproven;
        public HealthLevel Level;
        /// <summary>How it ended, in words; "" while it runs.</summary>
        public Func<string> Verdict = () => "";
        /// <summary>The verdict in a word or two, for its small card.</summary>
        public Func<string> Brief;
        /// <summary>Measured speeds: name, value and what it means.</summary>
        public readonly List<Tuple<Func<string>, Func<string>, Func<string>>> Results = new List<Tuple<Func<string>, Func<string>, Func<string>>>();
        public List<Tuple<Func<string>, Func<string>, Func<string>>> Measured() { lock (Results) return Results.ToList(); }
        public void Add(Func<string> name, Func<string> value, Func<string> help) { lock (Results) Results.Add(Tuple.Create(name, value, help)); }

        public string Title()
        {
            switch (Kind)
            {
                case StressKind.Cpu: return L.T("Процессор", "Processor");
                case StressKind.Gpu: return Gpu.Integrated ? L.T("Графика ЦП", "CPU graphics") : L.T("Видеокарта", "Graphics card");
                case StressKind.Ram: return L.T("Память", "Memory");
                default: return L.T("Диск ", "Disk ") + Volume.Letter;
            }
        }

        /// <summary>The line under the name: why not, what it does, or how it ended.</summary>
        public string Say()
        {
            // (Only before a test: its own file may take the last of the free space.)
            string no = State == StressState.Idle ? Unfit() : "";
            if (no.Length > 0) return no;
            switch (State)
            {
                case StressState.Waiting: return L.T("ждёт очереди", "waiting its turn");
                case StressState.Measuring: return L.T("измеряю скорость…", "measuring the speed…");
                case StressState.Loading: return Errors > 0 ? L.T("под нагрузкой · ошибок: ", "under load · errors: ") + Errors.ToString("N0", L.Culture) : L.T("под нагрузкой · ошибок нет", "under load · no errors");
                case StressState.Done: return Verdict();
                default:
                    switch (Kind)
                    {
                        case StressKind.Cpu: return L.T("все ядра на пределе, каждый результат сверяется", "every core at its limit, every result is checked");
                        case StressKind.Gpu: return L.T("вычисления и проверка видеопамяти", "arithmetic and a check of its memory");
                        case StressKind.Ram: return L.T("запись и сверка почти всей свободной памяти", "fills nearly all free memory and reads it back");
                        default: return L.T("скорость и сверка записанного, до 8 ГБ записи", "speed and a check of what was written, up to 8 GB");
                    }
            }
        }
    }

    /// <summary>
    /// The stress test: the speed of each picked part by itself, then full load on all of them together. Every result is
    /// checked. It stops by itself when something gets dangerously hot, and at once when asked to. Its threads run below
    /// normal priority, so the window (and the stop button) always answers.
    /// </summary>
    class StressTest
    {
        public readonly List<StressPart> Parts;
        public readonly int Seconds;
        /// <summary>Limits for a light run: processor threads (0 = all), bytes of memory, of the file on the disk and of all that is written.</summary>
        public int Threads;
        public long RamBytes, FileBytes = 1L << 30, WriteLimit = 8L << 30, GpuBytes = 1L << 30;
        public bool SoftGpu;

        public event Action Changed;
        public Action Ended = () => { };

        volatile bool stop;
        volatile string stopWhy;
        readonly Sensors sensors;
        readonly PcData pc;
        readonly Stopwatch clock = new Stopwatch();
        double loadFrom = -1;
        /// <summary>When the computer fell asleep (seconds of the clock, which goes on meanwhile), or -1.</summary>
        double sleptAt = -1;
        double guardAt = -1;
        volatile string stage = "";

        public bool Stopping { get { return stop; } }
        /// <summary>The person stopped it (null why), or it stopped itself (why: heat, battery).</summary>
        public bool Cancelled { get; private set; }
        public string StoppedWhy { get { return stopWhy; } }
        public bool Running { get; private set; }

        public StressTest(PcData pc, Sensors sensors, List<StressPart> parts, int seconds)
        {
            this.pc = pc;
            this.sensors = sensors;
            Parts = parts;
            foreach (var p in parts)
                if (p.Kind == StressKind.Gpu) p.MaxDrop = p.Gpu != null && p.Gpu.Integrated && parts.Any(z => z.Kind == StressKind.Cpu) ? 0.35 : 0.2;
            Seconds = seconds;
        }

        public void Stop() { Cancelled = true; stop = true; }

        void Halt(string why)
        {
            if (stop) return;
            stopWhy = why;
            stop = true;
        }

        /// <summary>Nothing here waits for ten seconds: the computer was asleep, and that time tested nothing.</summary>
        bool Slept(ref double last)
        {
            double was = last;
            last = clock.Elapsed.TotalSeconds;
            if (was < 0 || last - was < 10 || stop) return sleptAt >= 0;
            sleptAt = was;
            Halt(L.T("компьютер засыпал", "the computer went to sleep"));
            return true;
        }

        /// <summary>0..1 of the whole run.</summary>
        public float Fraction
        {
            get
            {
                double all = Parts.Count * 12.0 + Seconds;
                double load = loadFrom < 0 ? 0 : clock.Elapsed.TotalSeconds - loadFrom;
                double measured = loadFrom < 0 ? Math.Min(Parts.Count * 12.0, clock.Elapsed.TotalSeconds) : Parts.Count * 12.0;
                return (float)Math.Min(1, (measured + load) / all);
            }
        }

        /// <summary>The full load has begun (before it: each part is measured alone).</summary>
        public bool Loading { get { return loadFrom >= 0; } }
        /// <summary>When what the charts show began: the measuring, then the load (ms of the interface's clock).</summary>
        public double Since { get { return Volatile.Read(ref since); } }
        double since;
        /// <summary>Seconds under load, once it is over.</summary>
        public double Ran { get; private set; }
        /// <summary>Seconds of the load still to come.</summary>
        public double Left { get { return loadFrom < 0 ? Seconds : Math.Max(0, Seconds - (clock.Elapsed.TotalSeconds - loadFrom)); } }
        /// <summary>Which part is being measured, from zero.</summary>
        public int At { get { int i = Parts.FindIndex(p => p.State == StressState.Measuring); return i >= 0 ? i : Math.Min(Parts.Count - 1, Parts.Count(p => p.State == StressState.Done)); } }
        public string Now { get { return stage; } }

        /// <summary>What it does now, and how long it still takes.</summary>
        public string Say()
        {
            if (loadFrom < 0) return stage;
            int left = (int)Math.Max(0, Seconds - (clock.Elapsed.TotalSeconds - loadFrom));
            return L.T("Нагрузка · осталось ", "Load · left: ") + (left / 60).ToString("0", CultureInfo.InvariantCulture) + ":" + (left % 60).ToString("00", CultureInfo.InvariantCulture);
        }

        public void Start()
        {
            Running = true;
            foreach (var p in Parts)
            {
                p.State = StressState.Waiting;
                p.Errors = 0;
                p.Live = null;
                p.Level = HealthLevel.Unknown;
                p.Verdict = () => "";
                lock (p.Results) p.Results.Clear();
                foreach (var m in p.Meters) m.Restart();
            }
            Volatile.Write(ref since, Anim.Now);
            clock.Start();
            new Thread(() =>
            {
                try { Run(); }
                catch (Exception ex) { stopWhy = stopWhy ?? ex.Message; }
                finally
                {
                    foreach (var p in Parts) if (p.State != StressState.Done) End(p, HealthLevel.Unknown, () => L.T("не проверялось", "not tested"));
                    Running = false;
                    Say1();
                    Ended();
                }
            }) { IsBackground = true, Name = "Stress test" }.Start();
        }

        void Say1() { var c = Changed; if (c != null) c(); }

        void End(StressPart p, HealthLevel level, Func<string> verdict, Func<string> brief = null)
        {
            p.Brief = brief;
            p.Level = level;
            p.Verdict = verdict;
            p.State = StressState.Done;
            Say1();
        }

        /// <summary>A part's own failure ends that part; the others go on.</summary>
        void Fail(StressPart p, Exception ex)
        {
            var s = ex as StressException;
            string m = ex.Message;
            if (s != null && s.Broken) End(p, HealthLevel.Bad, () => m, () => L.T("Сбой", "Fault"));
            else End(p, HealthLevel.Unknown, () => L.T("не удалось проверить: ", "could not be tested: ") + m, () => L.T("Не проверено", "Not tested"));
        }

        // ---------- the run ----------

        /// <summary>One part's work: set up, measured alone, then loaded until told to stop.</summary>
        abstract class Load
        {
            public StressPart Part;
            public Sensors Sensors;
            public abstract void Measure(Func<bool> stop);
            /// <summary>Runs until stop; returns by itself only when the part cannot go on.</summary>
            public abstract void Work(Func<bool> stop);
            public virtual void Close() { }
            /// <summary>Once a second under load: the speed since the last time.</summary>
            public virtual void Tick(double seconds, bool whole) { }

            protected static PcFact Fact(string label, string value, string help = "", HealthLevel level = HealthLevel.Unknown)
            {
                return new PcFact { Label = label, Value = value, Help = help, Level = level };
            }

            protected PcFact ErrorsFact()
            {
                long n = Interlocked.Read(ref Part.Errors);
                return Fact(L.T("Ошибок", "Errors"), n.ToString("N0", L.Culture), L.T("Сколько результатов не сошлось с верными. Должно быть ноль.", "How many results differed from the right ones. It must be zero."), n > 0 ? HealthLevel.Bad : HealthLevel.Good);
            }

            /// <summary>How much slower it is now than at the start of the load.</summary>
            protected PcFact DropFact()
            {
                double d = Part.Speed == null ? double.NaN : Part.Speed.Drop();
                return Fact(L.T("Падение скорости", "Slowdown"), double.IsNaN(d) ? L.T("измеряю…", "measuring…") : Math.Max(0, d * 100).ToString("0", L.Culture) + "\u00A0%",
                    L.T("Насколько медленнее стало к концу, чем в начале нагрузки. Больше 20 % — деталь сбрасывает частоту от нагрева или предела питания.",
                        "How much slower it became since the load began. Over 20 %: it lowers its clock because of heat or a power limit."), d > Part.MaxDrop ? HealthLevel.Warning : HealthLevel.Unknown);
            }

            protected static PcFact MeterFact(Meter m, string help = "")
            {
                return Fact(m.Title(), m.Show(m.Last) + (m.Any ? L.T("  (до ", "  (up to ") + m.Show(m.Max) + ")" : ""), help, m.Level(m.Last) == HealthLevel.Good ? HealthLevel.Unknown : m.Level(m.Last));
            }
        }

        void Run()
        {
            var loads = new List<Load>();
            var threads = new List<Tuple<Thread, Load>>();
            var guard = new Timer(_ => { try { Guard(); } catch { } }, null, 1000, 1000);
            double ticked = 0;
            var pulse = new Timer(_ =>
            {
                lock (threads)
                {
                    double now = clock.Elapsed.TotalSeconds, dt = now - ticked;
                    ticked = now;
                    if (loadFrom < 0 || stop || dt < 0.5 || dt > 5) return;
                    // The seconds the load began or ended in are not whole ones.
                    bool whole = now - loadFrom >= dt && now - loadFrom <= Seconds;
                    foreach (var t in threads.ToList()) if (t.Item2.Part.State == StressState.Loading) try { t.Item2.Tick(dt, whole); } catch { }
                }
            }, null, 1000, 1000);
            try
            {
                foreach (var p in Parts)
                {
                    if (stop) break;
                    p.State = StressState.Measuring;
                    stage = p.Title().TrimEnd(':') + L.T(": измеряю скорость", ": measuring the speed");
                    Say1();
                    Load l = null;
                    Thread t = null;
                    try
                    {
                        l = Make(p);
                        l.Part = p;
                        l.Sensors = sensors;
                        // On its own thread, too: a disk or a driver that hangs must not hold the stop.
                        Exception failed = null;
                        var work = l;
                        // (The guard may end one part alone: too hot.)
                        t = new Thread(() => { try { work.Measure(() => stop || work.Part.State == StressState.Done); } catch (Exception ex) { failed = ex; } }) { IsBackground = true, Name = "Stress measure" };
                        t.Start();
                        while (!t.Join(100)) if (stop && !t.Join(8000)) throw new StressException(L.T("не отвечает", "does not answer"), !Cancelled && sleptAt < 0);
                        if (failed != null) throw failed;
                        if (stop) { l.Close(); break; }
                        // (The guard may have ended it already: too hot.)
                        if (p.State == StressState.Done) { l.Close(); continue; }
                        loads.Add(l);
                        p.State = StressState.Waiting;
                    }
                    catch (Exception ex)
                    {
                        // (One that hangs still uses what it holds: that stays until the program ends.)
                        if (l != null && (t == null || !t.IsAlive)) try { l.Close(); } catch { }
                        Fail(p, ex);
                    }
                    Say1();
                }
                if (!stop && loads.Count > 0)
                {
                    lock (freqs) freqs.Clear();
                    foreach (var p in Parts) foreach (var m in p.Meters) m.Restart();   // from here on it is the load that counts
                    Volatile.Write(ref since, Anim.Now);
                    loadFrom = clock.Elapsed.TotalSeconds;
                    foreach (var l in loads)
                    {
                        var work = l;
                        l.Part.State = StressState.Loading;
                        var t = new Thread(() => { try { work.Work(() => stop || work.Part.State == StressState.Done); } catch (Exception ex) { if (work.Part.State != StressState.Done) Fail(work.Part, ex); } }) { IsBackground = true, Name = "Stress load", Priority = ThreadPriority.BelowNormal };
                        lock (threads) threads.Add(Tuple.Create(t, l));
                        t.Start();
                    }
                    Say1();
                    double seen = clock.Elapsed.TotalSeconds;
                    while (!stop && clock.Elapsed.TotalSeconds - loadFrom < Seconds && threads.Any(t => t.Item1.IsAlive))
                    {
                        Thread.Sleep(100);
                        if (Slept(ref seen)) break;
                    }
                }
            }
            finally
            {
                double ran = loadFrom < 0 ? 0 : (sleptAt >= 0 ? sleptAt : clock.Elapsed.TotalSeconds) - loadFrom;
                Ran = Math.Max(0, Math.Min(Seconds, ran));
                stop = true;
                guard.Dispose();
                pulse.Dispose();
                var end = DateTime.UtcNow.AddSeconds(8);
                foreach (var t in threads)
                {
                    var p = t.Item2.Part;
                    if (!t.Item1.Join((int)Math.Max(0, (end - DateTime.UtcNow).TotalMilliseconds))) End(p, HealthLevel.Bad, () => L.T("перестал отвечать под нагрузкой", "stopped answering under load"), () => L.T("Перестал отвечать", "Stopped answering"));
                    else if (p.State != StressState.Done) Judge(p, ran);
                }
                foreach (var l in loads)
                    if (!threads.Any(t => t.Item2 == l && t.Item1.IsAlive))
                        try { l.Close(); } catch { }
            }
        }

        Load Make(StressPart p)
        {
            switch (p.Kind)
            {
                case StressKind.Cpu: return new CpuWork { Threads = Threads > 0 ? Threads : Processors };
                case StressKind.Gpu: return new GpuWork { Luid = SoftGpu ? 0 : p.Gpu.Luid, Memory = Math.Min(GpuBytes, p.Gpu.Integrated || p.Gpu.Memory < 1L << 29 ? 256L << 20 : p.Gpu.Memory / 2) };
                case StressKind.Ram: return new RamWork { Limit = RamBytes };
                default: return new DiskWork { FileBytes = FileBytes, WriteLimit = WriteLimit };
            }
        }

        // ---------- watching over it ----------

        readonly List<double> freqs = new List<double>();
        readonly Dictionary<string, int> hot = new Dictionary<string, int>();

        readonly Dictionary<string, double> seen = new Dictionary<string, double>();

        /// <summary>True once a reading has been over its limit three times in a row (one odd sample stops nothing).</summary>
        bool Over(string id, double limit, double asked = -1)
        {
            // The same answer again (disks tell theirs every few seconds) counts once.
            double was;
            if (asked >= 0) { if (seen.TryGetValue(id, out was) && was == asked) return false; seen[id] = asked; }
            var m = sensors[id];
            double v = m != null ? m.Fresh : double.NaN;
            int n;
            hot.TryGetValue(id, out n);
            // (No reading this second: neither hotter nor cooler.)
            if (!double.IsNaN(v)) hot[id] = n = v >= limit ? n + 1 : 0;
            return n >= (asked >= 0 ? 2 : 3);
        }

        void Guard()
        {
            if (stop || Slept(ref guardAt)) return;
            // Nobody watches the heat any more.
            if (sensors.Silent > 15) { Halt(L.T("датчики перестали отвечать", "the sensors stopped answering")); return; }
            if (loadFrom >= 0) { var f = sensors["cpu.freq"]; if (f != null && !double.IsNaN(f.Fresh)) lock (freqs) freqs.Add(f.Fresh); }
            // Laptops run at 95-100 °C by design; beyond that the chip shuts the computer off by itself a little later.
            if (sensors.CpuTempTrusted && Over("cpu.temp", sensors.CpuTempRough ? 90 : 104)) Halt(L.T("процессор нагрелся до ", "the processor reached ") + Meter.Show(MeterKind.Temperature, sensors["cpu.temp"].Last));
            // The chip never lets itself get past its own limit: with a failed cooler it stays at it and slows down more and more.
            var core = sensors["cpu.temp"];
            var pace = sensors["cpu.freq"];
            if (core != null && pace != null && sensors.CpuTempTrusted && !sensors.CpuTempRough && core.Bad > 60 && core.Last >= core.Bad - 1.5 && pace.Last < Nominal * 0.6) cooking++; else cooking = 0;   // (a missed reading changes nothing)
            if (cooking >= 15) Halt(L.T("охлаждение процессора не справляется: ", "the processor's cooling does not cope: ") + core.Show(core.Last) + L.T(" и частота ", " and the clock is down to ") + pace.Show(pace.Last));
            // (Some boards give an unconnected sensor's constant here: a real one was cooler before.)
            var power = sensors["board.power"];
            if (power != null && power.Min < power.Bad - 10 && Over("board.power", power.Bad)) Halt(L.T("питание процессора на плате нагрелось до ", "the board's power stages reached ") + power.Show(power.Last));
            for (int i = 0; i < pc.Gpus.Count; i++)
            {
                var m = sensors["gpu" + i + ".temp"];
                if (m != null && !pc.Gpus[i].OnCpuDie && Over("gpu" + i + ".temp", Math.Max(97, m.Bad + 2))) Halt(L.T("видеокарта нагрелась до ", "the graphics card reached ") + m.Show(m.Last));
            }
            foreach (var p in Parts.Where(p => p.Kind == StressKind.Disk && p.Active))
            {
                double limit = p.Disk.Kind == "HDD" ? 60 : p.Disk.CriticalAt > 0 ? p.Disk.CriticalAt - 3 : p.Disk.WarnAt > 0 ? p.Disk.WarnAt + 3 : 82;
                string id = "disk" + p.Disk.Number + ".temp";
                if (!Over(id, limit, sensors.DiskAsked(p.Disk.Number))) continue;
                // Only the disk rests; the other parts go on.
                string t = sensors[id].Show(sensors[id].Last);
                End(p, HealthLevel.Warning, () => L.T("остановлен: нагрелся до ", "stopped: it reached ") + t + L.T(". Проверьте радиатор и обдув", ". Check its heatsink and airflow"), () => L.T("Перегрев", "Overheated"));
            }
            if (sensors.OnBattery && sensors.BatteryLeft < 20) Halt(L.T("батарея почти разряжена", "the battery is almost empty"));
        }

        int cooking;
        /// <summary>The clock the processor is sold with, MHz (the mean of its kinds of cores).</summary>
        double Nominal { get { return pc.CoreMhz.Length > 0 ? pc.CoreMhz.Average() : pc.CpuMhz; } }

        // ---------- how it went ----------

        static string Range(Meter m) { return m != null && m.Any ? L.T("до ", "up to ") + m.Show(m.Max) : ""; }

        void Judge(StressPart p, double ran)
        {
            long errors = p.Errors;
            var temp = p.Meters.FirstOrDefault(m => m.Kind == MeterKind.Temperature);
            if (errors > 0)
            {
                string what = p.Kind == StressKind.Ram ? L.T("Уберите разгон (XMP/EXPO), проверьте модули по одному", "Undo overclocking (XMP/EXPO), test the modules one by one")
                    : p.Kind == StressKind.Disk ? L.T("Сохраните важные файлы и проверьте диск", "Back up important files and check the disk")
                    : L.T("Уберите разгон и проверьте охлаждение и питание", "Undo overclocking, check cooling and power");
                End(p, HealthLevel.Bad, () => L.T("ошибок: ", "errors: ") + errors.ToString("N0", L.Culture) + ". " + what);
                return;
            }
            if (ran < Math.Min(20, Seconds)) { End(p, HealthLevel.Unknown, () => L.T("остановлено слишком рано для вывода", "stopped too early to tell"), () => L.T("Не закончен", "Not finished")); return; }
            if (p.Unproven)
            {
                End(p, HealthLevel.Unknown, () => L.T("ошибок нет, но за это время проверена не вся память: выберите время подольше", "no errors, but not all of the memory was checked in this time: pick a longer one"), () => L.T("Не закончен", "Not finished"));
                return;
            }
            if (p.Kind == StressKind.Cpu)
            {
                double first, last;
                lock (freqs)
                {
                    int n = freqs.Count, part = Math.Max(3, n / 5);
                    first = n >= 10 ? freqs.Skip(2).Take(part).Average() : double.NaN;
                    last = n >= 10 ? freqs.Skip(n - part).Average() : double.NaN;
                }
                // (The clock is the mean of all cores, so is what it is compared to: efficiency cores are slower by design.)
                bool below = last < Nominal * 0.93, fell = last < first * 0.85, warm = temp != null && temp.Max >= temp.Warn - (sensors.CpuTempRough ? 15 : 0) && sensors.CpuTempTrusted;
                if (below || (fell && warm))
                {
                    double shown = last;
                    // Graphics inside the processor shares its power: together they always leave it a lower clock
                    // (but less than half of the nominal one is a limit worth telling about).
                    if (!warm && Parts.Any(z => z.Kind == StressKind.Gpu && z.Gpu != null && z.Gpu.Integrated) && last > Nominal * 0.5)
                    {
                        End(p, HealthLevel.Good, () => L.T("исправно, ошибок нет · вместе с графикой частота ", "works well, no errors · with the graphics loaded too it runs at ") + Meter.Show(MeterKind.Frequency, shown) +
                            L.T(": питание у них общее", ": they share the power"));
                        return;
                    }
                    End(p, HealthLevel.Warning, () => L.T("частота падает до ", "the clock drops to ") + Meter.Show(MeterKind.Frequency, shown) +
                        (warm ? L.T(" из-за нагрева. Проверьте охлаждение", " because of heat. Check the cooling")
                              : L.T(". Предел ставит питание, режим энергии или нагрев", ". The limit is power, the power mode or heat")), () => L.T("Частота падает", "The clock drops"));
                    return;
                }
            }
            double drop = p.Speed != null && p.Kind != StressKind.Ram ? p.Speed.Drop() : double.NaN;
            if (drop > p.MaxDrop)
            {
                End(p, HealthLevel.Warning, () => L.T("ошибок нет, но скорость под нагрузкой упала на ", "no errors, but it slowed down under load by ") + (drop * 100).ToString("0", L.Culture) +
                    L.T(" % — нагрев или предел питания", " %: heat or a power limit") + (temp != null && temp.Any ? " · " + Range(temp) : ""), () => L.T("Замедляется", "Slows down"));
                return;
            }
            if (p.Kind != StressKind.Ram && temp != null && temp.Max >= temp.Warn && (p.Kind != StressKind.Cpu || sensors.CpuTempTrusted))
            {
                End(p, HealthLevel.Warning, () => (p.Kind == StressKind.Cpu ? L.T("ошибок нет, частота держится, но горячо: ", "no errors, the clock holds, but hot: ") : L.T("ошибок нет, но горячо: ", "no errors, but hot: ")) + Range(temp), () => L.T("Горячо", "Runs hot"));
                return;
            }
            End(p, HealthLevel.Good, () => L.T("исправно, ошибок нет", "works well, no errors") + (temp != null && temp.Any ? " · " + Range(temp) : ""));
        }

        // ---------- processor ----------

        [StructLayout(LayoutKind.Sequential)]
        struct GROUP_AFFINITY { public UIntPtr Mask; public ushort Group, R1, R2, R3; }
        [DllImport("kernel32.dll")] static extern int GetActiveProcessorCount(ushort group);
        [DllImport("kernel32.dll")] static extern ushort GetActiveProcessorGroupCount();
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentThread();
        [DllImport("kernel32.dll")] static extern bool SetThreadGroupAffinity(IntPtr thread, ref GROUP_AFFINITY now, IntPtr was);

        /// <summary>All logical processors: .NET counts one group of 64 at most.</summary>
        static int Processors { get { return Math.Max(Environment.ProcessorCount, GetActiveProcessorCount(0xFFFF)); } }

        /// <summary>With more than 64 of them a thread stays in one group: the n-th goes to the group of the n-th processor.</summary>
        static void Spot(int n)
        {
            int groups = GetActiveProcessorGroupCount();
            if (groups < 2) return;
            n %= Math.Max(1, GetActiveProcessorCount(0xFFFF));
            for (ushort g = 0; g < groups; g++)
            {
                int count = GetActiveProcessorCount(g);
                if (n >= count) { n -= count; continue; }
                var a = new GROUP_AFFINITY { Group = g, Mask = new UIntPtr(count >= 64 ? ulong.MaxValue : (1UL << count) - 1) };
                SetThreadGroupAffinity(GetCurrentThread(), ref a, IntPtr.Zero);
                return;
            }
        }

        /// <summary>
        /// Starts them and waits for all. Windows may refuse some (little memory): the rest do the work, and nobody is left
        /// running on memory about to be freed.
        /// </summary>
        static void Go(List<Thread> all)
        {
            int n = 0;
            try { foreach (var t in all) { t.Start(); n++; } }
            catch (Exception) { if (n == 0) throw; }
            foreach (var t in all.Take(n)) t.Join();
        }

        class CpuWork : Load
        {
            public int Threads;
            const int Piece = 40000;
            /// <summary>Operations in one piece: 8 vectors × 4 numbers × 3.</summary>
            const double Ops = Piece * 96.0;

            /// <summary>The logistic map: bounded for ever, and it doubles any mistake at every step. Beside it 64-bit integers.</summary>
            static ulong Compute(int seed)
            {
                Vector4 a = new Vector4(0.11f, 0.23f, 0.37f, 0.41f) + new Vector4(seed % 97 * 0.001f), b = a * 0.9f, c = a * 0.8f, d = a * 0.7f, e = a * 0.6f, f = a * 0.5f, g = a * 0.4f, h = a * 0.3f;
                Vector4 r1 = new Vector4(3.97f), r2 = new Vector4(3.94f), one = Vector4.One;
                ulong x = (ulong)seed * 0x9E3779B97F4A7C15UL + 1, y = 0x2545F4914F6CDD1DUL;
                for (int i = 0; i < Piece; i++)
                {
                    a = a * (one - a) * r1; b = b * (one - b) * r2; c = c * (one - c) * r1; d = d * (one - d) * r2;
                    e = e * (one - e) * r1; f = f * (one - f) * r2; g = g * (one - g) * r1; h = h * (one - h) * r2;
                    x ^= x << 13; x ^= x >> 7; x ^= x << 17;
                    y = y * 6364136223846793005UL + x;
                }
                return y ^ Bits(a + b) ^ Bits(c + d) * 3 ^ Bits(e + f) * 5 ^ Bits(g + h) * 7;
            }

            static unsafe ulong Bits(Vector4 v) { ulong* p = (ulong*)&v; return p[0] ^ (p[1] * 31); }

            static double Speed(int threads, int ms, Func<bool> stop)
            {
                long pieces = 0;
                double seconds = 0;
                var all = new List<Thread>();
                var go = new ManualResetEvent(false);
                for (int i = 0; i < threads; i++)
                {
                    int k = i;
                    var t = new Thread(() =>
                    {
                        Spot(k);
                        go.WaitOne();
                        var sw = Stopwatch.StartNew();
                        long n = 0;
                        while (sw.ElapsedMilliseconds < ms && !stop()) { Compute(7); n++; }
                        Interlocked.Add(ref pieces, n);
                        lock (all) seconds = Math.Max(seconds, sw.Elapsed.TotalSeconds);
                    }) { IsBackground = true, Priority = threads == 1 ? ThreadPriority.AboveNormal : ThreadPriority.Normal };
                    try { t.Start(); }
                    catch (Exception) { go.Set(); throw; }
                    all.Add(t);
                }
                Compute(7);
                go.Set();
                foreach (var t in all.ToList()) t.Join();
                return pieces * Ops / Math.Max(0.001, seconds);
            }

            static string Flops(double v) { return Meter.Show(MeterKind.Flops, v); }

            long done, before;

            public override void Tick(double seconds, bool whole)
            {
                long now = Interlocked.Read(ref done);
                if (whole && Part.Speed != null) Part.Speed.Add((now - before) * Ops / seconds);
                before = now;
            }

            List<PcFact> Now()
            {
                var limit = Sensors["cpu.limit"];
                string cores = L.T("Частота прямо сейчас. Ядра всегда немного отличаются; энергоэффективные работают заметно медленнее обычных.",
                    "The clock right now. Cores always differ a little; efficiency cores run noticeably slower than the others.");
                var f = new List<PcFact>
                {
                    ErrorsFact(),
                    Fact(L.T("Проверок сделано", "Checks done"), Interlocked.Read(ref done).ToString("N0", L.Culture), L.T("Каждая — 40 тысяч шагов вычислений, сверенных до последнего бита.", "Each one is 40 thousand steps of arithmetic, compared to the last bit.")),
                    DropFact(),
                    Fact(L.T("Потоков нагрузки", "Threads"), Threads.ToString(L.Culture), L.T("По одному на каждый логический процессор.", "One for every logical processor.")),
                    Fact(L.T("Быстрейшее ядро", "Fastest core"), Meter.Show(MeterKind.Frequency, Sensors.FastestCore), cores),
                    Fact(L.T("Медленнейшее ядро", "Slowest core"), Meter.Show(MeterKind.Frequency, Sensors.SlowestCore), cores),
                };
                if (limit != null && limit.Any)
                    f.Add(Fact(limit.Title(), limit.Show(limit.Last), L.T("100 % — ограничений нет. Меньше — Windows или плата держат частоту ниже из-за нагрева, питания или режима энергии.",
                        "100 %: no limit. Less: Windows or the board keeps the clock lower because of heat, power or the power mode."), limit.Last < 90 ? HealthLevel.Warning : HealthLevel.Unknown));
                return f;
            }

            public override void Measure(Func<bool> stop)
            {
                double one = Speed(1, 2500, stop);
                if (stop()) return;
                double many = Speed(Threads, 3500, stop);
                if (stop()) return;
                Part.Add(() => L.T("Одно ядро", "One core"), () => Flops(one),
                    () => L.T("Скорость расчётов на одном ядре. От неё зависит отзывчивость программ и многих игр.", "How fast one core calculates. Programs and many games feel quick because of it."));
                Part.Add(() => L.T("Все ядра", "All cores"), () => Flops(many),
                    () => L.T("Скорость всех ядер вместе. Важна для монтажа, рендера и архивов.", "How fast all the cores are together. It matters for video, rendering and archives."));
                Part.Add(() => L.T("Прирост от ядер", "Gain from cores"), () => "×" + (many / one).ToString("0.0", L.Culture),
                    () => L.T("Во сколько раз все ядра быстрее одного. Меньше числа ядер — нормально: под общей нагрузкой частота ниже.", "How many times all the cores are faster than one. Less than the number of cores is normal: the clock is lower when all work."));
            }

            public override void Work(Func<bool> stop)
            {
                Part.Live = Now;
                var right = Enumerable.Range(0, 16).Select(Compute).ToArray();
                var all = new List<Thread>();
                for (int i = 1; i < Threads; i++)
                {
                    int k = i;
                    var t = new Thread(() => Loop(right, k, stop)) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Stress cpu" };
                    all.Add(t);
                    t.Start();
                }
                Loop(right, 0, stop);
                foreach (var t in all) t.Join();
            }

            void Loop(ulong[] right, int n, Func<bool> stop)
            {
                Spot(n);
                while (!stop())
                {
                    if (Compute(n % 16) != right[n % 16]) Interlocked.Increment(ref Part.Errors);
                    Interlocked.Increment(ref done);
                    n++;
                }
            }
        }

        // ---------- graphics ----------

        class GpuWork : Load
        {
            public long Luid, Memory;
            GpuLoad load;

            public override void Measure(Func<bool> stop)
            {
                load = new GpuLoad(Luid, Memory);
                var sw = Stopwatch.StartNew();
                double best = 0;
                while (sw.ElapsedMilliseconds < 3000 && !stop()) { load.Step(stop); best = Math.Max(best, load.Flops); }
                if (stop()) return;
                load.MeasureMemory();
                double mem = load.MemorySpeed;
                long tested = load.MemoryTested;
                Part.Add(() => L.T("Вычисления", "Arithmetic"), () => Meter.Show(MeterKind.Flops, best),
                    () => L.T("Измеренная скорость расчётов. Обычно ниже, чем пишет производитель.", "The measured speed of calculations. Usually below what the maker states."));
                if (mem > 0) Part.Add(() => L.T("Видеопамять", "Its memory"), () => Meter.Show(MeterKind.Speed, mem),
                    () => L.T("Скорость копирования внутри видеопамяти: чтение и запись вместе.", "How fast data is copied inside its memory: reading and writing together."));
                if (tested > 0) Part.Add(() => L.T("Проверяется памяти", "Memory checked"), () => L.Size(tested),
                    () => L.T("Столько видеопамяти записывается и сверяется во время нагрузки.", "This much of its memory is written and compared under load."));
                Part.Errors = load.Errors;
            }

            public override void Work(Func<bool> stop)
            {
                Part.Live = Now;
                while (!stop()) { load.Step(stop); Part.Errors = load.Errors; steps++; }
            }

            long steps;

            public override void Tick(double seconds, bool whole) { if (whole && Part.Speed != null && load.Flops > 0) Part.Speed.Add(load.Flops); }

            List<PcFact> Now()
            {
                var f = new List<PcFact>
                {
                    ErrorsFact(),
                    Fact(L.T("Выполнено заданий", "Jobs done"), Interlocked.Read(ref steps).ToString("N0", L.Culture), L.T("Короткие расчёты видеокарты. Ответ каждой порции сверяется с верным.", "Short calculations on the card. The answers are compared with the right ones.")),
                    DropFact(),
                };
                foreach (string id in new[] { ".mclock", ".mem", ".fan" })
                {
                    var m = Sensors[Part.Id + id];
                    if (m != null && m.Any) f.Add(MeterFact(m, id == ".fan" ? L.T("Скорость кулера видеокарты. Без нагрузки он может стоять — это нормально.", "The card's fan. At rest it may stand still, and that is normal.")
                        : id == ".mem" ? L.T("Сколько видеопамяти занято всеми программами вместе.", "How much of its memory all the programs take together.")
                        : L.T("Частота видеопамяти. Под нагрузкой держится высокой, в покое падает.", "The clock of its memory. High under load, low at rest.")));
                }
                var t = Sensors[Part.Id + ".temp"];
                if (t != null && t.Any && t.Told) f.Add(Fact(L.T("Сбрасывает частоту от", "Slows down from"), t.Show(t.Warn), L.T("С этой температуры видеокарта сама снижает частоту.", "From this temperature on the card lowers its clock by itself.")));
                return f;
            }

            public override void Close() { if (load != null) load.Dispose(); }
        }

        // ---------- memory ----------

        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr VirtualAlloc(IntPtr at, IntPtr size, uint type, uint protect);
        [DllImport("kernel32.dll")] static extern bool VirtualFree(IntPtr at, IntPtr size, uint type);

        static IntPtr Alloc(long bytes) { return VirtualAlloc(IntPtr.Zero, (IntPtr)bytes, 0x3000 /* reserve, commit */, 4); }
        static void Free(IntPtr p) { if (p != IntPtr.Zero) VirtualFree(p, IntPtr.Zero, 0x8000); }

        unsafe class RamWork : Load
        {
            public long Limit;
            const int Chunk = 32 << 20;
            readonly List<IntPtr> chunks = new List<IntPtr>();
            long done, before, passes, held;

            public override void Tick(double seconds, bool whole)
            {
                long now = Interlocked.Read(ref done);
                if (whole && Part.Speed != null) Part.Speed.Add((now - before) / seconds);
                before = now;
            }

            List<PcFact> Now()
            {
                return new List<PcFact>
                {
                    ErrorsFact(),
                    Fact(L.T("Под проверкой", "Being checked"), L.Size(Interlocked.Read(ref held)), L.T("Вся свободная память, кроме запаса для Windows и программ.", "All free memory except a reserve for Windows and your programs.")),
                    Fact(L.T("Полных проходов", "Full passes"), Interlocked.Read(ref passes).ToString("N0", L.Culture), L.T("Сколько раз вся эта память записана новым узором и сверена.", "How many times all of it was written with a new pattern and compared.")),
                    Fact(L.T("Записано и сверено", "Written and compared"), L.Size(Interlocked.Read(ref done) / 2), L.T("Объём за все проходы вместе. Чем он больше, тем надёжнее вывод.", "The amount over all the passes. The larger it is, the surer the result.")),
                    Fact(L.T("Осталось свободно", "Left free"), L.Size(Sensors.FreeMemory()), L.T("Запас для Windows и открытых программ. Тест его не занимает.", "The reserve for Windows and the open programs. The test leaves it alone.")),
                };
            }

            public override void Measure(Func<bool> stop)
            {
                long size = Math.Min(256L << 20, Math.Max(64L << 20, Sensors.FreeMemory() / 8));
                if (Limit > 0) size = Math.Min(size, Limit);
                size = size / Chunk * Chunk;
                if (Sensors.FreeMemory() < size + (1L << 30) || size == 0) throw new StressException(L.T("мало свободной памяти — закройте программы", "too little free memory — close some programs"));
                IntPtr block = Alloc(size);
                if (block == IntPtr.Zero) throw new StressException(L.T("Windows не дала память для проверки", "Windows gave no memory for the test"));
                try
                {
                    int n = Math.Max(1, Math.Min(8, Environment.ProcessorCount / 2));
                    if (Limit > 0) n = Math.Min(n, 2);
                    Spread(block, size, 1, n, 300, stop, true);   // the pages are really there from here on
                    double write = Spread(block, size, 2, n, 1200, stop, true), read = Spread(block, size, 2, n, 1200, stop, false);
                    if (stop()) return;
                    double ns = Latency(block, Math.Min(size, 128L << 20), stop);
                    if (stop()) return;
                    Part.Add(() => L.T("Чтение", "Read"), () => Meter.Show(MeterKind.Speed, read),
                        () => L.T("Сколько данных память отдаёт за секунду. С двумя каналами заметно быстрее, чем с одним.", "How much data the memory gives in a second. Two channels are noticeably faster than one."));
                    Part.Add(() => L.T("Запись", "Write"), () => Meter.Show(MeterKind.Speed, write),
                        () => L.T("Сколько данных память принимает за секунду. Обычно меньше, чем при чтении.", "How much data the memory takes in a second. Usually less than reading."));
                    Part.Add(() => L.T("Задержка", "Latency"), () => ns.ToString("0", L.Culture) + L.T(" нс", " ns"),
                        () => L.T("Весь путь от ядра до памяти и обратно, поэтому больше отклика из сведений о памяти. Меньше — лучше.", "The whole way from a core to the memory and back, so it is more than the latency in the memory details. Less is better."));
                }
                finally { Free(block); }
            }

            static double Spread(IntPtr block, long size, ulong seed, int threads, int ms, Func<bool> stop, bool write)
            {
                long part = size / threads / 64 * 64, bytes = 0;
                var sw = Stopwatch.StartNew();
                var all = Enumerable.Range(0, threads).Select(i => new Thread(() =>
                {
                    byte* p = (byte*)block + part * i;
                    while (sw.ElapsedMilliseconds < ms && !stop())
                    {
                        if (write) Fill((ulong*)p, part, seed); else sink = Sum((ulong*)p, part);
                        Interlocked.Add(ref bytes, part);
                    }
                }) { IsBackground = true }).ToList();
                Go(all);
                return bytes / Math.Max(0.001, sw.Elapsed.TotalSeconds);
            }

            static volatile ulongBox sink;
            class ulongBox { public ulong V; public static implicit operator ulongBox(ulong v) { return new ulongBox { V = v }; } }

            static ulong Sum(ulong* p, long bytes)
            {
                Vector4 a = Vector4.Zero, b = a, c = a, d = a;
                Vector4* v = (Vector4*)p, end = (Vector4*)((byte*)p + bytes);
                for (; v + 4 <= end; v += 4) { a += v[0]; b += v[1]; c += v[2]; d += v[3]; }
                a += b + c + d;
                return (ulong)BitConverter.DoubleToInt64Bits(a.X + a.Y + a.Z + a.W);
            }

            /// <summary>Every cell depends on its place and the seed: a stuck address line shows as well as a stuck bit.</summary>
            static void Fill(ulong* p, long bytes, ulong seed)
            {
                long n = bytes / 8;
                ulong v = seed * 0x9E3779B97F4A7C15UL;
                for (long i = 0; i + 4 <= n; i += 4)
                {
                    p[i] = v; p[i + 1] = ~v; p[i + 2] = v ^ 0x5555555555555555UL; p[i + 3] = v ^ 0xAAAAAAAAAAAAAAAAUL;
                    v += 0x9E3779B97F4A7C15UL;
                }
            }

            static long Check(ulong* p, long bytes, ulong seed)
            {
                long n = bytes / 8, wrong = 0;
                ulong v = seed * 0x9E3779B97F4A7C15UL;
                for (long i = 0; i + 4 <= n; i += 4)
                {
                    if (((p[i] ^ v) | (p[i + 1] ^ ~v) | (p[i + 2] ^ v ^ 0x5555555555555555UL) | (p[i + 3] ^ v ^ 0xAAAAAAAAAAAAAAAAUL)) != 0) wrong++;
                    v += 0x9E3779B97F4A7C15UL;
                }
                return wrong;
            }

            /// <summary>A walk through the memory in random order: every step has to wait for the one before.</summary>
            static double Latency(IntPtr block, long size, Func<bool> stop)
            {
                int n = (int)(size / 64);
                var order = new int[n];
                for (int i = 0; i < n; i++) order[i] = i;
                var rnd = new Random(5);
                for (int i = n - 1; i > 0; i--) { int k = rnd.Next(i); int t = order[i]; order[i] = order[k]; order[k] = t; }
                byte* p = (byte*)block;
                for (int i = 0; i < n; i++) *(int*)(p + (long)i * 64) = order[i];
                int at = 0;
                long steps = 0;
                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 600 && !stop())
                {
                    for (int i = 0; i < 20000; i++) at = *(int*)(p + (long)at * 64);
                    steps += 20000;
                }
                sink = (ulong)at;
                return sw.Elapsed.TotalMilliseconds * 1e6 / Math.Max(1, steps);
            }

            /// <summary>Always left to Windows and the open programs.</summary>
            static long Reserve()
            {
                var m = Sensors.TotalMemory();
                return Math.Max(3L << 29, Math.Min(4L << 30, m / 100 * 15));
            }

            public override void Work(Func<bool> stop)
            {
                long want = Sensors.FreeMemory() - Reserve();
                if (Limit > 0) want = Math.Min(want, Limit);
                int threads = Limit > 0 ? 1 : Math.Max(1, Math.Min(4, Environment.ProcessorCount / 4));
                Part.Unproven = true;
                try
                {
                    for (bool room = true; room && !stop() && (long)(chunks.Count + 1) * Chunk <= want;)
                    {
                        // Taken little by little: the first writes make Windows find the pages.
                        int from = chunks.Count, next = from - 1;
                        while (chunks.Count < from + 8 * threads && (long)(chunks.Count + 1) * Chunk <= want)
                        {
                            IntPtr c = Alloc(Chunk);
                            if (c == IntPtr.Zero) { room = false; break; }
                            chunks.Add(c);
                        }
                        Go(Enumerable.Range(0, threads).Select(_ => new Thread(() =>
                        {
                            // (Every one of them, also when stopping: an unwritten one would read as a mistake.)
                            int i;
                            while ((i = Interlocked.Increment(ref next)) < chunks.Count) Fill((ulong*)chunks[i], Chunk, 1);
                        }) { IsBackground = true, Priority = ThreadPriority.BelowNormal }).ToList());
                        Interlocked.Exchange(ref held, (long)chunks.Count * Chunk);
                        Part.Live = Now;
                        if (Sensors.FreeMemory() < Reserve()) break;
                    }
                    held = (long)chunks.Count * Chunk;
                    Part.Live = Now;
                    if (chunks.Count == 0) throw new StressException(L.T("мало свободной памяти — закройте программы", "too little free memory — close some programs"));
                    ulong seed = 1;
                    while (!stop())
                    {
                        // Other programs came for memory: some of it goes back.
                        while (chunks.Count > 4 && Sensors.FreeMemory() < Reserve() / 2)
                        {
                            for (int i = 0; i < 4; i++) { Free(chunks[chunks.Count - 1]); chunks.RemoveAt(chunks.Count - 1); }
                            Interlocked.Exchange(ref held, (long)chunks.Count * Chunk);
                        }
                        int next = -1;
                        ulong old = seed, fresh = seed + 1;
                        var all = Enumerable.Range(0, threads).Select(_ => new Thread(() =>
                        {
                            int i;
                            while (!stop() && (i = Interlocked.Increment(ref next)) < chunks.Count)
                            {
                                long wrong = Check((ulong*)chunks[i], Chunk, old);
                                if (wrong > 0) Interlocked.Add(ref Part.Errors, wrong);
                                Fill((ulong*)chunks[i], Chunk, fresh);
                                Interlocked.Add(ref done, 2L * Chunk);
                            }
                        }) { IsBackground = true, Priority = ThreadPriority.BelowNormal }).ToList();
                        Go(all);
                        // (Stopped half-way, some chunks hold the new pattern and some the old one: nothing more is read.)
                        seed = fresh;
                        if (next >= chunks.Count - 1 && !stop()) { Interlocked.Increment(ref passes); Part.Unproven = false; }
                    }
                }
                finally
                {
                    foreach (var c in chunks) Free(c);
                    chunks.Clear();
                }
            }
        }

        // ---------- disk ----------

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sec, uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern unsafe bool ReadFile(SafeFileHandle h, void* buffer, int count, out int done, NativeOverlapped* at);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern unsafe bool WriteFile(SafeFileHandle h, void* buffer, int count, out int done, NativeOverlapped* at);

        unsafe class DiskWork : Load
        {
            public long FileBytes, WriteLimit;
            const int Block = 1 << 20;
            string path;
            SafeFileHandle first;
            long size, written, compared;

            List<PcFact> Now()
            {
                var f = new List<PcFact>
                {
                    ErrorsFact(),
                    Fact(L.T("Прочитано и сверено", "Read and compared"), L.Size(Interlocked.Read(ref compared)), L.T("Данные читаются с диска и сверяются с тем, что было записано.", "The data is read back from the disk and compared with what was written.")),
                    Fact(L.T("Записано", "Written"), L.Size(Interlocked.Read(ref written)) + L.T(" из ", " of ") + L.Size(WriteLimit), L.T("Дальше тест только читает: ресурс SSD считается по записи.", "After that it only reads: an SSD's life is counted in writes.")),
                    Fact(L.T("Временный файл", "Temporary file"), L.Size(size), L.T("Удалится сам, даже если программа закроется.", "It removes itself, even if the program closes.")),
                };
                foreach (string id in new[] { ".iops", ".busy" })
                {
                    var m = Sensors[Part.Id + id];
                    if (m != null && m.Any) f.Add(MeterFact(m, id == ".busy" ? L.T("Сколько времени диск занят работой. Около 100 % во время теста — нормально.", "How much of the time the disk is at work. About 100 % is normal during the test.")
                        : L.T("Сколько чтений и записей диск выполняет за секунду.", "How many reads and writes the disk does in a second.")));
                }
                double warn = Part.Disk.WarnAt;
                if (warn > 0) f.Add(Fact(L.T("Предел температуры", "Temperature limit"), Meter.Show(MeterKind.Temperature, warn), L.T("Предупреждение самого диска; выше он замедляется.", "The disk's own warning mark; above it the disk slows down.")));
                return f;
            }
            const ulong Seed = 0xD1B54A32D192ED03UL;

            /// <summary>Past Windows' cache (the disk is measured, not the memory), and gone with the last handle, however the program ends.</summary>
            SafeFileHandle Open(bool create)
            {
                // (Only the first one deletes: closing any that does would end the file for the others.)
                var h = CreateFileW(path, 0xC0000000 | (create ? 0x00010000u /* delete */ : 0), create ? 3u : 7u /* nobody else may rename or delete it */, IntPtr.Zero, create ? 1u : 3u, 0x20000000u | (create ? 0x04000000u : 0), IntPtr.Zero);
                if (h.IsInvalid) throw new StressException(new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()).Message);
                return h;
            }

            static void Pattern(ulong* p, long block)
            {
                // Different in every 4 KB, and nothing a controller could compress.
                for (int k = 0; k < Block / 4096; k++)
                {
                    ulong x = (ulong)(block * 256 + k + 1) * Seed;
                    for (int i = 0; i < 512; i++) { x ^= x << 13; x ^= x >> 7; x ^= x << 17; *p++ = x; }
                }
            }

            static bool Same(ulong* p, long page, int pages)
            {
                for (int k = 0; k < pages; k++)
                {
                    ulong x = (ulong)(page + k + 1) * Seed, bad = 0;
                    for (int i = 0; i < 512; i++) { x ^= x << 13; x ^= x >> 7; x ^= x << 17; bad |= *p++ ^ x; }
                    if (bad != 0) return false;
                }
                return true;
            }

            /// <summary>Throws when the disk did not do it.</summary>
            static void Io(SafeFileHandle h, void* buffer, long at, int count, bool write)
            {
                var o = new NativeOverlapped { OffsetLow = (int)at, OffsetHigh = (int)(at >> 32) };
                int done;
                if (!(write ? WriteFile(h, buffer, count, out done, &o) : ReadFile(h, buffer, count, out done, &o))) throw Broken(write, Marshal.GetLastWin32Error());
                if (done != count) throw Broken(write, 0);
            }

            /// <summary>Several threads, each with its own handle: a queue of requests, as programs make them. Returns bytes a second.</summary>
            double Many(int threads, int ms, Func<bool> stop, Func<int, SafeFileHandle, IntPtr, long> one)
            {
                long bytes = 0;
                Exception failed = null;
                var sw = Stopwatch.StartNew();
                var all = Enumerable.Range(0, threads).Select(i => new Thread(() =>
                {
                    IntPtr buffer = Alloc(Block);
                    try
                    {
                        using (var h = Open(false))
                            while (sw.ElapsedMilliseconds < ms && !stop() && failed == null)
                            {
                                long n = one(i, h, buffer);
                                if (n <= 0) break;
                                Interlocked.Add(ref bytes, n);
                            }
                    }
                    catch (Exception ex) { failed = ex; }
                    finally { Free(buffer); }
                }) { IsBackground = true }).ToList();
                Go(all);
                if (failed != null) throw failed;
                return bytes / Math.Max(0.001, sw.Elapsed.TotalSeconds);
            }

            internal static StressException Broken(bool write, int error)
            {
                // The disk was unplugged or fell asleep with its bus, or somebody else took the space: it is not at fault.
                if (error == 112 || error == 39) return new StressException(L.T("место на диске закончилось", "the disk ran out of space"));
                if (new[] { 2, 3, 6, 21, 55, 433, 995, 1006, 1110, 1112, 1167, 1617 }.Contains(error)) return new StressException(L.T("диск отключился", "the disk was disconnected"));
                return new StressException((write ? L.T("диск не смог записать данные", "the disk could not write") : L.T("диск не смог прочитать данные", "the disk could not read")) + (error != 0 ? L.T(" (ошибка ", " (error ") + error + ")" : ""), true);
            }

            public override void Measure(Func<bool> stop)
            {
                var v = Part.Volume;
                long free = new System.IO.DriveInfo(v.Letter).AvailableFreeSpace;
                // Never more than half of what is free, and always 2 GB left.
                long target = Math.Min(FileBytes, Math.Min(free / 2, free - (2L << 30))) / Block * Block;
                if (target < 64L << 20) throw new StressException(L.T("мало места на диске", "too little space on the disk"));
                string name = "DriveUP-" + Guid.NewGuid().ToString("N") + ".tmp";
                path = v.Letter + "\\" + name;
                // After a crash or a power cut in the middle nobody removes it: the next start does.
                Settings.NoteFile(path, true);
                try { first = Open(true); }
                catch (StressException)
                {
                    Settings.NoteFile(path, false);
                    // The root is closed to a program without administrator rights; the temporary folder is not.
                    string temp = System.IO.Path.GetTempPath();
                    if (!temp.StartsWith(v.Letter, StringComparison.OrdinalIgnoreCase)) throw;
                    path = System.IO.Path.Combine(temp, name);
                    Settings.NoteFile(path, true);
                    first = Open(true);
                }

                // Written first, in one piece: what is read later is really there.
                long next = -1, most = 0;
                double write = Many(4, 9000, stop, (i, h, b) =>
                {
                    long n = Interlocked.Increment(ref next);
                    if ((n + 1) * Block > target) return 0;
                    Pattern((ulong*)b, n);
                    Io(h, (void*)b, n * Block, Block, true);
                    long end = (n + 1) * Block;
                    long seen;
                    while (end > (seen = Interlocked.Read(ref most)) && Interlocked.CompareExchange(ref most, end, seen) != seen) { }
                    Interlocked.Add(ref written, Block);
                    return Block;
                });
                size = most;
                if (stop() || size < 16 * Block) { if (!stop()) throw new StressException(L.T("диск сейчас слишком медленный для проверки", "the disk is too slow to test right now")); return; }
                long blocks = size / Block, pages = size / 4096;
                next = -1;
                double read = Many(8, 3000, stop, (i, h, b) => { Io(h, (void*)b, Interlocked.Increment(ref next) % blocks * Block, Block, false); return Block; });
                var rnd = new Random();
                double small = Many(1, 2500, stop, (i, h, b) => { Io(h, (void*)b, (long)(rnd.NextDouble() * pages) * 4096, 4096, false); return 4096; });
                if (stop()) return;
                Part.Add(() => L.T("Чтение", "Read"), () => Meter.Show(MeterKind.Speed, read),
                    () => L.T("Чтение подряд большими кусками: так копируются большие файлы.", "Reading in large pieces one after another: the way large files are copied."));
                Part.Add(() => L.T("Запись", "Write"), () => Meter.Show(MeterKind.Speed, write),
                    () => L.T("Запись подряд большими кусками. На долгой записи многие SSD замедляются.", "Writing in large pieces one after another. Many SSDs slow down when the writing goes on for long."));
                Part.Add(() => L.T("Мелкие файлы", "Small files"), () => Meter.Show(MeterKind.Speed, small),
                    () => L.T("Чтение по 4 КБ из случайных мест, по одному. От него зависит запуск Windows и программ.", "Reading 4 KB at a time from random places. It decides how fast Windows and programs start."));
                Part.Add(() => L.T("Отклик", "Response"), () => small <= 0 ? "" : (4096 / small * 1e6).ToString(4096 / small < 0.0001 ? "0" : "#,0", L.Culture) + L.T(" мкс", " µs"),
                    () => L.T("Сколько ждать одного кусочка в 4 КБ. SSD — обычно до сотен микросекунд, жёсткий диск — тысячи.", "How long one piece of 4 KB takes. An SSD: usually up to hundreds of microseconds, a hard disk: thousands."));
            }

            public override void Work(Func<bool> stop)
            {
                Part.Live = Now;
                long blocks = size / Block, next = -1;
                Many(Part.Disk.Kind == "HDD" ? 1 : 4, int.MaxValue, stop, (i, h, b) =>
                {
                    long n = Interlocked.Increment(ref next), at = n % blocks;
                    Io(h, (void*)b, at * Block, Block, false);
                    if (!Same((ulong*)b, at * 256, 256)) Interlocked.Increment(ref Part.Errors);
                    Interlocked.Add(ref compared, Block);
                    // One block in four is written again, as long as the total stays small: an SSD's life is counted in writes.
                    if (n % 4 == 0 && Interlocked.Read(ref written) < WriteLimit)
                    {
                        Pattern((ulong*)b, at);   // the right data, not a mistake just read
                        Io(h, (void*)b, at * Block, Block, true);
                        Interlocked.Add(ref written, Block);
                    }
                    return Block;
                });
            }

            public override void Close()
            {
                if (first != null) first.Dispose();
                if (path != null) Settings.NoteFile(path, false);
            }
        }
    }
}
