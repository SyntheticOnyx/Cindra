using static Cindra.Core.Localizer;
using Cindra.Core;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;

namespace Cindra
{
    public partial class MainWindow
    {
        private void CmbLanguage_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!IsLoaded || CmbLanguage.SelectedItem is not LanguageInfo language) return;
            Localizer.Current.Use(language.Code);
            ApplyLanguage();
            SaveCurrentConfig();
        }

        private static void SetTextLanguage(Window window)
        {
            try
            {
                var culture = CultureInfo.GetCultureInfo(Localizer.Current.Code);
                CultureInfo.DefaultThreadCurrentUICulture = culture;
                CultureInfo.CurrentUICulture = culture;
                window.Language = XmlLanguage.GetLanguage(Localizer.Current.Code);
            }
            catch (ArgumentException) { }
        }

        private void ApplyLanguage()
        {
            foreach (Window window in Application.Current.Windows) SetTextLanguage(window);
            SetTextLanguage(this);
            FitDockLater();
            UpdateShareButtonText();
            UpdatePreviewButtonText();
            RefreshHotkeyButtons();
            UpdateMicTestButton();
            ShowSettingsPage();
            RefreshPins();
            RefreshMembersList();
            UpdateLobbyTexts();
            ShowUpdateNotice();
            if (_screenTiles.Count > 0) RefreshStageLayout();
            foreach (var tile in _screenTiles.Values) RefreshStreamControls(tile);

            int upload = CmbModalUpload.SelectedIndex;
            CmbModalUpload.SelectedIndex = -1;
            CmbModalUpload.SelectedIndex = upload;

            foreach (var item in _chatHeaders)
                item.Header.Text = $"{(item.IsMine ? T("user.you") : item.SenderName)} • {item.Time:HH:mm}";

            RefreshSystemNotices();
            UpdateTypingText();
            UpdateComposeBar();
        }

        private const string HostedPrefix = "Room hosted at ";
        private const string BadLanguagePrefix = "Invalid language file: ";

        private static readonly Dictionary<string, string> KnownMessages = new()
        {
            ["Disconnected from room."] = "notice.disconnected",
            ["Reconnected to the room."] = "notice.reconnected",
            ["Recent messages sent before you joined:"] = "notice.historyStart",
            ["This room shows recent messages to people who join."] = "notice.historyOn",
            ["This room no longer shows recent messages to people who join."] = "notice.historyOff",
            ["Could not reconnect to the room."] = "notice.reconnectFailed",
            ["The room was closed."] = "notice.roomClosed",
            ["Connection to the room was lost."] = "notice.roomLost",
            ["Screen sharing stopped."] = "notice.shareStopped",
            ["Could not capture the computer sound."] = "notice.noSystemAudio",
            ["The sound of this window cannot be captured on its own. Sharing without sound."] = "notice.noWindowSound",
            ["Too many wrong passwords. Try again in a minute."] = "error.tooManyAttempts",
            ["Stream sound muted: it is being shared from this same computer."] = "notice.streamLoop",
            ["You are banned from this room."] = "error.banned",
            ["Invalid room password."] = "error.password",
            ["This room has no password. Leave the password field empty."] = "error.noPassword",
            ["Room is full."] = "error.full",
            ["The host locked the room."] = "notice.roomLocked",
            ["The host unlocked the room."] = "notice.roomUnlocked",
            ["This room uses a different version of Cindra. Some features may not work."] = "notice.roomVersion",
            ["Could not open the microphone. Others cannot hear you."] = "notice.noMicrophone",
            ["Could not open the audio output. You cannot hear the room."] = "notice.noOutput"
        };

        private static readonly (string Suffix, string Key)[] NamedNotices =
        {
            (" joined the room.", "notice.joined"),
            (" left the room.", "notice.left"),
            (" was kicked by Host.", "notice.kicked"),
            (" was banned by Host.", "notice.banned"),
            (" is using a different version of Cindra.", "notice.peerVersion")
        };

        private static string TranslateNetworkText(string raw)
        {
            if (KnownMessages.TryGetValue(raw, out var key)) return T(key);
            foreach (var (suffix, suffixKey) in NamedNotices)
                if (raw.EndsWith(suffix)) return T(suffixKey, raw[..^suffix.Length]);
            if (raw.StartsWith(BadLanguagePrefix)) return T("notice.badLanguage", raw[BadLanguagePrefix.Length..]);
            if (raw.StartsWith(HostedPrefix))
            {
                string[] lines = raw[HostedPrefix.Length..].Split("\nAlso: ", 2);
                return T("notice.hosted", lines[0]) + (lines.Length > 1 ? "\n" + T("notice.also", lines[1]) : "");
            }
            return raw;
        }
    }
}
