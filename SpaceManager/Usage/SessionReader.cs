using System;

namespace SpaceManager
{
    /// <summary>允许计时、中断和权限不足场景在没有桌面输入的情况下确定性回放。</summary>
    internal interface ISessionReader
    {
        DateTime UtcNow
        {
            get;
        }
        long Monotonic
        {
            get;
        }
        bool IsInteractive();
        bool TryLast(long tick, out long last);
        IntPtr CurrentWindow();
        ProcessFact ReadWindow(IntPtr window, DateTime observed);
    }

    internal sealed class WindowsSessionReader : ISessionReader
    {
        public DateTime UtcNow => DateTime.UtcNow;
        public long Monotonic => Foreground.GetTickCount64();
        public bool IsInteractive() => Foreground.IsInteractive();
        public bool TryLast(long tick, out long last) => Foreground.TryLast(tick, out last);
        public IntPtr CurrentWindow() => Foreground.GetForegroundWindow();
        public ProcessFact ReadWindow(IntPtr window, DateTime observed)
        {
            var process = Foreground.WindowProcess(window);
            return process.Pid > 0 && process.Birth > 0 && observed.Ticks - process.Birth < TimeSpan.TicksPerMinute * 2 ?
                Foreground.MainProcess(process) : process;
        }
    }
}
