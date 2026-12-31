using Cindra.Core;
using System.Windows;
using System.Windows.Media.Effects;

namespace Cindra
{
    public partial class MainWindow
    {
        private int _openDialogs;

        internal void BeginDialogBackdrop()
        {
            if (_openDialogs++ > 0) return;
            DialogShade.Visibility = Visibility.Visible;
            UpdateVideoSurfaces();
            RootWindowGrid.Effect = new BlurEffect { Radius = 14, RenderingBias = RenderingBias.Performance };
            _notifier?.Play(NotificationSound.Alert, SldNotifyVol.Value);
        }

        internal void EndDialogBackdrop()
        {
            if (--_openDialogs > 0) return;
            RootWindowGrid.Effect = null;
            DialogShade.Visibility = Visibility.Collapsed;
            UpdateVideoSurfaces();
        }
    }
}
