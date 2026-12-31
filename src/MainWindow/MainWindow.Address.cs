using System;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Threading;
using static Cindra.Core.Localizer;

namespace Cindra
{
    public partial class MainWindow
    {
        private string? _lobbyAddress;
        private string? _otherAddresses;
        private DispatcherTimer? _copiedTimer;
        private bool _roomAddressCopied;
        private bool _lobbyAddressCopied;

        private void BtnRoomIp_Click(object sender, RoutedEventArgs e)
        {
            if (TryCopy(TxtRoomIp.Text)) ShowCopied(room: true);
        }

        private void BtnCopyAddress_Click(object sender, RoutedEventArgs e)
        {
            if (_lobbyAddress != null && TryCopy(_lobbyAddress)) ShowCopied(room: false);
        }

        private void BtnHideIp_Click(object sender, RoutedEventArgs e)
        {
            _config.HideAddress = !_config.HideAddress;
            _config.Save();
            UpdateAddressView();
            RefreshSystemNotices();
        }

        private static bool TryCopy(string text)
        {
            try
            {
                Clipboard.SetText(text);
                return true;
            }
            catch (ExternalException)
            {
                return false;
            }
        }

        private void ShowCopied(bool room)
        {
            _roomAddressCopied = room;
            _lobbyAddressCopied = !room;
            UpdateAddressView();

            if (_copiedTimer == null)
            {
                _copiedTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
                _copiedTimer.Tick += (_, _) =>
                {
                    _copiedTimer.Stop();
                    _roomAddressCopied = _lobbyAddressCopied = false;
                    UpdateAddressView();
                };
            }
            _copiedTimer.Stop();
            _copiedTimer.Start();
        }

        private void UpdateAddressView()
        {
            bool hidden = _config.HideAddress;
            TxtRoomIp.Visibility = !hidden && !_roomAddressCopied ? Visibility.Visible : Visibility.Hidden;
            LblRoomIpMask.Visibility = hidden && !_roomAddressCopied ? Visibility.Visible : Visibility.Hidden;
            LblRoomIpCopied.Visibility = _roomAddressCopied ? Visibility.Visible : Visibility.Hidden;

            BtnHideIp.Content = hidden ? "\uE7B3" : "\uED1A";
            BtnHideIp.ToolTip = T(hidden ? "address.show" : "address.hide");
            BtnRoomIp.ToolTip = T("address.copy") + (!hidden && _otherAddresses != null ? "\n" + T("address.others", _otherAddresses) : "");

            BtnCopyAddress.Content = _lobbyAddressCopied ? "\uE73E" : "\uE8C8";
            BtnCopyAddress.ToolTip = T(_lobbyAddressCopied ? "address.copied" : "address.copy");
        }

        private string SystemNoticeText(string raw)
        {
            string text = TranslateNetworkText(raw);
            return _config.HideAddress && raw.StartsWith(HostedPrefix)
                ? Regex.Replace(text, @"\d{1,3}(\.\d{1,3}){3}", "••••••••••")
                : text;
        }

        private void RefreshSystemNotices()
        {
            foreach (var sys in _systemNotices)
                sys.Block.Text = $"[{sys.Time:HH:mm}] {SystemNoticeText(sys.RawEnglishText)}";
        }
    }
}
