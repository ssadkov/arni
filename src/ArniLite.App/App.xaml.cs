using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using ArniLite.Windows;
using ArniLite.Core;
using ArniLite.Storage;

namespace ArniLite
{
    public partial class App : Application
    {
        private static Mutex _instance;
        private static EventWaitHandle _show;

        protected override void OnStartup(StartupEventArgs e)
        {
            DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
            TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
            var preferences = new PreferencesStore();
            StringCatalog.SetLanguage(preferences.Value.Language);
            DiagnosticLog.Current.Write("app_start", phase: AppVersion.Display + "-" + AppVersion.Platform);
            var os = new OsProbe().Detect();
            TlsBootstrap.Configure(os);
            base.OnStartup(e);
            if (e.Args.Any(arg => arg == "--self-check"))
            {
                var output = e.Args.SkipWhile(arg => arg != "--self-check").Skip(1).FirstOrDefault();
                SelfCheck.Run(os, string.IsNullOrWhiteSpace(output) ? "g0-self-check.txt" : output);
                Shutdown(0);
                return;
            }

            _instance = new Mutex(true, @"Local\ArniLite.SingleInstance", out var created);
            if (!created)
            {
                try
                {
                    using (var show = EventWaitHandle.OpenExisting(@"Local\ArniLite.ShowMainWindow"))
                    {
                        show.Set();
                    }
                }
                catch (WaitHandleCannotBeOpenedException)
                {
                    MessageBox.Show(StringCatalog.Get("AlreadyRunning"));
                }

                Shutdown(0);
                return;
            }

            _show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\ArniLite.ShowMainWindow");
            var window = new MainWindow(os, preferences);
            var listener = new Thread(() =>
            {
                try
                {
                    while (_show.WaitOne())
                    {
                        if (window.Dispatcher.HasShutdownStarted) return;
                        window.Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (!window.Dispatcher.HasShutdownStarted) window.Reveal();
                        }));
                    }
                }
                catch (ObjectDisposedException)
                {
                }
            })
            { IsBackground = true, Name = "ArniLite.Show" };
            listener.Start();
            window.Show();
        }

        private static void OnDispatcherUnhandledException(object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs args)
        {
            WriteCrash(args.Exception, "unhandled_exception");
            // Keep the process alive so a tray icon is not orphaned until the next hover.
            args.Handled = true;
        }

        private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs args)
        {
            WriteCrash(args.ExceptionObject as Exception, "domain_unhandled_exception");
        }

        private static void OnUnobservedTaskException(object sender, UnobservedTaskExceptionEventArgs args)
        {
            WriteCrash(args.Exception, "unobserved_task_exception");
            args.SetObserved();
        }

        private static void WriteCrash(Exception exception, string name)
        {
            if (exception == null) return;
            DiagnosticLog.Current.Write(name, exception: exception);
            try
            {
                var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Arnion", "ArniLite");
                Directory.CreateDirectory(directory);
                File.AppendAllText(Path.Combine(directory, "crash.log"), DateTimeOffset.Now.ToString("o") + Environment.NewLine + exception + Environment.NewLine);
            }
            catch (Exception)
            {
            }
        }
    }
}
