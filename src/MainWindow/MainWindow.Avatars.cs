using Microsoft.Win32;
using Cindra.Core;
using Cindra.Media;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using static Cindra.Core.Localizer;

namespace Cindra
{
    public partial class MainWindow
    {
        private const double ChatAvatarSize = 30;

        private byte[]? _myAvatarPng;
        private ImageSource? _myAvatar;
        private readonly Dictionary<byte, ImageSource> _peerAvatars = new();
        private readonly List<(Ellipse Picture, byte Id, string Name, bool IsMine)> _chatAvatars = new();

        private static ImageBrush PictureBrush(ImageSource image) => new(image) { Stretch = Stretch.UniformToFill };

        private void LoadMyAvatar()
        {
            try
            {
                if (File.Exists(AppConfig.AvatarPath))
                {
                    byte[] png = File.ReadAllBytes(AppConfig.AvatarPath);
                    if (AvatarImages.Decode(png) is { } image) (_myAvatarPng, _myAvatar) = (png, image);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning($"[MainWindow] Avatar not loaded: {ex.Message}");
            }
            ShowMyAvatar();
        }

        private void ShowMyAvatar()
        {
            ImgMyAvatar.Fill = PictureBrush(_myAvatar ?? AvatarImages.Default(BinaryProtocol.SanitizeName(TxtUsername.Text)));
            ImgLobbyAvatar.Fill = ImgMyAvatar.Fill;
            BtnRemoveAvatar.IsEnabled = _myAvatar != null;
        }

        private void BtnChooseAvatar_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog { Filter = $"{T("filter.images")}|*.png;*.jpg;*.jpeg;*.bmp;*.gif" };
            if (dlg.ShowDialog() == true) UseAvatarFile(dlg.FileName);
        }

        private void UseAvatarFile(string path)
        {
            try
            {
                byte[] png = AvatarImages.FromFile(path);
                var image = AvatarImages.Decode(png) ?? throw new InvalidDataException("unsupported image");
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(AppConfig.AvatarPath)!);
                File.WriteAllBytes(AppConfig.AvatarPath, png);
                ApplyMyAvatar(png, image);
            }
            catch (Exception ex)
            {
                ShowError(T("error.avatar", DescribeFileError(ex)));
            }
        }

        private void BtnRemoveAvatar_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                File.Delete(AppConfig.AvatarPath);
                ApplyMyAvatar(null, null);
            }
            catch (Exception ex)
            {
                ShowError(T("error.avatar", DescribeFileError(ex)));
            }
        }

        private void ApplyMyAvatar(byte[]? png, ImageSource? image)
        {
            (_myAvatarPng, _myAvatar) = (png, image);
            ShowMyAvatar();
            RefreshAvatars();
            if (_client != null) _ = _client.SetAvatarAsync(png);
        }

        private void SetPeerAvatar(byte id, byte[]? png)
        {
            if (png != null && AvatarImages.Decode(png) is { } image) _peerAvatars[id] = image;
            else _peerAvatars.Remove(id);
            RefreshAvatars();
        }

        private void ForgetAbsentAvatars(IEnumerable<byte> presentIds)
        {
            foreach (var id in _peerAvatars.Keys.Except(presentIds).ToList())
                _peerAvatars.Remove(id);
            RefreshAvatars();
        }

        private readonly Dictionary<(byte, string), ImageSource> _knownPictures = new();

        private bool IsInRoom(byte id, string name) =>
            _client != null && _client.ConnectedUsers.TryGetValue(id, out var current) && current == name;

        private ImageSource PictureOf(byte id, string name, bool isMine)
        {
            if (isMine) return _myAvatar ?? AvatarImages.Default(name);
            if (!IsInRoom(id, name))
                return _knownPictures.TryGetValue((id, name), out var known) ? known : AvatarImages.Default(name);

            var current = _peerAvatars.TryGetValue(id, out var picture) ? picture : AvatarImages.Default(name);
            _knownPictures[(id, name)] = current;
            return current;
        }

        private void RefreshAvatars()
        {
            foreach (var (picture, id, name, isMine) in _chatAvatars)
                if (isMine || IsInRoom(id, name))
                    picture.Fill = PictureBrush(PictureOf(id, name, isMine));
        }

        private DockPanel MessageRow(Border bubble, ChatMessage msg, bool isMine)
        {
            var picture = new Ellipse
            {
                Width = ChatAvatarSize,
                Height = ChatAvatarSize,
                Fill = PictureBrush(PictureOf(msg.SenderId, msg.Sender, isMine)),
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 4, 0, 0),
                ToolTip = msg.Sender
            };
            _chatAvatars.Add((picture, msg.SenderId, msg.Sender, isMine));
            picture.Tag = (Action)(() => _chatAvatars.RemoveAll(a => a.Picture == picture));
            DockPanel.SetDock(picture, isMine ? Dock.Right : Dock.Left);

            var row = new DockPanel();
            row.Children.Add(picture);
            row.Children.Add(bubble);
            return row;
        }
    }
}
