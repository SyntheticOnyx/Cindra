using static Cindra.Core.Localizer;
using Cindra.Core;
using Cindra.Network;
using System.Windows;
using System.Windows.Threading;

namespace Cindra
{
    public partial class MainWindow
    {
        private async void BtnHost_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                SetConnectionUiState(isConnecting: true);
                _server = new RoomServer();
                _server.SetShareHistory(ChkShareHistory.IsChecked == true);
                _server.Start(5500, 5501, PwdRoom.Password);

                var addresses = LocalAddresses.Get();
                var hosted = addresses.FirstOrDefault(a => a.Address == TxtIp.Text.Trim()) ?? addresses.FirstOrDefault();
                TxtIp.Text = hosted?.Address ?? "127.0.0.1";

                await ConnectClientAsync("127.0.0.1");

                if (hosted != null && _client?.IsConnected == true)
                {
                    string others = string.Join(", ", addresses.Where(a => a != hosted).Select(a => $"{a.Address} ({a.Adapter})"));
                    AddSystemText($"Room hosted at {hosted.Address} ({hosted.Adapter})" + (others.Length > 0 ? $"\nAlso: {others}" : ""));
                    _otherAddresses = others.Length > 0 ? others : null;
                    UpdateAddressView();
                }
            }
            catch (Exception ex)
            {
                DisconnectAll();
                AppDialog.Show(this, DialogKind.Error, MaskAddresses(DescribeHostFailure(ex)));
            }
        }

        private async void BtnJoin_Click(object sender, RoutedEventArgs e)
        {
            string address = TxtIp.Text.Trim();
            if (!ConnectionDiagnosis.IsValidAddress(address))
            {
                ShowError(address.Length == 0 ? T("connect.noAddress") : T("connect.badAddress", address));
                return;
            }

            SetConnectionUiState(isConnecting: true);
            await ConnectClientAsync(address);
        }

        private async System.Threading.Tasks.Task ConnectClientAsync(string ip)
        {
            if (string.IsNullOrWhiteSpace(TxtUsername.Text)) TxtUsername.Text = "Guest";
            _removalNotice = null;
            ClearChat();
            _clearedThrough = _newestMessageId = 0;
            SetLobbyNotice(null);
            SaveCurrentConfig();
            _joinedAddress = ip;
            var client = CreateClient();

            string password = PwdRoom.Password;
            var (success, failure, detail) = await client.ConnectAsync(ip, TxtUsername.Text.Trim(), password);
            if (client != _client) return;
            if (!success)
            {
                string message = await DescribeConnectFailureAsync(failure, ip, detail, _server != null, password.Length > 0);
                if (client != _client) return;
                DisconnectAll();
                ShowError(message);
                return;
            }

            if (client.ServerProtocol != AppInfo.ProtocolVersion)
                AddSystemText("This room uses a different version of Cindra. Some features may not work.");

            FinishConnecting(client);
        }

        private void FinishConnecting(RoomClient client)
        {
            _screenCapture.SenderId = client.ClientId;
            _audioService.SenderId = client.ClientId;
            StartSelectedAudioDevices();
            TxtRoomIp.Text = TxtIp.Text.Trim();
            _otherAddresses = null;
            UpdateAddressView();
            SetConnectionUiState(isConnected: true);
        }

        private RoomClient CreateClient()
        {
            var client = new RoomClient();
            _client = client;
            _ = client.SetAvatarAsync(_myAvatarPng);
            client.OnAvatarChanged += (id, png) => Dispatcher.BeginInvoke(() =>
            {
                if (client == _client) SetPeerAvatar(id, png);
            });
            client.OnMessageReceived += msg => Dispatcher.BeginInvoke(() =>
            {
                if (client != _client) return;
                if (msg.IsSystem && (msg.Text == $"{client.Username} was kicked by Host." || msg.Text == $"{client.Username} was banned by Host."))
                    _removalNotice = msg.Text;
                RenderChatMessage(msg);
            });
            client.OnPinned += pin => Dispatcher.BeginInvoke(() =>
            {
                if (client == _client) AddPin(pin);
            });
            client.OnMessageEdited += (id, oldKey, text) => Dispatcher.BeginInvoke(() =>
            {
                if (_client == client) ApplyEdit(id, oldKey, text);
            });
            client.OnMessageDeleted += (id, oldKey) => Dispatcher.BeginInvoke(() =>
            {
                if (_client == client) ApplyDelete(id, oldKey);
            });
            client.OnReactions += (id, reactions) => Dispatcher.BeginInvoke(() =>
            {
                if (_client == client) ApplyReactions(id, reactions);
            });
            client.OnUnpinned += key => Dispatcher.BeginInvoke(() =>
            {
                if (client == _client) RemovePin(key);
            });
            client.OnScreenStopped += senderId => Dispatcher.BeginInvoke(() =>
            {
                if (client != _client) return;
                SetStreamHidden(senderId, false);
                RemoveScreenTile(senderId);
            });
            client.OnUsersUpdated += () => Dispatcher.BeginInvoke(() =>
            {
                if (client != _client) return;

                var disconnectedIds = _screenTiles.Keys.Where(id => !client.ConnectedUsers.ContainsKey(id)).ToList();
                foreach (var id in disconnectedIds)
                    RemoveScreenTile(id);

                ApplySavedVolumes(client.ConnectedUsers);
                ForgetAbsentAvatars(client.ConnectedUsers.Keys);
                ForgetAbsentViewers(client);
                RestoreChoices(client);
                RefreshMembersList();
                RefreshStageLayout();

                UpdateStreamViewers(client);
                _screenCapture.Rate.RequestRefresh();
            });
            client.OnDisconnected += reason => Dispatcher.BeginInvoke(() =>
            {
                if (client != _client) return;
                if (CanReconnect(client))
                {
                    _ = ReconnectAsync(client, reason);
                    return;
                }
                AddSystemText(reason);
                DisconnectAll();
                SetLobbyNotice(_removalNotice ?? reason);
            });
            client.OnUdpPacketReceived += packet =>
            {
                if (packet.Length == 0 || client != _client || DropsHiddenStream(packet)) return;
                var type = (PacketType)packet[0];

                if (type == PacketType.ScreenSlice)
                    _screenReceiver.ProcessChunk(packet);
                else if (type == PacketType.ScreenVideo)
                    _screenReceiver.ProcessVideo(packet);
                else if (type == PacketType.ScreenResend && packet.Length >= 6 && packet.Length >= 6 + packet[5] * 2)
                {
                    if (packet[2] == client.ClientId)
                    {
                        var chunks = new ushort[packet[5]];
                        Buffer.BlockCopy(packet, 6, chunks, 0, chunks.Length * 2);
                        _screenCapture.Resend(BitConverter.ToUInt16(packet, 3), chunks);
                    }
                }
                else if (type == PacketType.StreamFeedback && packet.Length == 4)
                {
                    if (packet[2] == client.ClientId)
                        _screenCapture.Rate.RequestRefresh();
                }
                else if (type == PacketType.StreamFeedback && packet.Length >= 7)
                {
                    if (packet[2] == client.ClientId)
                        _screenCapture.Rate.Report(BitConverter.ToUInt16(packet, 3), BitConverter.ToUInt16(packet, 5));
                }
                else if (type == PacketType.Typing && packet.Length >= 3)
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (client == _client) SetTyping(packet[1], packet[2] != 0);
                    });
                }
                else if (type == PacketType.StreamHide)
                    NoteStreamHidden(client, packet);
                else if (type == PacketType.VoiceState)
                    NoteVoiceState(client, packet);
                else if (type is PacketType.VoiceAdpcm or PacketType.StreamAdpcm)
                {
                    NoteVoice(packet);
                    _audioService.PlayIncomingAudio(packet);
                }
            };

            return client;
        }

        private void AddSystemText(string rawEnglishText) =>
            AddToChat(new ChatEntry { SystemText = rawEnglishText, Time = DateTime.Now, Bytes = rawEnglishText.Length * 2 });

        private void BtnDisconnect_Click(object sender, RoutedEventArgs e)
        {
            if (EndsRoomForOthers && !ConfirmEndingRoom()) return;
            if (_client != null || _reconnect != null) AddSystemText("Disconnected from room.");
            DisconnectAll();
        }

        private void DisconnectAll()
        {
            CancelReconnect();
            EndSession();

            _server?.Dispose();
            _server = null;

            SetConnectionUiState(isConnected: false);
        }

        private void EndSession()
        {
            EndRecording();
            BtnShareScreen.IsChecked = false;
            UpdateShareButtonText();
            BtnStreamSettings.Visibility = Visibility.Collapsed;
            StreamSettingsOverlay.Visibility = Visibility.Collapsed;

            _screenCapture.Stop();
            _systemAudioCapture.Stop();
            _screenReceiver.ClearAll();

            _client?.Dispose();
            _client = null;
            _peerAvatars.Clear();
            ResetTyping();

            StopMicTest();
            _ = _audioService.StopAudioAsync();

            foreach (var tile in _screenTiles.Values)
            {
                tile.Pip?.Close();
                DetachSurface(tile);
            }
            _screenTiles.Clear();
            UpdateSidePanels();
            ClearPins();
            _frameQueues.Clear();
            _chatMutedUsers.Clear();
            _audioService.MutedUsers.Clear();
            _audioService.MutedStreamUsers.Clear();
            ResetVoiceIndicators();
            _spotlightSenderId = null;
            ResetWatching();
            GridScreens.Children.Clear();
            GridThumbnails.Children.Clear();
            ThumbnailsRow.Height = new GridLength(0);
            EmptyStagePlaceholder.Visibility = Visibility.Visible;
            LstMembers.ItemsSource = null;
        }

        private void SetConnectionUiState(bool isConnected = false, bool isConnecting = false)
        {
            BtnHost.IsEnabled = !isConnected && !isConnecting && !_updating;
            BtnJoin.IsEnabled = !isConnected && !isConnecting && !_updating;
            BtnDisconnect.IsEnabled = isConnected;
            TxtUsername.IsEnabled = !isConnected;
            TxtIp.IsEnabled = !isConnected;
            PwdRoom.IsEnabled = !isConnected;

            _connecting = isConnecting;
            ShowRoom(isConnected);
        }
    }
}
