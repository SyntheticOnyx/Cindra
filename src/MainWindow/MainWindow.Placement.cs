using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Cindra
{
    public partial class MainWindow
    {
        private const int SmallestSavedSide = 200;

        [StructLayout(LayoutKind.Sequential)]
        private struct WindowPlacementData
        {
            public int Length, Flags, ShowCommand;
            public int MinimizedX, MinimizedY, MaximizedX, MaximizedY;
            public int Left, Top, Right, Bottom;
        }

        [DllImport("user32.dll")]
        private static extern bool GetWindowPlacement(IntPtr window, ref WindowPlacementData placement);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPlacement(IntPtr window, ref WindowPlacementData placement);

        private bool TryGetPlacement(out IntPtr window, out WindowPlacementData placement)
        {
            window = new WindowInteropHelper(this).Handle;
            placement = new WindowPlacementData { Length = Marshal.SizeOf<WindowPlacementData>() };
            return window != IntPtr.Zero && GetWindowPlacement(window, ref placement);
        }

        private void RestorePlacement()
        {
            if (_config.WindowBounds is not { Length: 4 } saved) return;
            if (saved[2] - saved[0] < SmallestSavedSide || saved[3] - saved[1] < SmallestSavedSide) return;
            if (!TryGetPlacement(out var window, out var placement)) return;

            (placement.Left, placement.Top, placement.Right, placement.Bottom) = (saved[0], saved[1], saved[2], saved[3]);
            placement.ShowCommand = 0;
            SetWindowPlacement(window, ref placement);
            if (_config.WindowMaximized) WindowState = WindowState.Maximized;
        }

        private void StorePlacement()
        {
            if (!TryGetPlacement(out _, out var placement)) return;

            _config.WindowBounds = new[] { placement.Left, placement.Top, placement.Right, placement.Bottom };
            _config.WindowMaximized = WindowState == WindowState.Maximized
                || (WindowState == WindowState.Minimized && _stateBeforeMinimize == WindowState.Maximized);
        }
    }
}
