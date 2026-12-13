using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MusicTool.Server.Security;

/// <summary>What is inside an activation QR (readable by anyone, so nothing secret is put in it).</summary>
public sealed record ActivationPayload(string SiteCode, long ExpiresUnix, string Nonce, string CreatedBy)
{
    public DateTimeOffset Expires => DateTimeOffset.FromUnixTimeSeconds(ExpiresUnix);
    /// <summary>The only part of the code that may be written to op_log (links "QR made" with "QR used").</summary>
    public string NonceForLog => Nonce[..8];
}

public enum ActivationFailure { None, Malformed, BadSignature, BadContent, Expired }

public sealed record ActivationCheck(ActivationFailure Failure, ActivationPayload? Payload)
{
    public bool Ok => Failure == ActivationFailure.None;
}

/// <summary>
/// Signed activation code for the device QR (SPEC_server.md §5-2, §5-3):
///   code = Base64URL(JSON {s, e, n, c}) + "." + Base64URL(HMAC-SHA256(key, first part))
/// Why a signed code instead of a table (S12): nothing to store or clean up. "Used once" is kept by
/// devices.activation_nonce (UNIQUE) when the code is used — this class only checks "real" and "not expired".
/// The API answers "bad code" for every failure; the reason here is for op_log only.
/// </summary>
public sealed partial class ActivationCode
{
    public const string KeySetting = "MusicTool__Security__QrSigningKey";
    public const int MinKeyBytes = 32, NonceBytes = 16, MaxCodeLength = 1024;
    private readonly byte[] _key;

    public ActivationCode(byte[] key)
    {
        if (key is null || key.Length < MinKeyBytes)
            throw new InvalidOperationException($"{KeySetting} must be at least {MinKeyBytes} random bytes.");
        _key = (byte[])key.Clone();
    }

    /// <summary>
    /// The key comes from the environment variable as Base64 (e.g. 48 random bytes). Missing or short → the server
    /// does not start (SPEC_server.md §9). The value is never written to a log or an error message.
    /// </summary>
    public static ActivationCode FromSetting(string? base64Key)
    {
        byte[] key;
        try { key = Convert.FromBase64String(base64Key ?? ""); }
        catch (FormatException) { throw new InvalidOperationException($"{KeySetting} must be Base64 text (at least {MinKeyBytes} random bytes)."); }
        return new ActivationCode(key);
    }

    /// <summary>Makes a new code for a place. validFor = ActivationCodeHours (24 h by default).</summary>
    public (string Code, ActivationPayload Payload) Create(string siteCode, string createdBy, DateTimeOffset now, TimeSpan validFor)
    {
        if (!SiteRx().IsMatch(siteCode ?? "")) throw new ArgumentException("bad site_code", nameof(siteCode));
        if (string.IsNullOrWhiteSpace(createdBy)) throw new ArgumentException("who made the QR is needed", nameof(createdBy));
        if (validFor <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(validFor));

        var p = new ActivationPayload(siteCode!, now.Add(validFor).ToUnixTimeSeconds(),
            Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(NonceBytes)),   // 128 bits → 22 characters
            createdBy.Length > 120 ? createdBy[..120] : createdBy);
        var json = JsonSerializer.SerializeToUtf8Bytes(new Wire { s = p.SiteCode, e = p.ExpiresUnix, n = p.Nonce, c = p.CreatedBy });
        var body = Base64Url.EncodeToString(json);
        return (body + "." + Base64Url.EncodeToString(Sign(body)), p);
    }

    /// <summary>Checks a code read from a QR. Expired = the expiry time is now or earlier.</summary>
    public ActivationCheck Verify(string? code, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(code) || code.Length > MaxCodeLength) return Fail(ActivationFailure.Malformed);
        var dot = code.IndexOf('.');
        if (dot <= 0 || dot != code.LastIndexOf('.') || dot == code.Length - 1) return Fail(ActivationFailure.Malformed);
        var body = code[..dot];

        // compare the signature as TEXT (not decoded bytes): the last Base64 character has unused bits, and a decoder
        // may ignore them — then two different codes would pass. Constant-time, so timing tells nothing.
        var want = Encoding.ASCII.GetBytes(Base64Url.EncodeToString(Sign(body)));
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(code[(dot + 1)..]), want)) return Fail(ActivationFailure.BadSignature);

        // the signature is right → the content was made by this server; still check its shape
        Wire? w;
        try { w = JsonSerializer.Deserialize<Wire>(Base64Url.DecodeFromChars(body.AsSpan())); }
        catch (Exception e) when (e is FormatException or JsonException) { return Fail(ActivationFailure.BadContent); }
        if (w is null || !SiteRx().IsMatch(w.s ?? "") || !NonceRx().IsMatch(w.n ?? "") || string.IsNullOrWhiteSpace(w.c) || w.e <= 0)
            return Fail(ActivationFailure.BadContent);

        var p = new ActivationPayload(w.s!, w.e, w.n!, w.c!);
        if (p.ExpiresUnix <= now.ToUnixTimeSeconds()) return new ActivationCheck(ActivationFailure.Expired, p);
        return new ActivationCheck(ActivationFailure.None, p);
    }

    private byte[] Sign(string body) => HMACSHA256.HashData(_key, Encoding.ASCII.GetBytes(body));
    private static ActivationCheck Fail(ActivationFailure f) => new(f, null);

    // short JSON keys keep the QR small (fewer modules → easier to read from a phone screen)
#pragma warning disable IDE1006
    private sealed class Wire { public string? s { get; set; } public long e { get; set; } public string? n { get; set; } public string? c { get; set; } }
#pragma warning restore IDE1006

    [GeneratedRegex("^[A-Za-z0-9-]{3,20}$")] private static partial Regex SiteRx();
    [GeneratedRegex("^[A-Za-z0-9_-]{22}$")] private static partial Regex NonceRx();
}
