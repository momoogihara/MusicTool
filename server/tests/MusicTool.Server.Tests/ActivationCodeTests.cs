using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using MusicTool.Server.Security;
using Xunit;

namespace MusicTool.Server.Tests;

/// <summary>SPEC_server.md §5-2 / §5-3 and §12: real codes pass; changed, expired or other-key codes are refused.</summary>
public class ActivationCodeTests
{
    private static readonly DateTimeOffset Now = new(2027, 1, 15, 10, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Day = TimeSpan.FromHours(24);
    private static ActivationCode NewSigner() => new(RandomNumberGenerator.GetBytes(48));

    [Fact]
    public void A_new_code_is_accepted_and_carries_place_expiry_and_who_made_it()
    {
        var signer = NewSigner();
        var (code, made) = signer.Create("SCH-DL-001", "rahul@casio.example", Now, Day);
        var r = signer.Verify(code, Now.AddHours(23));
        Assert.True(r.Ok);
        Assert.Equal(made, r.Payload);
        Assert.Equal("SCH-DL-001", r.Payload!.SiteCode);
        Assert.Equal(Now.Add(Day), r.Payload.Expires);
        Assert.Equal("rahul@casio.example", r.Payload.CreatedBy);
        Assert.Matches("^[A-Za-z0-9_-]{22}$", r.Payload.Nonce);   // 128-bit random → 22 Base64URL characters
        Assert.Equal(8, r.Payload.NonceForLog.Length);
    }

    [Fact]
    public void Every_code_has_a_different_nonce()
    {
        var signer = NewSigner();
        var nonces = Enumerable.Range(0, 200).Select(_ => signer.Create("SCH-DL-001", "s", Now, Day).Payload.Nonce).ToHashSet();
        Assert.Equal(200, nonces.Count);
    }

    [Theory]
    [InlineData(24 * 60 - 1, ActivationFailure.None)]   // 1 minute before the end
    [InlineData(24 * 60, ActivationFailure.Expired)]    // exactly at the end
    [InlineData(24 * 60 + 1, ActivationFailure.Expired)]
    public void After_24_hours_the_code_is_expired(int minutesLater, ActivationFailure want)
    {
        var signer = NewSigner();
        var (code, _) = signer.Create("SCH-DL-001", "s", Now, Day);
        Assert.Equal(want, signer.Verify(code, Now.AddMinutes(minutesLater)).Failure);
    }

    [Fact]
    public void Changing_any_single_character_is_refused()
    {
        var signer = NewSigner();
        var (code, _) = signer.Create("SCH-DL-001", "s", Now, Day);
        for (var i = 0; i < code.Length; i++)
        {
            if (code[i] == '.') continue;
            var changed = code[..i] + (code[i] == 'A' ? 'B' : 'A') + code[(i + 1)..];
            Assert.False(signer.Verify(changed, Now).Ok, $"changed character {i} was accepted");
        }
    }

    [Fact]
    public void Another_place_put_in_the_payload_is_refused()
    {
        // someone decodes the payload, writes another site_code and keeps the old signature
        var signer = NewSigner();
        var (code, _) = signer.Create("SCH-DL-001", "s", Now, Day);
        var parts = code.Split('.');
        var json = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(parts[0])).Replace("SCH-DL-001", "DLR-MH-001");
        var forged = Base64Url.EncodeToString(Encoding.UTF8.GetBytes(json)) + "." + parts[1];
        Assert.Equal(ActivationFailure.BadSignature, signer.Verify(forged, Now).Failure);
    }

    [Fact]
    public void A_new_signing_key_makes_all_unused_codes_invalid()
    {
        var (code, _) = NewSigner().Create("SCH-DL-001", "s", Now, Day);
        Assert.Equal(ActivationFailure.BadSignature, NewSigner().Verify(code, Now).Failure);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("no-dot")]
    [InlineData(".")]
    [InlineData("abc.")]
    [InlineData(".abc")]
    [InlineData("a.b.c")]
    [InlineData("abc.!!!")]
    public void Broken_codes_are_refused(string? code) =>
        Assert.False(NewSigner().Verify(code, Now).Ok);

    [Fact]
    public void A_very_long_code_is_refused_without_work() =>
        Assert.Equal(ActivationFailure.Malformed, NewSigner().Verify(new string('A', 5000) + ".AAAA", Now).Failure);

    [Fact]
    public void Signed_but_wrong_content_is_refused()
    {
        // right signature, but the JSON has no nonce → BadContent (guards against a mistake in our own code)
        var key = RandomNumberGenerator.GetBytes(32);
        var body = Base64Url.EncodeToString("{\"s\":\"SCH-DL-001\",\"e\":9999999999,\"c\":\"s\"}"u8);
        var sig = Base64Url.EncodeToString(HMACSHA256.HashData(key, Encoding.ASCII.GetBytes(body)));
        Assert.Equal(ActivationFailure.BadContent, new ActivationCode(key).Verify(body + "." + sig, Now).Failure);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not base64 !!")]
    [InlineData("c2hvcnQ=")]   // "short" = 5 bytes
    public void A_missing_or_short_signing_key_stops_the_server(string? setting)
    {
        var e = Assert.Throws<InvalidOperationException>(() => ActivationCode.FromSetting(setting));
        Assert.Contains(ActivationCode.KeySetting, e.Message);
        if (!string.IsNullOrEmpty(setting)) Assert.DoesNotContain(setting, e.Message);   // the key is never shown
    }

    [Fact]
    public void A_32_byte_Base64_key_is_accepted() =>
        Assert.NotNull(ActivationCode.FromSetting(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))));

    [Theory]
    [InlineData("")]
    [InlineData("AB")]
    [InlineData("SCH DL 001")]
    [InlineData("SCH-DL-001-TOO-LONG-CODE")]
    public void A_code_is_made_only_for_a_proper_site_code(string site) =>
        Assert.Throws<ArgumentException>(() => NewSigner().Create(site, "s", Now, Day));
}
