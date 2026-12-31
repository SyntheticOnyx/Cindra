using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using static Cindra.Core.Localizer;

namespace Cindra
{
    public partial class MainWindow
    {
        private const int TypingSendMs = 2500;
        private const int TypingExpiryMs = 5000;

        private readonly List<(byte Id, long Until)> _typing = new();
        private DispatcherTimer? _typingTimer;
        private long _typingSentAt;
        private bool _typingSent;

        private void TxtMessage_TextChanged(object sender, TextChangedEventArgs e)
        {
            var client = _client;
            if (client == null || !client.IsConnected) return;

            if (string.IsNullOrWhiteSpace(TxtMessage.Text))
            {
                if (_typingSent) client.SendTyping(false);
                _typingSent = false;
                SetTyping(client.ClientId, false);
                return;
            }

            SetTyping(client.ClientId, true);

            long now = Environment.TickCount64;
            if (_typingSent && now - _typingSentAt < TypingSendMs) return;
            _typingSent = true;
            _typingSentAt = now;
            client.SendTyping(true);
        }

        private void SetTyping(byte id, bool typing)
        {
            int index = _typing.FindIndex(t => t.Id == id);
            if (!typing)
            {
                if (index >= 0) _typing.RemoveAt(index);
            }
            else
            {
                var entry = (id, Environment.TickCount64 + TypingExpiryMs);
                if (index >= 0) _typing[index] = entry;
                else _typing.Add(entry);
            }
            UpdateTypingText();
        }

        private void UpdateTypingText()
        {
            var client = _client;
            long now = Environment.TickCount64;
            _typing.RemoveAll(t => t.Until <= now || client == null || !client.ConnectedUsers.ContainsKey(t.Id));

            var names = client == null
                ? new List<string>()
                : _typing.Where(t => !_chatMutedUsers.Contains(t.Id))
                    .Select(t => client.ConnectedUsers.TryGetValue(t.Id, out var name) ? name : null)
                    .OfType<string>().ToList();

            string text = names.Count switch
            {
                0 => "",
                1 => T("typing.one", names[0]),
                2 => T("typing.two", names[0], names[1]),
                3 => T("typing.oneMore", names[0], names[1]),
                _ => T("typing.many", names[0], names[1], names.Count - 2)
            };
            LblTyping.Text = text;
            LblTyping.ToolTip = text.Length > 0 ? text : null;

            if (_typing.Count == 0)
            {
                _typingTimer?.Stop();
                return;
            }

            if (_typingTimer == null)
            {
                _typingTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
                _typingTimer.Tick += (_, _) => UpdateTypingText();
            }
            _typingTimer.Start();
        }

        private void ResetTyping()
        {
            _typing.Clear();
            _typingSent = false;
            UpdateTypingText();
        }
    }
}
