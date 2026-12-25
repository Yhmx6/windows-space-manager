using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Interop;
using System.Windows.Threading;

namespace SpaceManager
{
    /// <summary>仅用户主动开启后接入当前交互会话。一次只有一个前台计时对象。</summary>
    internal sealed class Collector : IDisposable
    {
        private readonly Dispatcher dispatcher;
        private readonly DispatcherTimer beat;
        private readonly Store store;
        private readonly ISessionReader reader;
        private readonly Timeline line = new Timeline();
        private readonly LaunchBook launches = new LaunchBook();
        private readonly Foreground.HookProc callback;
        private readonly HwndSource window;
        private readonly IntPtr owner;
        private bool listening, sessionRegistered, desktopLocked, suspended, disconnected, disposed, sampling;
        private IntPtr hook;
        private long lastFlush, lastIdentity;
        private IntPtr lastWindow;
        private ProcessFact cached;
        private int generation;
        private Dictionary<string, Preference> preferences = new Dictionary<string, Preference>(Info.CI);
        public AppResolver Resolver { get; private set; } = new AppResolver(Array.Empty<Installed>());
        public event Action Updated;
        public bool Enabled
        {
            get; private set;
        }
        public bool Paused
        {
            get; private set;
        }
        public bool Running => listening && Enabled && !Paused;
        public string Issue { get; private set; } = "";
        public bool PollOnly => Running && hook == IntPtr.Zero;
        public bool SessionNotifications => sessionRegistered;
        public DateTime? SinceUtc
        {
            get; private set;
        }
        public string ActiveApp => Running && line.Current?.State == Presence.Active && !line.Idle ? line.Current.App : null;
        public string CurrentText
        {
            get
            {
                if (Issue != "")
                    return "记录中断";
                if (!Enabled)
                    return SinceUtc.HasValue ? "记录已关闭" : "未开启记录";
                if (Paused)
                    return "记录已暂停";
                var now = line.Current;
                if (now == null)
                    return "正在接入";
                if (line.Idle)
                    return "空闲已暂停";
                return now.State switch
                {
                    Presence.Inactive => "会话暂停",
                    Presence.Missing => "暂未记录",
                    Presence.Unknown => "未关联的前台应用",
                    Presence.Excluded => "已排除的应用",
                    _ => Resolver.Name(now.App)
                };
            }
        }
        public Collector(Store db, IntPtr hwnd) : this(db, hwnd, new WindowsSessionReader()) { }
        internal Collector(Store db, IntPtr hwnd, ISessionReader source)
        {
            reader = source ?? throw new ArgumentNullException(nameof(source));
            dispatcher = Dispatcher.CurrentDispatcher;
            store = db;
            owner = hwnd;
            window = hwnd == IntPtr.Zero ? null : HwndSource.FromHwnd(hwnd);
            callback = OnSwitch;
            beat = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(1) };
            beat.Tick += Beat;
            long first = store.Number("enabledSince");
            if (first > 0 && first <= DateTime.MaxValue.Ticks)
                SinceUtc = new DateTime(first, DateTimeKind.Utc);
            Enabled = store.Flag("tracking");
            Paused = Enabled && store.Flag("paused");
        }
        public void Configure(IEnumerable<Installed> apps, Dictionary<string, Preference> prefs)
        {
            if (Running)
                Sample();
            preferences = prefs.ToDictionary(p => p.Key, p => p.Value.Copy(), Info.CI);
            Resolver = new AppResolver(apps, preferences);
            cached = default;
            lastWindow = IntPtr.Zero;
            if (Running)
                Sample();
        }
        public void Restore()
        {
            if (Enabled && !Paused && !listening)
                Start();
        }
        public void Start()
        {
            if (disposed || Running)
                return;
            Issue = "";
            var now = Timeline.WholeMs(reader.UtcNow);
            try
            {
                store.StartRecording(now);
                SinceUtc ??= now;
                Enabled = true;
                Paused = false;
                line.Reset();
                launches.Begin(now.Ticks);
                desktopLocked = false;
                disconnected = false;
                suspended = false;
                lastFlush = reader.Monotonic;
                cached = default;
                lastWindow = IntPtr.Zero;
                if (window != null)
                {
                    window.AddHook(Session);
                    sessionRegistered = Foreground.WTSRegisterSessionNotification(owner, 0);
                    hook = Foreground.SetWinEventHook(3, 3, IntPtr.Zero, callback, 0, 0, 0);
                    beat.Start();
                }
                generation++;
                listening = true;
                Sample();
            }
            catch (Exception e) { Fault(e); }
            Updated?.Invoke();
        }
        public void Pause() => Stop(true, "暂停记录");
        public void Disable() => Stop(false, "关闭记录");
        private void Stop(bool pause, string note)
        {
            if (disposed)
                return;
            if (listening)
                Sample();
            bool final = listening && line.Current != null;
            // 即使本地存储已满，也必须先停止观察，不能等最后一次写入成功才停。
            Unhook();
            Enabled = pause;
            Paused = pause;
            try
            {
                if (final)
                    Flush(pause ? "paused" : "disabled", note);
                else
                    store.SetRecordingState(pause, pause);
                Issue = "";
            }
            catch (Exception ex) { Fault(ex); }
            Updated?.Invoke();
        }
        public void Clear()
        {
            Unhook();
            line.Reset();
            Enabled = false;
            Paused = false;
            try
            {
                store.ClearUsage();
                SinceUtc = null;
                Issue = "";
            }
            catch (Exception ex) { Fault(ex); throw; }
            Updated?.Invoke();
        }
        public void RecordSettingChange(bool exclusionChanged, string id, bool linkChanged = false)
        {
            if ((exclusionChanged || linkChanged) && SinceUtc.HasValue)
                store.Set("excludeSince." + id, reader.UtcNow.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (Running)
            {
                Sample();
                if (listening)
                    Flush("active", linkChanged ? "更改主程序关联" : exclusionChanged ? "更新应用排除" : "更改空闲设置");
            }
        }
        private void Unhook()
        {
            listening = false;
            generation++;
            beat.Stop();
            if (hook != IntPtr.Zero)
            {
                Foreground.UnhookWinEvent(hook);
                hook = IntPtr.Zero;
            }
            if (sessionRegistered)
            {
                Foreground.WTSUnRegisterSessionNotification(owner);
                sessionRegistered = false;
            }
            if (window != null && !window.IsDisposed)
                window.RemoveHook(Session);
            cached = default;
        }
        private void Fault(Exception ex)
        {
            Issue = Info.ShortError(ex);
            Unhook();
            Paused = Enabled;
            try
            {
                store.SetRecordingState(Enabled, true);
            }
            catch { }
        }
        private void Beat(object sender, EventArgs e) => Poll();
        internal void Poll()
        {
            if (Running)
            {
                Sample();
                Updated?.Invoke();
            }
        }
        private void OnSwitch(IntPtr h, uint type, IntPtr hwnd, int obj, int child, uint thread, uint time)
        {
            if (!listening || disposed || dispatcher.HasShutdownStarted || h != hook)
                return;
            int version = generation;
            // 回调本身不做磁盘或进程查询，避免重入。
            dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (!listening || version != generation)
                    return;
                Sample(hwnd, time);
                Updated?.Invoke();
            }));
        }
        private IntPtr Session(IntPtr hwnd, int message, IntPtr w, IntPtr l, ref bool handled)
        {
            if (!listening)
                return IntPtr.Zero;
            if (message == 0x1e)
            {
                TimeZoneInfo.ClearCachedData();
                Sample();
                return IntPtr.Zero;
            }
            int code = unchecked((int)w.ToInt64());
            if (message == 0x2B1)
            {
                switch (code)
                {
                    case 7:
                        desktopLocked = true;
                        break;
                    case 8:
                        desktopLocked = false;
                        break;
                    case 2:
                    case 4:
                    case 6:
                        disconnected = true;
                        break;
                    case 1:
                    case 3:
                    case 5:
                        disconnected = false;
                        break;
                    default:
                        return IntPtr.Zero;
                }
            }
            else if (message == 0x218)
            {
                if (code == 4)
                    suspended = true;
                else if (code == 7 || code == 18)
                    suspended = false;
                else
                    return IntPtr.Zero;
            }
            else
                return IntPtr.Zero;
            Sample();
            if (listening)
                try
                {
                    Flush("active", desktopLocked || disconnected || suspended ? "会话暂停" : "会话恢复");
                }
                catch (Exception e) { Fault(e); }
            Updated?.Invoke();
            return IntPtr.Zero;
        }
        private void Sample(IntPtr requested = default, uint? eventTime = null)
        {
            if (sampling || !listening || disposed)
                return;
            sampling = true;
            try
            {
                long clock = reader.Monotonic;
                long lag = eventTime.HasValue ? unchecked((uint)clock - eventTime.Value) : 0;
                if (lag > 6000 || (line.Current != null && clock - lag < line.Current.Tick))
                    return;
                var now = new Observation { Utc = reader.UtcNow.AddMilliseconds(-lag), Tick = clock - lag, Zone = TimeZoneInfo.Local };
                if (desktopLocked || disconnected || suspended || !reader.IsInteractive())
                    now.State = Presence.Inactive;
                else if (!reader.TryLast(clock, out now.LastInput))
                    now.State = Presence.Missing;
                else
                {
                    var hwnd = requested == IntPtr.Zero ? reader.CurrentWindow() : requested;
                    now.LastInput = Math.Min(now.LastInput, now.Tick);
                    if (eventTime.HasValue || hwnd != lastWindow || now.Tick - lastIdentity >= 5000 || cached.Pid == 0)
                    {
                        cached = reader.ReadWindow(hwnd, now.Utc);
                        lastWindow = hwnd;
                        lastIdentity = now.Tick;
                    }
                    string id = Resolver.Resolve(cached);
                    Preference p = null;
                    if (id != null)
                        preferences.TryGetValue(id, out p);
                    now.State = id == null ? Presence.Unknown : p?.Excluded == true ? Presence.Excluded : Presence.Active;
                    if (now.State == Presence.Active)
                    {
                        now.App = id;
                        now.Always = p?.Always == true;
                        now.StartEvidence = cached.Birth > 0;
                        now.NewLaunch = launches.Observe(cached.Pid, cached.Birth, now.Utc.Ticks, true, AppResolver.LaunchEligible(cached.Path) && (now.Always || now.Tick - now.LastInput < Timeline.IdleMs));
                    }
                }
                var old = line.Current;
                // UI 阻塞、系统睡眠或异常中断时不按前一个应用补足整个空档。
                bool gap = old != null && now.Tick - old.Tick > 6000 && old.State != Presence.Inactive;
                line.Step(now, gap);
                if (now.Tick - lastFlush >= 10000)
                    Flush("active");
            }
            catch (Exception ex) { Fault(ex); }
            finally { sampling = false; }
        }
        private void Flush(string state, string note = "")
        {
            if (line.Current == null)
                return;
            store.SaveUsage(line.Buffer, line.Current.Utc, state, note);
            lastFlush = line.Current.Tick;
            line.Buffer.Clear();
        }
        internal void Checkpoint()
        {
            if (!Running)
                return;
            Sample();
            if (Running)
                Flush("active");
        }
        public Batch Read(DateTime start, DateTime end)
        {
            var data = store.ReadUsage(start.Date, end.Date);
            if (listening)
                data.Merge(line.Buffer, start.Date, end.Date);
            else if (SinceUtc.HasValue)
            {
                long at = store.Number("confirmed");
                if (at > 0 && at < reader.UtcNow.Ticks)
                {
                    var from = new DateTime(at, DateTimeKind.Utc);
                    var earliest = start.Date.ToUniversalTime();
                    if (from < earliest)
                        from = earliest;
                    var until = reader.UtcNow;
                    var latest = end.Date.AddDays(1).ToUniversalTime();
                    if (until > latest)
                        until = latest;
                    if (until > from)
                        Timeline.AddPeriod(data, from, (until.Ticks - from.Ticks) / 10000, TimeZoneInfo.Local, Presence.Missing);
                }
            }
            return data;
        }
        public void Dispose()
        {
            if (disposed)
                return;
            try
            {
                if (listening)
                {
                    Sample();
                    if (listening)
                        Flush("ended", "退出应用");
                }
            }
            finally { Unhook(); disposed = true; }
        }
    }
}
