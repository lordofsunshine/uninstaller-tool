using System;
using System.Security.Principal;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using UninstallerTool.Infrastructure;
using UninstallerTool.Theme;
using UninstallerTool.Views;
using UninstallerTool.Views.Dialogs;

namespace UninstallerTool
{
    public partial class App : Application
    {
        private Mutex _instanceMutex;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            if (!AcquireSingleInstance())
            {
                Shutdown();
                return;
            }

            Log.Initialize();
            ThemeManager.Initialize();
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnWindowLoaded));
            DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;

            var window = new MainWindow();
            MainWindow = window;
            window.Show();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            if (_instanceMutex != null)
            {
                try
                {
                    _instanceMutex.ReleaseMutex();
                }
                catch (ApplicationException)
                {
                }

                _instanceMutex.Dispose();
                _instanceMutex = null;
            }

            base.OnExit(e);
        }

        private bool AcquireSingleInstance()
        {
            var identity = WindowsIdentity.GetCurrent();
            var userId = identity.User == null ? Environment.UserName : identity.User.Value;
            var created = false;
            try
            {
                _instanceMutex = new Mutex(true, @"Local\UninstallerTool_" + userId, out created);
            }
            catch (UnauthorizedAccessException)
            {
                MessageBox.Show("Uninstaller Tool is already running in this session.", "Uninstaller Tool", MessageBoxButton.OK, MessageBoxImage.Information);
                return false;
            }

            if (created)
            {
                return true;
            }

            _instanceMutex.Dispose();
            _instanceMutex = null;
            MessageBox.Show("Uninstaller Tool is already running.", "Uninstaller Tool", MessageBoxButton.OK, MessageBoxImage.Information);
            return false;
        }

        private static void OnWindowLoaded(object sender, RoutedEventArgs e)
        {
            if (sender is Window window)
            {
                ThemeManager.AttachWindow(window);
                WindowSizing.Fit(window);
            }
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            Log.Exception("Unhandled exception", e.Exception);
            MessageDialog.Show(
                MainWindow,
                "Unexpected error",
                "The application hit an unexpected error." + Environment.NewLine +
                "Details were written to the log file:" + Environment.NewLine +
                AppPaths.LogFile,
                MessageResult.Ok);
            e.Handled = true;
        }

        private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            Log.Exception("Fatal exception", e.ExceptionObject as Exception);
        }
    }
}
