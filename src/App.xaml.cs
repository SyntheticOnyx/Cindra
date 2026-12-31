using Cindra.Core;
using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;

namespace Cindra
{
    public partial class App : Application
    {
        private bool _isShowingError;

        private static void LogCrash(object error)
        {
            try
            {
                Directory.CreateDirectory(AppConfig.Folder);
                var path = Path.Combine(AppConfig.Folder, "crash.log");
                if (File.Exists(path) && new FileInfo(path).Length > 200_000) File.Delete(path);
                File.AppendAllText(path, $"{DateTime.Now:u} v{AppInfo.Version}{Environment.NewLine}{error}{Environment.NewLine}{Environment.NewLine}");
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"[App] Crash log not written: {ex.Message}");
            }
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            AppDomain.CurrentDomain.UnhandledException += (_, args) => LogCrash(args.ExceptionObject);

            DispatcherUnhandledException += (_, args) =>
            {
                Trace.TraceError($"[App] Unhandled exception: {args.Exception}");
                LogCrash(args.Exception);

                if (MainWindow == null || !MainWindow.IsLoaded) return;

                args.Handled = true;
                if (_isShowingError) return;

                _isShowingError = true;
                var message = Cindra.Core.Localizer.T("error.unexpected", args.Exception.Message);
                try
                {
                    AppDialog.Show(MainWindow, DialogKind.Error, message);
                }
                catch (Exception ex)
                {
                    Trace.TraceWarning($"[App] Dialog not shown: {ex.Message}");
                    MessageBox.Show(message, "Cindra", MessageBoxButton.OK, MessageBoxImage.Error);
                }
                _isShowingError = false;
            };

            TaskScheduler.UnobservedTaskException += (_, args) =>
            {
                Trace.TraceWarning($"[App] Unobserved task exception: {args.Exception}");
                args.SetObserved();
            };

            base.OnStartup(e);
        }
    }

}
