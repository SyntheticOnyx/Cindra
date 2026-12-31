using Cindra.Core;
using Cindra.Network;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using static Cindra.Core.Localizer;

namespace Cindra
{
    public partial class MainWindow
    {
        private string? _removalNotice;
        private bool _connecting;

        private void ShowRoom(bool inRoom)
        {
            var room = inRoom ? Visibility.Visible : Visibility.Collapsed;
            bool wasInRoom = RoomWorkspace.Visibility == Visibility.Visible;

            RoomTopBar.Visibility = room;
            RoomWorkspace.Visibility = room;
            RoomDock.Visibility = room;
            LobbyView.Visibility = inRoom ? Visibility.Collapsed : Visibility.Visible;

            if (inRoom && !wasInRoom) ScrollChat.ScrollToEnd();
            if (inRoom) SetPasswordVisible(false);
            UpdateLockButton();
            UpdateLobbyTexts();
        }

        private void BtnLockRoom_Click(object sender, RoutedEventArgs e)
        {
            _server?.SetLocked(!_server.Locked);
            UpdateLockButton();
        }

        private void UpdateLockButton()
        {
            bool locked = _server?.Locked == true;
            BtnLockRoom.Visibility = _server != null ? Visibility.Visible : Visibility.Collapsed;
            BtnLockRoom.Content = locked ? "\uE72E" : "\uE785";
            BtnLockRoom.SetBinding(ToolTipProperty, Localizer.BindingFor(locked ? "room.unlock" : "room.lock"));
            if (locked) BtnLockRoom.SetResourceReference(ForegroundProperty, "Brush.AccentText");
            else BtnLockRoom.ClearValue(ForegroundProperty);
        }

        private void BtnShowPassword_Click(object sender, RoutedEventArgs e)
        {
            SetPasswordVisible(TxtPassword.Visibility != Visibility.Visible);
            if (TxtPassword.Visibility == Visibility.Visible)
            {
                TxtPassword.Focus();
                TxtPassword.CaretIndex = TxtPassword.Text.Length;
            }
            else
            {
                PwdRoom.Focus();
            }
        }

        private void TxtPassword_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (TxtPassword.Visibility == Visibility.Visible) PwdRoom.Password = TxtPassword.Text;
        }

        private void SetPasswordVisible(bool visible)
        {
            if (visible) TxtPassword.Text = PwdRoom.Password;
            TxtPassword.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            PwdRoom.Visibility = visible ? Visibility.Collapsed : Visibility.Visible;
            if (!visible) TxtPassword.Clear();

            BtnShowPassword.Content = visible ? "\uED1A" : "\uE7B3";
            BtnShowPassword.SetBinding(ToolTipProperty, Localizer.BindingFor(visible ? "password.hide" : "password.show"));
        }

        private void UpdateLobbyTexts()
        {
            ShowNotice();

            var address = LobbyView.Visibility == Visibility.Visible ? LocalAddresses.Get().FirstOrDefault() : null;
            _lobbyAddress = address?.Address;
            LblLobbyAddress.Text = address != null ? T("lobby.yourAddress", $"{(AddressHidden ? AddressMask : address.Address)} ({address.Adapter})") : "";
            LobbyAddressPanel.Visibility = address != null ? Visibility.Visible : Visibility.Collapsed;
            UpdateAddressView();
        }

        private void ShowSafetyNotice(bool show)
        {
            SafetyOverlay.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            LobbyView.IsEnabled = !show;
        }

        private void BtnSafety_Click(object sender, RoutedEventArgs e) => ShowSafetyNotice(true);

        private void BtnSafetyOk_Click(object sender, RoutedEventArgs e)
        {
            _config.SafetyNoticeAccepted = true;
            _config.Save();
            ShowSafetyNotice(false);
        }

        private void Lobby_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter || !BtnJoin.IsEnabled) return;
            e.Handled = true;
            BtnJoin_Click(BtnJoin, new RoutedEventArgs());
        }
    }
}
