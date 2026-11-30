// ─────────────────────────────────────────────────────────────────────────────
// SÖZLEŞME (genel API). FoxiDesk.App bu tiplere göre yazılır.
// Gövdeler "Core" ajanı tarafından doldurulacak; imzalar değiştirilmeden önce
// App tarafı da güncellenmeli. Bkz. docs/core-api.md
// ─────────────────────────────────────────────────────────────────────────────
using FoxiDesk.Core.Identity;
using FoxiDesk.Core.Platform;

namespace FoxiDesk.Core.Net;

/// <param name="PinSpkiSha256Hex">Relay SPKI SHA-256, küçük harf hex (64 karakter).</param>
public sealed record RelayEndpoint(string Host, int Port, string PinSpkiSha256Hex);

public enum HostAgentStatus { Connecting, Online, Reconnecting, InSession, Stopped }

public sealed record SessionInfo(
    string SessionId,
    string PeerName,
    string PeerFingerprintHex,
    string SecurityCode,
    Permissions Permissions,
    DateTimeOffset StartedAt);

public sealed class HostKeyChangedException(string targetId, string expectedHex, string actualHex)
    : Exception($"{targetId} kimliği değişti. Beklenen {expectedHex}, gelen {actualHex}.")
{
    public string TargetId { get; } = targetId;
    public string ExpectedHex { get; } = expectedHex;
    public string ActualHex { get; } = actualHex;
}

public sealed class RelayException(string code, string message) : Exception(message)
{
    /// <summary>docs/protocol.md'deki hata kodu (offline, rate_limited, timeout, ...) veya "pin", "io".</summary>
    public string Code { get; } = code;
}

public enum KnownHostResult { Unknown, Match, Mismatch }

/// <summary>TOFU: hedef ID → SPKI SHA-256 eşlemesi.</summary>
public interface IKnownHosts
{
    KnownHostResult Check(string targetId, byte[] spkiSha256, out byte[]? expected);
    void Trust(string targetId, byte[] spkiSha256);
}

public sealed record AuditEvent(
    DateTimeOffset Time,
    string Event,          // request | accept | reject | start | end | error
    string? PeerName,
    string? PeerFingerprintHex,
    Permissions? Permissions,
    TimeSpan? Duration,
    string? Detail);

public interface IAuditLog
{
    void Write(AuditEvent e);
}
