using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using static Cindra.Core.Localizer;

namespace Cindra
{
    public partial class MainWindow
    {
        private const int NoticeSeconds = 10;

        private DispatcherTimer? _noticeTimer;
        private string? _lobbyNotice;
        private int _noticeSecondsLeft;
        private bool _noticeSpinning;

        private void SetLobbyNotice(string? rawEnglishText)
        {
            _lobbyNotice = rawEnglishText;
            _noticeSecondsLeft = NoticeSeconds;

            if (_noticeTimer == null)
            {
                _noticeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                _noticeTimer.Tick += (_, _) => TickNotice();
            }
            if (rawEnglishText == null) _noticeTimer.Stop();
            else _noticeTimer.Start();

            UpdateLobbyTexts();
        }

        private void TickNotice()
        {
            if (WindowState == WindowState.Minimized || --_noticeSecondsLeft > 0) return;
            SetLobbyNotice(null);
        }

        private void BtnNoticeClose_Click(object sender, RoutedEventArgs e) => SetLobbyNotice(null);

        private void ShowNotice()
        {
            bool busy = _connecting || _updateStatus != null;
            string text = _updateStatus
                ?? (_connecting ? T("lobby.connecting")
                : _lobbyNotice != null ? TranslateNetworkText(_lobbyNotice) : "");
            bool show = text.Length > 0 && LobbyView.Visibility == Visibility.Visible;

            LblLobbyStatus.Text = MaskAddresses(text);
            LobbyNotice.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            NoticeSpinner.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            NoticeIcon.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
            BtnNoticeClose.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
            SpinNotice(show && busy);
        }

        private void SpinNotice(bool spin)
        {
            if (spin == _noticeSpinning) return;
            _noticeSpinning = spin;
            NoticeSpin.BeginAnimation(RotateTransform.AngleProperty,
                spin ? new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1)) { RepeatBehavior = RepeatBehavior.Forever } : null);
        }
    }
}
