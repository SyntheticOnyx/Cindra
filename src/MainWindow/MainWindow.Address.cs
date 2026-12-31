using System;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using static Cindra.Core.Localizer;

namespace Cindra
{
    public partial class MainWindow
    {
        private const string AddressMask = "••••••••••";
        private static readonly Regex AnyAddress = new(@"\d{1,3}(\.\d{1,3}){3}");

        private string? _lobbyAddress;
        private string? _otherAddresses;
        private DispatcherTimer? _copiedTimer;
        private bool _roomAddressCopied;
        private bool _lobbyAddressCopied;

        private bool AddressHidden => _config.HideAddress || _config.StreamerMode;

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
            UpdateLobbyTexts();
            RefreshSystemNotices();
        }

        private void TxtIp_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (PwdIp != null && PwdIp.Password != TxtIp.Text) PwdIp.Password = TxtIp.Text;
        }

        private void PwdIp_PasswordChanged(object sender, RoutedEventArgs e)
        {
            if (TxtIp.Text != PwdIp.Password) TxtIp.Text = PwdIp.Password;
        }

        private string MaskAddresses(string text)
        {
            if (!AddressHidden) return text;

            string typed = TxtIp.Text.Trim();
            if (typed.Length > 3) text = text.Replace(typed, AddressMask, StringComparison.OrdinalIgnoreCase);
            return AnyAddress.Replace(text, AddressMask);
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
            bool hidden = AddressHidden;
            TxtRoomIp.Visibility = !hidden && !_roomAddressCopied ? Visibility.Visible : Visibility.Hidden;
            LblRoomIpMask.Visibility = hidden && !_roomAddressCopied ? Visibility.Visible : Visibility.Hidden;
            LblRoomIpCopied.Visibility = _roomAddressCopied ? Visibility.Visible : Visibility.Hidden;

            BtnHideIp.Content = hidden ? "\uE7B3" : "\uED1A";
            BtnHideIp.ToolTip = T(_config.StreamerMode ? "address.streamer" : hidden ? "address.show" : "address.hide");
            BtnHideIp.IsEnabled = BtnHideLobbyIp.IsEnabled = !_config.StreamerMode;
            ToolTipService.SetShowOnDisabled(BtnHideIp, true);
            ToolTipService.SetShowOnDisabled(BtnHideLobbyIp, true);
            BtnHideLobbyIp.Content = BtnHideIp.Content;
            BtnHideLobbyIp.ToolTip = BtnHideIp.ToolTip;
            TxtIp.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
            PwdIp.Visibility = hidden ? Visibility.Visible : Visibility.Collapsed;
            PwdIp.IsEnabled = TxtIp.IsEnabled;
            if (PwdIp.Password != TxtIp.Text) PwdIp.Password = TxtIp.Text;
            BtnRoomIp.ToolTip = T("address.copy") + (!hidden && _otherAddresses != null ? "\n" + T("address.others", _otherAddresses) : "");

            BtnCopyAddress.Content = _lobbyAddressCopied ? "\uE73E" : "\uE8C8";
            BtnCopyAddress.ToolTip = T(_lobbyAddressCopied ? "address.copied" : "address.copy");
        }

        private string SystemNoticeText(string raw)
        {
            string text = TranslateNetworkText(raw);
            return AddressHidden && raw.StartsWith(HostedPrefix)
                ? AnyAddress.Replace(text, AddressMask)
                : text;
        }

        private void RefreshSystemNotices()
        {
            foreach (var sys in _systemNotices)
                sys.Block.Text = $"[{sys.Time:HH:mm}] {SystemNoticeText(sys.RawEnglishText)}";
        }
    }
}
