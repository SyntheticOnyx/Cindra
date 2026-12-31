namespace Cindra.Core
{
    public enum PacketType : byte
    {
        AuthRequest = 0x01,
        AuthSuccess = 0x02,
        AuthFailure = 0x03,
        TextMessage = 0x04,
        ImageMessage = 0x05,
        SystemNotice = 0x06,
        UserListUpdate = 0x07,
        KickUser = 0x08,
        BanUser = 0x09,
        VideoMessage = 0x0A,
        FileMessage = 0x0B,
        AudioMessage = 0x0C,
        PinMessage = 0x0D,
        UnpinMessage = 0x0E,
        Avatar = 0x0F,

        UdpRegister = 0x10,
        ScreenStop = 0x14,
        ScreenSlice = 0x15,
        StreamFeedback = 0x16,
        ScreenVideo = 0x17,
        ScreenResend = 0x18,
        Typing = 0x19,
        VoiceState = 0x1A,

        Chunk = 0x1B,
        UploadDone = 0x1C,
        Heartbeat = 0x1D,
        Goodbye = 0x1E,
        Ping = 0x1F,
        Pong = 0x20,
        LinkStats = 0x21,
        StreamHide = 0x22,

        PostMessage = 0x23,
        Posted = 0x24,
        EditMessage = 0x25,
        DeleteMessage = 0x26,
        ReactMessage = 0x27,
        MessageEdited = 0x28,
        MessageDeleted = 0x29,
        MessageReactions = 0x2A,

        VoiceAdpcm = 0x2B,
        StreamAdpcm = 0x2C,

        Hello = 0x30,
        Sealed = 0x31
    }
}
