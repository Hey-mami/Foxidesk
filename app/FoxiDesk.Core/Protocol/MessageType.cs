namespace FoxiDesk.Core.Protocol;

/// <summary>Uygulama mesaj tipleri (docs/protocol.md §4).</summary>
internal enum MessageType : byte
{
    Hello = 0x01,
    Consent = 0x02,
    ScreenInfo = 0x10,
    Tiles = 0x11,
    Cursor = 0x12,
    Ack = 0x13,
    SelectMonitor = 0x14,
    Refresh = 0x15,
    InputKey = 0x20,
    InputMouse = 0x21,
    InputText = 0x22,
    ReleaseAll = 0x23,
    Clipboard = 0x30,
    Pong = 0x7D,
    Ping = 0x7E,
    Close = 0x7F,
}

/// <summary>Ayrıştırma veya protokol ihlali. Yakalayan taraf bağlantıyı kapatır.</summary>
internal sealed class ProtocolException(string message) : Exception(message);

internal static class ProtocolLimits
{
    public const int Version = 1;
    /// <summary>En büyük çerçeve uzunluğu (tip baytı dahil).</summary>
    public const int MaxFrameLength = 8 * 1024 * 1024;
    public const int MaxPayload = MaxFrameLength - 1;
    public const int MaxInputTextBytes = 4 * 1024;
    public const int MaxClipboardBytes = 1024 * 1024;
    /// <summary>JSON yüklerinin üst sınırı (HELLO, CONSENT, SCREEN_INFO, CLOSE, SELECT_MONITOR).</summary>
    public const int MaxJsonBytes = 64 * 1024;
    public const int MaxNameChars = 64;
    public const int MaxMonitors = 16;
    public const int MaxCapsEntries = 16;
    public const int MaxCursorSize = 256;
    public const int TileHeaderBytes = 12;
    public const int TilesHeaderBytes = 10;
    public const string CodecJpegTiles = "jpeg-tiles";
    public const string RoleViewer = "viewer";
    public const string RoleHost = "host";
}

/// <summary>Okunan bir çerçeve.</summary>
internal readonly record struct Frame(MessageType Type, byte[] Payload);
