using System;
using System.Collections.Generic;

namespace Cindra.Core
{
    public static class VideoPacket
    {
        public const int HeaderSize = 28;
        public const int MaxPayload = 1164;
        public const int ChunksPerGroup = 8;
        public const int MaxDataChunks = 1500;

        public static int GroupCount(int dataChunks) => (dataChunks + ChunksPerGroup - 1) / ChunksPerGroup;

        public static int PayloadLength(int frameLength, int dataChunks, int chunk)
        {
            int index = chunk < dataChunks ? chunk : chunk - dataChunks;
            return Math.Min(MaxPayload, frameLength - index * MaxPayload);
        }

        public static List<byte[]> Packetize(byte senderId, ushort frameId, int width, int height, bool keyFrame, byte[] data,
                                             int captureTime)
        {
            int dataChunks = (data.Length + MaxPayload - 1) / MaxPayload;
            if (dataChunks <= 0 || dataChunks > MaxDataChunks) return new List<byte[]>();

            int groups = GroupCount(dataChunks);
            var packets = new List<byte[]>(dataChunks + groups);
            var parity = new byte[groups][];

            for (int chunk = 0; chunk < dataChunks + groups; chunk++)
            {
                int payload = PayloadLength(data.Length, dataChunks, chunk);
                var packet = new byte[HeaderSize + payload];
                packet[0] = (byte)PacketType.ScreenVideo;
                packet[1] = senderId;
                BitConverter.GetBytes(frameId).CopyTo(packet, 4);
                BitConverter.GetBytes((ushort)width).CopyTo(packet, 10);
                BitConverter.GetBytes((ushort)height).CopyTo(packet, 12);
                packet[14] = keyFrame ? (byte)1 : (byte)0;
                BitConverter.GetBytes((ushort)chunk).CopyTo(packet, 16);
                BitConverter.GetBytes((ushort)dataChunks).CopyTo(packet, 18);
                BitConverter.GetBytes(data.Length).CopyTo(packet, 20);
                BitConverter.GetBytes(captureTime).CopyTo(packet, 24);

                if (chunk < dataChunks)
                {
                    Buffer.BlockCopy(data, chunk * MaxPayload, packet, HeaderSize, payload);

                    int group = chunk % groups;
                    parity[group] ??= new byte[PayloadLength(data.Length, dataChunks, dataChunks + group)];
                    ScreenPacket.Xor(parity[group], 0, packet, HeaderSize, payload);
                }
                else
                {
                    Buffer.BlockCopy(parity[chunk - dataChunks], 0, packet, HeaderSize, payload);
                }

                packets.Add(packet);
            }
            return packets;
        }
    }
}
