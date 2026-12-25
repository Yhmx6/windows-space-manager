using System;
using System.IO;
using System.Security.Principal;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace SpaceManager
{
    public partial class App : Application
    {
        private Mutex mutex;
        private bool owned;
        private EventWaitHandle activation;
        private RegisteredWaitHandle listener;
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            if (Environment.OSVersion.Version.Major < 10 || Environment.OSVersion.Version.Build < 19045 || !Environment.Is64BitProcess)
            {
                MessageBox.Show("此版本面向 Windows 10 22H2（19045）及以上的 64 位系统。", Info.Title, MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown(2);
                return;
            }
            var sid = WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName;
            string id = @"Local\YhmxSpaceManager." + Info.Id(sid);
            mutex = new Mutex(true, id, out owned);
            if (!owned)
            {
                try
                {
                    using var wake = EventWaitHandle.OpenExisting(id + ".activate");
                    wake.Set();
                }
                catch (WaitHandleCannotBeOpenedException) { }
                Shutdown(0);
                return;
            }
            activation = new EventWaitHandle(false, EventResetMode.AutoReset, id + ".activate");
            try
            {
                var store = new Store(Info.DefaultData);
                var main = new MainWindow(store);
                if (Array.Exists(e.Args, a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase)))
                {
                    main.ShowActivated = false;
                    main.WindowState = WindowState.Minimized;
                }
                MainWindow = main;
                DispatcherUnhandledException += OnUnhandled;
                listener = ThreadPool.RegisterWaitForSingleObject(activation, (_, timeout) =>
                {
                    if (!timeout && !Dispatcher.HasShutdownStarted)
                        Dispatcher.BeginInvoke(new Action(main.Reveal));
                }, null, Timeout.Infinite, false);
                main.Show();
            }
            catch (Exception ex)
            {
                MessageBox.Show("没有成功启动。原数据未被重置。\n\n" + Info.ShortError(ex), Info.Title, MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(1);
            }
        }
        private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            if (e.Exception is OutOfMemoryException || e.Exception is StackOverflowException)
                return;
            if (MainWindow is MainWindow w && w.IsLoaded)
            {
                e.Handled = true;
                w.Alert("当前操作未完成", e.Exception);
            }
        }
        protected override void OnExit(ExitEventArgs e)
        {
            listener?.Unregister(null);
            activation?.Dispose();
            if (owned)
                mutex?.ReleaseMutex();
            mutex?.Dispose();
            base.OnExit(e);
        }
    }
}
