using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using static Cindra.Core.Localizer;

namespace Cindra
{
    public partial class MainWindow
    {
        private WindowState _stateBeforeMinimize = WindowState.Normal;

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr window);

        private void TrackMinimize()
        {
            if (WindowState != WindowState.Minimized)
            {
                _stateBeforeMinimize = WindowState;
                return;
            }

            if (ChkMinimizeToTray.IsChecked != true) return;
            Dispatcher.BeginInvoke(() =>
            {
                if (WindowState == WindowState.Minimized && _notifier?.SetResident(true) == true) Hide();
            });
        }

        private void RestoreWindow()
        {
            if (!IsVisible) Show();
            if (WindowState == WindowState.Minimized) WindowState = _stateBeforeMinimize;
            _notifier?.SetResident(false);
            Activate();
        }

        private void ShowTrayMenu()
        {
            var open = new MenuItem { Header = T("tray.open") };
            open.Click += (_, _) => RestoreWindow();
            var exit = new MenuItem { Header = T("tray.exit") };
            exit.Click += (_, _) => Close();

            var menu = new ContextMenu { Placement = PlacementMode.MousePoint };
            menu.Items.Add(open);
            menu.Items.Add(exit);
            menu.Opened += (_, _) =>
            {
                if (PresentationSource.FromVisual(menu) is HwndSource popup) SetForegroundWindow(popup.Handle);
            };
            menu.IsOpen = true;
        }
    }
}
