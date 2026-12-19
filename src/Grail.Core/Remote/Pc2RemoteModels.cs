using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace Grail.Core.Remote;

/// <summary>
/// AES-256-GCM encryption/decryption for in-memory PC2 screen frames.
/// Compatible 1:1 with browser Web Crypto API (crypto.subtle) using the shared dashboard client key
/// so the backend only ever relays opaque ciphertext in RAM and never sees cleartext pixels.
/// </summary>
public static class Pc2ScreenCrypto
{
    public const string CipherAlgorithm = "AES-256-GCM";
    public const int NonceSizeBytes = 12;
    public const int TagSizeBytes = 16;
    private const string KeyDomainPrefix = "grail-pc2-screen-v1:";

    public static byte[] DeriveScreenKey(string clientApiKey)
    {
        if (string.IsNullOrWhiteSpace(clientApiKey))
        {
            throw new ArgumentException("Client API key is required to derive screen encryption key.", nameof(clientApiKey));
        }

        return SHA256.HashData(Encoding.UTF8.GetBytes(KeyDomainPrefix + clientApiKey.Trim()));
    }

    public static byte[] BuildAssociatedData(
        string deviceId,
        long frameSeq,
        DateTimeOffset capturedUtc,
        string contentType,
        int width,
        int height)
    {
        string canonical = string.Join(
            "|",
            deviceId.Trim(),
            frameSeq.ToString(CultureInfo.InvariantCulture),
            capturedUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            contentType.Trim().ToLowerInvariant(),
            width.ToString(CultureInfo.InvariantCulture),
            height.ToString(CultureInfo.InvariantCulture));
        return Encoding.UTF8.GetBytes(canonical);
    }

    public static (string NonceBase64, string CiphertextBase64, string TagBase64) EncryptFrame(
        byte[] plaintextBytes,
        string clientApiKey,
        string deviceId,
        long frameSeq,
        DateTimeOffset capturedUtc,
        string contentType,
        int width,
        int height)
    {
        ArgumentNullException.ThrowIfNull(plaintextBytes);
        if (plaintextBytes.Length == 0)
        {
            throw new ArgumentException("Frame payload cannot be empty.", nameof(plaintextBytes));
        }

        byte[] key = DeriveScreenKey(clientApiKey);
        byte[] nonce = RandomNumberGenerator.GetBytes(NonceSizeBytes);
        byte[] ciphertext = new byte[plaintextBytes.Length];
        byte[] tag = new byte[TagSizeBytes];
        byte[] aad = BuildAssociatedData(deviceId, frameSeq, capturedUtc, contentType, width, height);

        try
        {
            using var aes = new AesGcm(key, TagSizeBytes);
            aes.Encrypt(nonce, plaintextBytes, ciphertext, tag, aad);
            return (
                Convert.ToBase64String(nonce),
                Convert.ToBase64String(ciphertext),
                Convert.ToBase64String(tag));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    public static byte[] DecryptFrame(
        string nonceBase64,
        string ciphertextBase64,
        string tagBase64,
        string clientApiKey,
        string deviceId,
        long frameSeq,
        DateTimeOffset capturedUtc,
        string contentType,
        int width,
        int height)
    {
        byte[] key = DeriveScreenKey(clientApiKey);
        byte[] nonce = Convert.FromBase64String(nonceBase64);
        byte[] ciphertext = Convert.FromBase64String(ciphertextBase64);
        byte[] tag = Convert.FromBase64String(tagBase64);
        byte[] plaintext = new byte[ciphertext.Length];
        byte[] aad = BuildAssociatedData(deviceId, frameSeq, capturedUtc, contentType, width, height);

        try
        {
            using var aes = new AesGcm(key, TagSizeBytes);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, aad);
            return plaintext;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }
}

public sealed record Pc2ScreenFrameUploadPayload(
    [property: JsonPropertyName("device_id")] string DeviceId,
    [property: JsonPropertyName("frame_seq")] long FrameSeq,
    [property: JsonPropertyName("captured_utc")] DateTimeOffset CapturedUtc,
    [property: JsonPropertyName("privacy_paused")] bool PrivacyPaused,
    [property: JsonPropertyName("privacy_reason")] string? PrivacyReason,
    [property: JsonPropertyName("active_window_title")] string? ActiveWindowTitle,
    [property: JsonPropertyName("content_type")] string ContentType,
    [property: JsonPropertyName("width")] int Width,
    [property: JsonPropertyName("height")] int Height,
    [property: JsonPropertyName("frame_sha256_prefix")] string? FrameSha256Prefix,
    [property: JsonPropertyName("algorithm")] string Algorithm,
    [property: JsonPropertyName("nonce_base64")] string? NonceBase64,
    [property: JsonPropertyName("ciphertext_base64")] string? CiphertextBase64,
    [property: JsonPropertyName("tag_base64")] string? TagBase64);

public sealed record Pc2TelemetryPayload(
    [property: JsonPropertyName("device_id")] string DeviceId,
    [property: JsonPropertyName("observer_enabled")] bool ObserverEnabled,
    [property: JsonPropertyName("observer_last_check_utc")] DateTimeOffset? ObserverLastCheckUtc,
    [property: JsonPropertyName("observer_alerts_count")] int ObserverAlertsCount,
    [property: JsonPropertyName("observer_summary")] string ObserverSummary,
    [property: JsonPropertyName("perception_enabled")] bool PerceptionEnabled,
    [property: JsonPropertyName("perception_reminders_count")] int PerceptionRemindersCount,
    [property: JsonPropertyName("perception_summary")] string PerceptionSummary,
    [property: JsonPropertyName("eyes_state")] string EyesState,
    [property: JsonPropertyName("eyes_privacy_reason")] string? EyesPrivacyReason,
    [property: JsonPropertyName("screen_projection_enabled")] bool ScreenProjectionEnabled,
    [property: JsonPropertyName("screen_projection_active")] bool ScreenProjectionActive,
    [property: JsonPropertyName("kill_switch_engaged")] bool KillSwitchEngaged,
    [property: JsonPropertyName("tailscale_installed")] bool TailscaleInstalled,
    [property: JsonPropertyName("tailscale_connected")] bool TailscaleConnected,
    [property: JsonPropertyName("tailscale_state")] string TailscaleState,
    [property: JsonPropertyName("tailscale_summary")] string TailscaleSummary,
    [property: JsonPropertyName("updated_utc")] DateTimeOffset UpdatedUtc,
    [property: JsonPropertyName("rustdesk_installed")] bool RustDeskInstalled = false,
    [property: JsonPropertyName("rustdesk_running")] bool RustDeskRunning = false,
    [property: JsonPropertyName("rustdesk_state")] string? RustDeskState = null,
    [property: JsonPropertyName("rustdesk_id")] string? RustDeskId = null,
    [property: JsonPropertyName("rustdesk_server_mode")] string? RustDeskServerMode = null,
    [property: JsonPropertyName("rustdesk_summary")] string? RustDeskSummary = null,
    [property: JsonPropertyName("remote_route_active")] string? RemoteRouteActive = null,
    [property: JsonPropertyName("tailscale_direct_active")] bool TailscaleDirectActive = false,
    [property: JsonPropertyName("tailscale_direct_url")] string? TailscaleDirectUrl = null,
    [property: JsonPropertyName("tailscale_dns_name")] string? TailscaleDnsName = null,
    [property: JsonPropertyName("camera_running")] bool CameraRunning = false,
    [property: JsonPropertyName("camera_summary")] string? CameraSummary = null);

public sealed record Pc2RemoteChatReply(
    bool IsSuccess,
    string ReplyText,
    string? ModelUsed,
    string? ErrorCode = null,
    int ToolsExecutedCount = 0);

public enum Pc2ScreenProjectionState
{
    Off,
    StandbyWaitingViewer,
    Streaming,
    PausedPrivacy,
    BlockedKillSwitch,
    Error
}

public sealed record Pc2ScreenProjectionStatus(
    bool Enabled,
    Pc2ScreenProjectionState State,
    string Message,
    long FramesSent = 0,
    DateTimeOffset? LastFrameUtc = null,
    string? PrivacyReason = null)
{
    public static Pc2ScreenProjectionStatus Off { get; } = new(
        Enabled: false,
        State: Pc2ScreenProjectionState.Off,
        Message: "Proiezione schermo spenta (opt-in, nessuno screenshot salvato su disco).");
}
