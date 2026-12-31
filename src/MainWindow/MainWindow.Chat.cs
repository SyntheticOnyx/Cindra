using Microsoft.Win32;
using static Cindra.Core.Localizer;
using Cindra.Core;
using Cindra.Media;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Cindra
{
    public partial class MainWindow
    {
        private void BtnClearChat_Click(object sender, RoutedEventArgs e)
        {
            _clearedThrough = _newestMessageId;
            ClearChat();
        }

        private void ClearChat()
        {
            ResetCompose();
            PanelMessages.Children.Clear();
            _chatTextBlocks.Clear();
            _chatHeaders.Clear();
            _chatAvatars.Clear();
            _systemNotices.Clear();
            _seenNames.Clear();
            CloseMentionSuggestions();
            ResetHistory();

            CloseVideoPlayers();
            CloseVoiceNotes();
            Dispatcher.BeginInvoke(DeleteTempFiles, DispatcherPriority.ApplicationIdle);
        }

        private void CloseVideoPlayers()
        {
            foreach (var player in _videoPlayers)
            {
                player.Stop();
                player.Close();
            }
            _videoPlayers.Clear();
        }

        private async void BtnSend_Click(object sender, RoutedEventArgs e)
        {
            if (_client == null || !_client.IsConnected || string.IsNullOrWhiteSpace(TxtMessage.Text)) return;
            if (_editing != null)
            {
                CommitEdit();
                return;
            }
            string text = TxtMessage.Text.Trim();
            TxtMessage.Clear();
            RememberEmojis(text);
            await _client.SendTextAsync(text, TakeReply());
        }

        private async void TxtMessage_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (HandleMentionKey(e)) return;

            if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
            {
                e.Handled = true;
                BtnSend_Click(sender, e);
            }
            else if (e.Key == Key.Escape && (_editing != null || _replyTo != null))
            {
                e.Handled = true;
                BtnCancelCompose_Click(sender, e);
            }
            else if (e.Key == Key.V && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                if (_client == null || !_client.IsConnected) return;
                try
                {
                    if (Clipboard.ContainsFileDropList())
                    {
                        e.Handled = true;
                        foreach (string? file in Clipboard.GetFileDropList())
                            if (file != null) await SendMediaFileAsync(file);
                        return;
                    }

                    BitmapSource? still = Clipboard.ContainsImage() ? Clipboard.GetImage() : null;
                    if (still == null && Clipboard.ContainsText()) return;
                    var gif = PastedGif.Find(Clipboard.GetDataObject());
                    if (gif.Bytes == null && gif.Address == null && still == null) return;

                    e.Handled = true;
                    await SendGifOrImageAsync(gif, still);
                }
                catch (Exception ex)
                {
                    ShowError(T("error.paste", DescribeFileError(ex)));
                }
            }
        }

        private async Task SendGifOrImageAsync((byte[]? Bytes, Uri? Address) gif, BitmapSource? still)
        {
            var client = _client;
            if (client == null || !client.IsConnected) return;

            byte[]? bytes = gif.Bytes;
            if (bytes == null && gif.Address != null) bytes = await PastedGif.DownloadAsync(gif.Address);
            if (bytes == null && still != null) bytes = BitmapSourceToPngBytes(still);

            if (bytes != null) await client.SendImageAsync(bytes, replyTo: TakeReply());
            else ShowError(T("error.gif"));
        }

        private async void BtnSendImage_Click(object sender, RoutedEventArgs e)
        {
            if (_client == null || !_client.IsConnected) return;
            var dlg = new OpenFileDialog
            {
                Filter = $"{T("filter.all")} (*.*)|*.*|{T("filter.images")}|*.png;*.jpg;*.jpeg;*.bmp;*.gif|{T("filter.videos")}|*.mp4;*.webm;*.mkv"
            };

            if (dlg.ShowDialog() == true)
            {
                await SendMediaFileAsync(dlg.FileName);
            }
        }

        private static bool CanDrop(IDataObject data)
        {
            if (data.GetDataPresent(DataFormats.FileDrop)) return true;
            var gif = PastedGif.Find(data);
            return gif.Bytes != null || gif.Address != null;
        }

        private void ChatPanel_DragEnter(object sender, DragEventArgs e)
        {
            if (_client != null && _client.IsConnected && CanDrop(e.Data))
                ChatDropOverlay.Visibility = Visibility.Visible;
        }

        private void ChatPanel_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = (_client != null && _client.IsConnected && CanDrop(e.Data))
                ? DragDropEffects.Copy
                : DragDropEffects.None;
            e.Handled = true;
        }

        private void ChatPanel_DragLeave(object sender, DragEventArgs e) =>
            ChatDropOverlay.Visibility = Visibility.Collapsed;

        private void ChatPanel_Drop(object sender, DragEventArgs e)
        {
            ChatDropOverlay.Visibility = Visibility.Collapsed;
            if (_client == null || !_client.IsConnected) return;

            var gif = PastedGif.Find(e.Data);
            if (gif.Bytes != null || gif.Address != null)
            {
                _ = SendGifOrImageAsync(gif, null);
            }
            else if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
            {
                _ = SendDroppedFilesAsync(files);
            }
        }

        private async Task SendDroppedFilesAsync(string[] files)
        {
            foreach (var file in files) await SendMediaFileAsync(file);
        }

        private async Task SendMediaFileAsync(string filePath)
        {
            var client = _client;
            if (client == null || !client.IsConnected) return;

            try
            {
                var info = new FileInfo(filePath);
                if (!info.Exists) return;

                int maxMb = Math.Clamp(_config.MaxFileSizeMb, 100, 500);
                if (info.Length > maxMb * 1024L * 1024L)
                {
                    ShowError(T("error.fileTooLarge", maxMb));
                    return;
                }

                string ext = info.Extension.ToLowerInvariant();
                string[] imgExts = { ".png", ".jpg", ".jpeg", ".bmp", ".gif" };
                string[] vidExts = { ".mp4", ".webm", ".mkv" };

                byte[] bytes = await File.ReadAllBytesAsync(filePath);

                if (imgExts.Contains(ext))
                    await client.SendImageAsync(bytes, info.Name, TakeReply());
                else if (vidExts.Contains(ext))
                    await client.SendVideoAsync(bytes, info.Name, TakeReply());
                else
                    await client.SendFileAsync(info.Name, bytes, TakeReply());
            }
            catch (Exception ex)
            {
                ShowError(T("error.send", DescribeFileError(ex)));
            }
        }

        private void RenderChatMessage(ChatMessage msg, bool fromPin = false)
        {
            if (msg.IsSystem)
            {
                NotifyMemberChange(msg.Text);
                AddSystemText(msg.Text);
                return;
            }

            if (msg.SenderId != 0 && _chatMutedUsers.Contains(msg.SenderId)) return;

            if (MergeKnownMessage(msg)) return;

            bool isMine = msg.Mine
                ?? (_client != null && msg.SenderId == _client.ClientId && (!fromPin || msg.Sender == _client.Username));
            if (!isMine && !fromPin && !msg.FromHistory)
            {
                NotifyChatMessage(msg);
                CountUnread();
                SetTyping(msg.SenderId, false);
            }

            AddToChat(new ChatEntry
            {
                Message = msg,
                Time = msg.Timestamp,
                IsMine = isMine,
                FromPin = fromPin,
                PinKey = PinProtocol.TryGetBody(msg, out var type, out var body) ? PinProtocol.KeyOf(type, body) : null,
                Bytes = msg.Text.Length * 2L + (msg.ImageBytes?.Length ?? 0) + (msg.VideoBytes?.Length ?? 0)
                        + (msg.AudioBytes?.Length ?? 0) + (msg.FileBytes?.Length ?? 0)
            }, jumpToEnd: isMine && !fromPin && !msg.FromHistory);
        }

        private DockPanel BuildMessageRow(ChatEntry entry, bool live)
        {
            var msg = entry.Message!;
            bool isMine = entry.IsMine;
            bool fromPin = entry.FromPin;
            var bubbleStack = new StackPanel();
            string? copyText = null;

            var headerBlock = new TextBlock
            {
                Text = $"{(isMine ? T("user.you") : msg.Sender)} • {msg.Timestamp:HH:mm}",
                Foreground = Paint(isMine ? "Brush.AccentText" : "Brush.TextSecondary"),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 4)
            };
            _chatHeaders.Add((headerBlock, isMine, msg.Sender, msg.Timestamp));
            headerBlock.Tag = (Action)(() => _chatHeaders.RemoveAll(h => h.Header == headerBlock));
            bubbleStack.Children.Add(headerBlock);
            if (msg.ReplyTo != 0) bubbleStack.Children.Add(BuildQuote(msg));

            if (msg.Deleted)
            {
                var gone = new TextBlock { FontSize = 12, FontStyle = FontStyles.Italic, Opacity = 0.65 };
                gone.SetBinding(TextBlock.TextProperty, Localizer.BindingFor("chat.deleted"));
                bubbleStack.Children.Add(gone);
            }
            else if (msg.ImageBytes != null && CanDisplayImage(msg.ImageBytes))
            {
                if (ChatMediaHelper.IsGif(msg.ImageBytes))
                {
                    var gifControl = ChatMediaHelper.CreateAnimatedGifControl(msg.ImageBytes, out var animation);
                    AttachSaveContextMenu(gifControl, msg.ImageBytes, $"cindra_{msg.Timestamp:HHmmss}.gif", $"{T("filter.gif")}|*.gif");
                    gifControl.Cursor = Cursors.Hand;
                    gifControl.MouseLeftButtonDown += (_, _) =>
                    {
                        VidExpandedView.Visibility = Visibility.Collapsed;
                        LightboxVideoControls.Visibility = Visibility.Collapsed;
                        ImgExpandedView.Visibility = Visibility.Visible;
                        ImgExpandedView.Source = gifControl.Source;
                        AttachSaveContextMenu(ImgExpandedView, msg.ImageBytes, $"cindra_{msg.Timestamp:HHmmss}.gif", $"{T("filter.gif")}|*.gif");
                        ImageLightboxOverlay.Visibility = Visibility.Visible;
                        PlayLightboxGif(animation);
                    };
                    bubbleStack.Children.Add(gifControl);
                }
                else
                {
                    using var ms = new MemoryStream(msg.ImageBytes);
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.StreamSource = ms;
                    bmp.EndInit();
                    bmp.Freeze();

                    var imgControl = new Image { Source = bmp, MaxHeight = 200, MaxWidth = 260, Cursor = Cursors.Hand };
                    AttachSaveContextMenu(imgControl, msg.ImageBytes, $"cindra_{msg.Timestamp:HHmmss}.png", $"{T("filter.png")}|*.png|{T("filter.jpeg")}|*.jpg");
                    imgControl.MouseLeftButtonDown += (_, _) =>
                    {
                        VidExpandedView.Visibility = Visibility.Collapsed;
                        ImgExpandedView.Visibility = Visibility.Visible;
                        ImgExpandedView.Source = bmp;
                        AttachSaveContextMenu(ImgExpandedView, msg.ImageBytes, $"cindra_{msg.Timestamp:HHmmss}.png", $"{T("filter.png")}|*.png|{T("filter.jpeg")}|*.jpg");
                        ImageLightboxOverlay.Visibility = Visibility.Visible;
                    };
                    bubbleStack.Children.Add(imgControl);
                }
            }
            else if (msg.VideoBytes != null && TryWriteTempFile(msg.VideoBytes, ".mp4", out string tempVideoPath))
            {
                bool isPlaying = false;
                bool isDraggingSlider = false;
                bool previewLoaded = false;

                bool loadNow = isMine && !fromPin && live;
                var videoPlayer = new MediaElement
                {
                    Source = loadNow ? new Uri(tempVideoPath) : null,
                    LoadedBehavior = MediaState.Manual,
                    UnloadedBehavior = MediaState.Manual,
                    Width = 240,
                    Height = 135,
                    MaxHeight = 190,
                    MaxWidth = 260,
                    Stretch = Stretch.Uniform,
                    ScrubbingEnabled = true,
                    Volume = 0
                };
                _videoPlayers.Add(videoPlayer);

                var playMark = new TextBlock
                {
                    Text = "▶", Foreground = Brushes.White, FontSize = 30, IsHitTestVisible = false,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    Visibility = loadNow ? Visibility.Collapsed : Visibility.Visible
                };
                var videoArea = new Grid { Background = Paint("Brush.Field"), Cursor = loadNow ? null : Cursors.Hand };
                videoArea.Children.Add(videoPlayer);
                videoArea.Children.Add(playMark);
                videoArea.Tag = (Action)(() =>
                {
                    videoPlayer.Close();
                    _videoPlayers.Remove(videoPlayer);
                    ReleaseTempFile(tempVideoPath);
                });
                AttachSaveContextMenu(videoArea, msg.VideoBytes, $"cindra_{msg.Timestamp:HHmmss}.mp4", $"{T("filter.mp4")}|*.mp4|{T("filter.all")}|*.*");

                double userVolume = 1.0;
                double savedBeforeMute = 1.0;
                bool isVideoMuted = false;

                var btnSecBg = Paint("Brush.Hover");

                var btnPlayPause = new Button { Content = PlayGlyph, FontFamily = IconFont, Width = 24, Height = 24, Padding = new Thickness(0), Background = Paint("Brush.Accent"), Foreground = Brushes.White, FontSize = 10, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
                var btnStop = new Button { Content = StopGlyph, FontFamily = IconFont, Width = 24, Height = 24, Padding = new Thickness(0), Background = btnSecBg, Foreground = Brushes.White, FontSize = 10, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) };
                var timelineSlider = new Slider { Width = 62, Height = 18, Minimum = 0, Maximum = 1, Value = 0, IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
                var lblTime = new TextBlock { Text = "0:00", Foreground = new SolidColorBrush(Color.FromRgb(161, 161, 170)), FontSize = 10, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) };
                var btnMuteVid = new Button { Content = SoundGlyph, FontFamily = IconFont, Width = 24, Height = 24, Padding = new Thickness(0), Background = btnSecBg, Foreground = Brushes.White, FontSize = 10, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
                var volSlider = new Slider { Width = 44, Height = 18, Minimum = 0, Maximum = 1, Value = 1.0, IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) };
                var btnExpand = new Button { Content = "\uE740", FontFamily = IconFont, Width = 24, Height = 24, Padding = new Thickness(0), Background = btnSecBg, Foreground = Brushes.White, FontSize = 10, VerticalAlignment = VerticalAlignment.Center };

                btnMuteVid.Click += (_, _) =>
                {
                    if (!isVideoMuted && userVolume > 0.01)
                    {
                        savedBeforeMute = userVolume;
                        isVideoMuted = true;
                        volSlider.Value = 0;
                        btnMuteVid.Content = MutedGlyph;
                    }
                    else
                    {
                        isVideoMuted = false;
                        volSlider.Value = savedBeforeMute > 0.05 ? savedBeforeMute : 1.0;
                        btnMuteVid.Content = SoundGlyph;
                    }
                };

                volSlider.ValueChanged += (_, eArgs) =>
                {
                    userVolume = eArgs.NewValue;
                    isVideoMuted = userVolume <= 0.01;
                    btnMuteVid.Content = isVideoMuted ? MutedGlyph : SoundGlyph;
                    if (previewLoaded) videoPlayer.Volume = userVolume;
                };

                var progressTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
                progressTimer.Tick += (_, _) =>
                {
                    if (!isDraggingSlider && videoPlayer.NaturalDuration.HasTimeSpan)
                    {
                        timelineSlider.Maximum = videoPlayer.NaturalDuration.TimeSpan.TotalSeconds;
                        timelineSlider.Value = videoPlayer.Position.TotalSeconds;
                        lblTime.Text = $"{videoPlayer.Position:m\\:ss}";
                    }
                };

                videoPlayer.Loaded += (_, _) =>
                {
                    if (!previewLoaded && !isPlaying)
                        videoPlayer.Play();
                };

                videoPlayer.MediaOpened += async (_, _) =>
                {
                    if (videoPlayer.NaturalVideoWidth > 0 && videoPlayer.NaturalVideoHeight > 0)
                    {
                        double ratio = (double)videoPlayer.NaturalVideoHeight / videoPlayer.NaturalVideoWidth;
                        videoPlayer.Width = 240;
                        videoPlayer.Height = Math.Min(190, 240 * ratio);
                    }

                    if (videoPlayer.NaturalDuration.HasTimeSpan)
                        timelineSlider.Maximum = videoPlayer.NaturalDuration.TimeSpan.TotalSeconds;

                    if (!previewLoaded)
                    {
                        previewLoaded = true;
                        await Task.Delay(120);
                        if (!isPlaying)
                        {
                            videoPlayer.Pause();
                            videoPlayer.Position = TimeSpan.Zero;
                        }
                        videoPlayer.Volume = userVolume;
                    }
                };

                videoPlayer.MediaEnded += (_, _) =>
                {
                    videoPlayer.Stop();
                    videoPlayer.Position = TimeSpan.Zero;
                    isPlaying = false;
                    btnPlayPause.Content = PlayGlyph;
                    progressTimer.Stop();
                    timelineSlider.Value = 0;
                    lblTime.Text = "0:00";
                };

                btnPlayPause.Click += (_, _) =>
                {
                    if (isPlaying)
                    {
                        videoPlayer.Pause();
                        isPlaying = false;
                        btnPlayPause.Content = PlayGlyph;
                        progressTimer.Stop();
                    }
                    else
                    {
                        if (videoPlayer.Source == null)
                        {
                            videoPlayer.Source = new Uri(tempVideoPath);
                            playMark.Visibility = Visibility.Collapsed;
                            videoArea.Cursor = null;
                        }
                        videoPlayer.Volume = userVolume;
                        videoPlayer.Play();
                        isPlaying = true;
                        btnPlayPause.Content = PauseGlyph;
                        progressTimer.Start();
                    }
                };

                btnStop.Click += (_, _) =>
                {
                    videoPlayer.Stop();
                    videoPlayer.Position = TimeSpan.Zero;
                    isPlaying = false;
                    btnPlayPause.Content = PlayGlyph;
                    progressTimer.Stop();
                    timelineSlider.Value = 0;
                    lblTime.Text = "0:00";
                };

                timelineSlider.PreviewMouseLeftButtonDown += (_, _) => isDraggingSlider = true;
                timelineSlider.ValueChanged += (_, eArgs) =>
                {
                    if (isDraggingSlider || Mouse.LeftButton == MouseButtonState.Pressed)
                    {
                        videoPlayer.Position = TimeSpan.FromSeconds(eArgs.NewValue);
                        lblTime.Text = $"{videoPlayer.Position:m\\:ss}";
                    }
                };
                timelineSlider.PreviewMouseLeftButtonUp += (_, _) =>
                {
                    videoPlayer.Position = TimeSpan.FromSeconds(timelineSlider.Value);
                    lblTime.Text = $"{videoPlayer.Position:m\\:ss}";
                    isDraggingSlider = false;
                };

                btnExpand.Click += (_, _) =>
                {
                    videoPlayer.Pause();
                    isPlaying = false;
                    btnPlayPause.Content = PlayGlyph;
                    progressTimer.Stop();

                    OpenLightboxVideo(tempVideoPath, userVolume);
                };

                videoArea.MouseLeftButtonDown += (_, _) =>
                {
                    if (videoPlayer.Source == null) btnPlayPause.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                };

                videoPlayer.Unloaded += (_, _) => { progressTimer.Stop(); videoPlayer.Stop(); videoPlayer.Close(); };

                var controls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                controls.Children.Add(btnPlayPause);
                controls.Children.Add(btnStop);
                controls.Children.Add(timelineSlider);
                controls.Children.Add(lblTime);
                controls.Children.Add(btnMuteVid);
                controls.Children.Add(volSlider);
                controls.Children.Add(btnExpand);

                var controlsDock = new Border
                {
                    Background = Paint("Brush.Field"),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(6, 5, 6, 5),
                    Margin = new Thickness(0, 6, 0, 0),
                    Child = controls
                };

                bubbleStack.Children.Add(videoArea);
                bubbleStack.Children.Add(controlsDock);
            }
            else if (msg.AudioBytes != null)
            {
                if (!TryAddVoiceNote(bubbleStack, msg.AudioBytes, msg.Timestamp))
                    AddFileAttachment(bubbleStack, $"cindra_{msg.Timestamp:HHmmss}.wav", msg.AudioBytes);
            }
            else if (msg.ImageBytes != null)
            {
                AddFileAttachment(bubbleStack, $"cindra_{msg.Timestamp:HHmmss}.img", msg.ImageBytes);
            }
            else if (msg.VideoBytes != null)
            {
                AddFileAttachment(bubbleStack, $"cindra_{msg.Timestamp:HHmmss}.mp4", msg.VideoBytes);
            }
            else if (msg.FileBytes != null && !string.IsNullOrEmpty(msg.FileName))
            {
                AddFileAttachment(bubbleStack, msg.FileName, msg.FileBytes);
            }
            else
            {
                copyText = msg.Text;
                var bodyBlock = new TextBlock
                {
                    Foreground = Brushes.White,
                    FontSize = _currentChatFontSize,
                    TextWrapping = TextWrapping.Wrap
                };

                string? url = ChatMediaHelper.ExtractFirstUrl(msg.Text);
                if (url != null && Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
                {
                    int idx = msg.Text.IndexOf(url, StringComparison.Ordinal);
                    if (idx > 0) AddMessageText(bodyBlock.Inlines, msg.Text[..idx], _currentChatFontSize);

                    var link = new Hyperlink(new Run(url)) { NavigateUri = uri, Foreground = Paint("Brush.AccentText") };
                    link.RequestNavigate += (_, navArgs) => OpenLink(navArgs.Uri.AbsoluteUri);
                    bodyBlock.Inlines.Add(link);

                    if (idx + url.Length < msg.Text.Length)
                        AddMessageText(bodyBlock.Inlines, msg.Text[(idx + url.Length)..], _currentChatFontSize);
                }
                else
                {
                    AddMessageText(bodyBlock.Inlines, msg.Text, _currentChatFontSize);
                    if (IsLoneEmoji(msg.Text.Trim()))
                    {
                        bodyBlock.Uid = LoneEmojiMark;
                        ResizeChatText(bodyBlock);
                    }
                }

                _chatTextBlocks.Add(bodyBlock);
                bodyBlock.Tag = (Action)(() => _chatTextBlocks.Remove(bodyBlock));
                bubbleStack.Children.Add(bodyBlock);

                if (url != null && Uri.TryCreate(url, UriKind.Absolute, out Uri? target) && target.Scheme is "http" or "https")
                {
                    var slot = new Decorator();
                    bubbleStack.Children.Add(slot);
                    _ = LoadLinkPreviewCardAsync(target, slot);
                }
            }

            if (!msg.Deleted)
            {
                if (msg.Edited)
                {
                    var edited = new TextBlock { FontSize = 10, Opacity = 0.6, HorizontalAlignment = HorizontalAlignment.Right };
                    edited.SetBinding(TextBlock.TextProperty, Localizer.BindingFor("chat.edited"));
                    bubbleStack.Children.Add(edited);
                }

                var reactions = new WrapPanel { Tag = ReactionsTag };
                FillReactions(reactions, entry);
                bubbleStack.Children.Add(reactions);
            }

            var bubble = new Border
            {
                Background = Paint(isMine ? "Brush.AccentDeep" : "Brush.Raised"),
                CornerRadius = isMine ? new CornerRadius(14, 14, 4, 14) : new CornerRadius(14, 14, 14, 4),
                Padding = new Thickness(12, 8, 12, 9),
                Margin = new Thickness(isMine ? 20 : 6, 3, isMine ? 6 : 8, 3),
                HorizontalAlignment = isMine ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                Child = bubbleStack
            };
            if (!isMine && !msg.Deleted && MentionsMe(msg))
            {
                bubble.BorderBrush = Paint("Brush.AccentText");
                bubble.BorderThickness = new Thickness(1);
            }

            if (!msg.Deleted)
            {
                SetupPinning(bubble, bubbleStack, msg, entry.PinKey);
                if (copyText != null) AddCopyItem(bubble.ContextMenu!, copyText);
                AddMessageActions(bubble, bubbleStack, entry);
            }
            var row = MessageRow(bubble, msg, isMine);
            if (IsPinned(entry.PinKey)) MarkBubble(bubble);
            return row;
        }

        private static void AddCopyItem(ContextMenu menu, string text)
        {
            var item = new MenuItem();
            item.Click += (_, _) => TryCopy(text);
            menu.Opened += (_, _) => item.Header = T("chat.copy");
            menu.Items.Insert(0, item);
        }

        private void UpdateZoomLabel()
        {
            double multiplier = _currentChatFontSize / 13.0;
            BtnZoomReset.Content = $"{multiplier:0.0}x";
        }

        private void BtnFontIncrease_Click(object sender, RoutedEventArgs e)
        {
            _currentChatFontSize = Math.Min(26.0, _currentChatFontSize + 1.3);
            foreach (var tb in _chatTextBlocks) ResizeChatText(tb);
            UpdateZoomLabel();
            SaveCurrentConfig();
        }

        private void BtnFontDecrease_Click(object sender, RoutedEventArgs e)
        {
            _currentChatFontSize = Math.Max(9.1, _currentChatFontSize - 1.3);
            foreach (var tb in _chatTextBlocks) ResizeChatText(tb);
            UpdateZoomLabel();
            SaveCurrentConfig();
        }

        private void BtnZoomReset_Click(object sender, RoutedEventArgs e)
        {
            _currentChatFontSize = 13.0;
            foreach (var tb in _chatTextBlocks) ResizeChatText(tb);
            UpdateZoomLabel();
            SaveCurrentConfig();
        }
    }
}
