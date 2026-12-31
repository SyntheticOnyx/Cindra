using Cindra.Core;
using Cindra.Media;
using Cindra.Network;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

namespace Cindra
{
    public partial class MainWindow
    {
        private const int SpeakingHoldMs = 350;
        private const int VoiceStateSendMs = 1000;
        private const int OverlayHoldMs = 1200;
        private SpeakerOverlay? _overlay;

        private readonly ConcurrentDictionary<byte, long> _heardAt = new();
        private readonly ConcurrentByteSet _micOffUsers = new();
        private long _voiceStateSentAt;
        private bool _voiceStateSent;

        private void NoteVoice(byte[] packet)
        {
            if (packet.Length <= AudioCodec.VoiceHeaderSize || (PacketType)packet[0] != PacketType.VoiceAdpcm) return;
            if ((packet[4] & AudioCodec.SilentFlag) == 0) _heardAt[packet[1]] = Environment.TickCount64;
        }

        private void NoteVoiceState(RoomClient client, byte[] packet)
        {
            if (packet.Length < 3 || packet[1] == client.ClientId) return;
            if (packet[2] != 0) _micOffUsers.Add(packet[1]);
            else _micOffUsers.Remove(packet[1]);
        }

        private void UpdateVoiceIndicators()
        {
            var client = _client;
            if (client == null || !client.IsConnected || LstMembers.ItemsSource is not IEnumerable<MemberItem> members)
            {
                HideOverlay();
                return;
            }

            long now = Environment.TickCount64;
            bool muted = _audioService.IsMicMuted;
            if (muted != _voiceStateSent || now - _voiceStateSentAt >= VoiceStateSendMs)
            {
                _voiceStateSent = muted;
                _voiceStateSentAt = now;
                client.SendVoiceState(muted);
            }

            foreach (var member in members)
            {
                bool micOn = member.Id == client.ClientId ? !muted : !_micOffUsers.Contains(member.Id);
                bool speaking = micOn && _heardAt.TryGetValue(member.Id, out var at) && now - at < SpeakingHoldMs;
                member.SetVoice(micOn, speaking);
            }

            UpdateOverlay(members, now);
        }

        private void UpdateOverlay(IEnumerable<MemberItem> members, long now)
        {
            if (ChkOverlay.IsChecked != true || AppInFocus)
            {
                HideOverlay();
                return;
            }

            var names = members
                .Where(m => m.MicOn && !m.IsMuted && _heardAt.TryGetValue(m.Id, out var at) && now - at < OverlayHoldMs)
                .Select(m => m.Name)
                .ToList();
            if (names.Count > 0) _overlay ??= new SpeakerOverlay();
            _overlay?.Update(names);
        }

        private void HideOverlay() => _overlay?.Update(Array.Empty<string>());

        private void ResetVoiceIndicators()
        {
            _heardAt.Clear();
            _micOffUsers.Clear();
            _voiceStateSentAt = 0;
            HideOverlay();
        }
    }
}
