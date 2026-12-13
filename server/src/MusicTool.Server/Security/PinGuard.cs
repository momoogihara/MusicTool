using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace MusicTool.Server.Security;

public enum PinResult { Ok, NotSet, Wrong, Locked }

/// <summary>
/// Staff PIN (SPEC_server.md §4-4): from env MusicTool__Security__StaffPin (4–8 digits).
/// 5 wrong tries on one device → locked for 10 minutes. Counted in memory (a restart clears it — accepted:
/// the lock is only to slow down guessing by a child, the PIN only opens Staff settings).
/// The PIN itself is never logged.
/// </summary>
public sealed partial class PinGuard(string? staffPin, TimeProvider clock)
{
    public const int MaxTries = 5;
    public static readonly TimeSpan LockTime = TimeSpan.FromMinutes(10);
    private readonly byte[]? _pin = staffPin is not null && PinRx().IsMatch(staffPin) ? Encoding.ASCII.GetBytes(staffPin) : null;
    private readonly ConcurrentDictionary<string, (int Fails, DateTimeOffset Until)> _fails = new();

    public bool IsSet => _pin is not null;

    /// <summary>Returns the result and the number of wrong tries so far (for the log).</summary>
    public (PinResult Result, int Fails) Check(string deviceId, string? pin)
    {
        if (_pin is null) return (PinResult.NotSet, 0);
        var now = clock.GetUtcNow();
        if (_fails.TryGetValue(deviceId, out var f) && f.Until <= now) { _fails.TryRemove(deviceId, out _); f = default; }
        if (f.Fails >= MaxTries) return (PinResult.Locked, f.Fails);

        // constant-time compare, so the time taken does not tell how many digits were right
        if (CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(pin ?? ""), _pin))
        {
            _fails.TryRemove(deviceId, out _);
            return (PinResult.Ok, 0);
        }
        var n = _fails.AddOrUpdate(deviceId, _ => (1, now + LockTime), (_, old) => (old.Fails + 1, now + LockTime)).Fails;
        return (PinResult.Wrong, n);
    }

    [GeneratedRegex("^[0-9]{4,8}$")] private static partial Regex PinRx();
}
