using static Cindra.Core.Localizer;
using Cindra.Core;
using Cindra.Network;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace Cindra
{
    public partial class MainWindow
    {
        private static readonly int[] ReconnectDelaySeconds = { 1, 2, 4, 8, 15, 15, 15, 15 };

        private CancellationTokenSource? _reconnect;
        private Action<RoomClient>? _restoreChoices;
        private string _joinedAddress = string.Empty;

        private bool CanReconnect(RoomClient client) =>
            client.DroppedUnexpectedly && _removalNotice == null && _server == null;

        private async Task ReconnectAsync(RoomClient lost, string reason)
        {
            var cancel = new CancellationTokenSource();
            _reconnect = cancel;

            string name = lost.Username;
            byte[]? session = lost.SessionToken;
            bool wasSharing = _screenCapture.IsCapturing;
            _restoreChoices = RememberChoices(lost);

            EndSession();
            AddSystemText(reason);
            if (wasSharing) AddSystemText("Screen sharing stopped.");

            var failure = ConnectFailure.Unknown;
            string detail = string.Empty;
            for (int attempt = 1; attempt <= ReconnectDelaySeconds.Length; attempt++)
            {
                ShowReconnecting(attempt);
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(ReconnectDelaySeconds[attempt - 1]), cancel.Token);
                }
                catch (OperationCanceledException) { return; }

                var client = CreateClient();
                bool success;
                (success, failure, detail) = await client.ConnectAsync(_joinedAddress, name, PwdRoom.Password, resume: session);
                if (cancel.IsCancellationRequested)
                {
                    client.Dispose();
                    return;
                }

                if (success)
                {
                    EndReconnecting();
                    FinishConnecting(client);
                    AddSystemText("Reconnected to the room.");
                    return;
                }

                _client = null;
                if (failure is ConnectFailure.Rejected or ConnectFailure.NotVerified) break;
            }

            string notice = failure == ConnectFailure.Rejected ? detail : "Could not reconnect to the room.";
            AddSystemText(notice);
            DisconnectAll();
            SetLobbyNotice(notice);
        }

        private Action<RoomClient> RememberChoices(RoomClient client)
        {
            HashSet<string> Names(Func<byte, bool> chosen) =>
                client.ConnectedUsers.Where(u => chosen(u.Key)).Select(u => u.Value).ToHashSet();

            var voice = Names(_audioService.MutedUsers.Contains);
            var stream = Names(_audioService.MutedStreamUsers.Contains);
            var chat = Names(_chatMutedUsers.Contains);
            var hidden = Names(_hiddenStreams.Contains);

            return joined =>
            {
                foreach (var (id, user) in joined.ConnectedUsers)
                {
                    if (voice.Contains(user)) _audioService.MutedUsers.Add(id);
                    if (stream.Contains(user)) _audioService.MutedStreamUsers.Add(id);
                    if (chat.Contains(user)) _chatMutedUsers.Add(id);
                    if (hidden.Contains(user)) SetStreamHidden(id, true);
                }
            };
        }

        private void RestoreChoices(RoomClient client)
        {
            if (client.ConnectedUsers.IsEmpty || _restoreChoices is not { } restore) return;
            _restoreChoices = null;
            restore(client);
        }

        private void ShowReconnecting(int attempt)
        {
            LblEmptyStageTitle.Text = T("reconnect.title");
            LblEmptyStageSub.Text = T("reconnect.attempt", attempt, ReconnectDelaySeconds.Length);
        }

        private void EndReconnecting()
        {
            _reconnect = null;
            LblEmptyStageTitle.SetBinding(TextBlock.TextProperty, Localizer.BindingFor("stage.emptyTitle"));
            LblEmptyStageSub.SetBinding(TextBlock.TextProperty, Localizer.BindingFor("stage.emptySubtitle"));
        }

        private void CancelReconnect()
        {
            _restoreChoices = null;
            if (_reconnect is not { } pending) return;
            EndReconnecting();
            pending.Cancel();
        }
    }
}
