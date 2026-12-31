using System.ComponentModel;
using static Cindra.Core.Localizer;

namespace Cindra
{
    public partial class MainWindow
    {
        private bool _exitConfirmed;
        private bool _confirmingExit;

        private bool EndsRoomForOthers => _server != null && _client is { ConnectedUsers.Count: > 1 };

        private bool ConfirmEndingRoom()
        {
            if (_confirmingExit) return false;
            _confirmingExit = true;
            try
            {
                RestoreWindow();
                return AppDialog.Confirm(this, T("room.endTitle"), T("room.endMessage"), T("room.endConfirm"));
            }
            finally
            {
                _confirmingExit = false;
            }
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            base.OnClosing(e);
            if (e.Cancel) return;

            if (!_exitConfirmed && EndsRoomForOthers)
            {
                e.Cancel = true;
                Dispatcher.BeginInvoke(() =>
                {
                    if (!ConfirmEndingRoom()) return;
                    _exitConfirmed = true;
                    Close();
                });
                return;
            }

            StorePlacement();
        }
    }
}
