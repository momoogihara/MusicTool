using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace MusicTool.Server.Security;

/// <summary>
/// Device token (S4): 256 random bits, given to the device ONCE. The DB keeps only SHA-256 of it,
/// so a copy of the DB cannot be used to send data. A plain SHA-256 is enough here (not a slow password hash):
/// the token is random, not something a person chose, so it cannot be guessed from the hash.
/// </summary>
public static class Tokens
{
    public const int Bytes = 32, Length = 43;   // 32 bytes → 43 Base64URL characters

    public static string New() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(Bytes));

    public static byte[] Hash(string token) => SHA256.HashData(Encoding.ASCII.GetBytes(token));

    /// <summary>Cheap shape check before any DB lookup.</summary>
    public static bool LooksValid(string? token) =>
        token is { Length: Length } && token.All(ch => ch is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_');
}
