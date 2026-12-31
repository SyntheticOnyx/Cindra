using System;
using System.Collections.Generic;

namespace Cindra.Core
{
    public static class ScreenPacket
    {
        public const int HeaderSize = 22;
        public const int MaxPayload = 1170;
        public const int StripHeight = 64;
        public const int GroupSize = 4;
        public const int MaxDataChunks = 200;
        public const int MaxStripBytes = MaxDataChunks * MaxPayload;
        public const int MaxDimension = 4096;

        public static int StripCount(int height) => (height + StripHeight - 1) / StripHeight;

        public static int ParityCount(int dataChunks) => (dataChunks + GroupSize - 1) / GroupSize;

        public static int PayloadLength(int stripLength, int dataChunks, int chunk)
        {
            int index = chunk < dataChunks ? chunk : (chunk - dataChunks) * GroupSize;
            return Math.Min(MaxPayload, stripLength - index * MaxPayload);
        }

        public static void Packetize(List<byte[]> output, byte senderId, ushort frameId,
            int width, int height, int strip, byte[] jpeg, int length)
        {
            int dataChunks = (length + MaxPayload - 1) / MaxPayload;
            int total = dataChunks + ParityCount(dataChunks);
            var parity = new byte[total - dataChunks][];

            for (int chunk = 0; chunk < total; chunk++)
            {
                int payload = PayloadLength(length, dataChunks, chunk);
                var packet = new byte[HeaderSize + payload];
                packet[0] = (byte)PacketType.ScreenSlice;
                packet[1] = senderId;
                BitConverter.GetBytes(frameId).CopyTo(packet, 4);
                BitConverter.GetBytes((ushort)width).CopyTo(packet, 10);
                BitConverter.GetBytes((ushort)height).CopyTo(packet, 12);
                packet[14] = (byte)strip;
                packet[15] = (byte)chunk;
                packet[16] = (byte)dataChunks;
                BitConverter.GetBytes(length).CopyTo(packet, 18);

                if (chunk < dataChunks)
                {
                    Buffer.BlockCopy(jpeg, chunk * MaxPayload, packet, HeaderSize, payload);

                    int group = chunk / GroupSize;
                    parity[group] ??= new byte[PayloadLength(length, dataChunks, dataChunks + group)];
                    Xor(parity[group], 0, packet, HeaderSize, payload);
                }
                else
                {
                    Buffer.BlockCopy(parity[chunk - dataChunks], 0, packet, HeaderSize, payload);
                }

                output.Add(packet);
            }
        }

        public static void Stamp(byte[] packet, ushort sequence, int timestampMs)
        {
            BitConverter.GetBytes(sequence).CopyTo(packet, 2);
            BitConverter.GetBytes(timestampMs).CopyTo(packet, 6);
        }

        public static void Xor(byte[] target, int targetOffset, byte[] source, int sourceOffset, int count)
        {
            for (int i = 0; i < count; i++)
                target[targetOffset + i] ^= source[sourceOffset + i];
        }
    }
}
