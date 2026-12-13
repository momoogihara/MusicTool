using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MusicTool.Server.Api;

/// <summary>One checked row of daily totals, ready to be saved (SPEC_server.md §3-3).</summary>
public sealed record SummaryRow(
    DateOnly Date, string DeviceId, string SiteCode, string Game, string Level, string Song, string TimeBand,
    int Plays, int Clears, int AvgScore, int MaxScore, decimal? AvgAccuracy, string AppVersion,
    DateTime? SentUtc);   // null = the device's sent_at was missing or impossible → the API uses the time it was received

public sealed record RowError(int I, string Error);

/// <summary>Result of <see cref="SummaryValidator.Check"/>. Error is null when every row is fine.</summary>
public sealed class SummaryCheck
{
    public string? Error { get; init; }
    public IReadOnlyList<RowError> Rejected { get; init; } = [];
    public IReadOnlyList<SummaryRow> Rows { get; init; } = [];
    public bool Ok => Error is null;
}

/// <summary>
/// Checks the "summary" request exactly like Code.gs v5 (summary_ + checkSummary_), with the same error strings,
/// because the games show their messages from these strings (SPEC_server.md §4-3).
/// Why the JavaScript-like helpers below: the games send numbers either as numbers or as text ("" for no accuracy),
/// and Code.gs reads them with JavaScript's Number() / String(). To give the SAME answer for the SAME input,
/// the same conversions are used here. The shared cases in tests/fixtures/summary_cases.json are checked
/// against Code.gs by tests/check_codegs_parity.js and against this class by SummaryValidatorTests.
///
/// One difference on purpose: the date range is counted in whole days of India time (spec: "today +2 … −31 days").
/// Code.gs compares 12:00 of that day with "now", so on the exact edge days its answer depended on the hour.
/// </summary>
public static partial class SummaryValidator
{
    public const int MaxRows = 500, MaxRejected = 20, MaxScore = 20000, MaxPlays = 10000;
    public const int FutureDays = 2, PastDays = 31;
    public static readonly TimeSpan SentAtFuture = TimeSpan.FromMinutes(10);   // Code.gs FUTURE_MS
    public static readonly TimeSpan SentAtMaxAge = TimeSpan.FromDays(7);       // Code.gs MAX_AGE_DAYS
    public static readonly IReadOnlySet<string> Games = new HashSet<string>(StringComparer.Ordinal) { "peekaboo", "piano" };
    public static readonly IReadOnlySet<string> Levels = new HashSet<string>(StringComparer.Ordinal) { "beginner", "intermediate", "advanced" };

    /// <param name="rows">The "rows" value of the request body (may be missing / not an array).</param>
    /// <param name="bodyDeviceId">The "device_id" of the request body (the device that sends).</param>
    /// <param name="siteExists">True when the code is in sites (needs_review places count too).</param>
    /// <param name="today">Today in India time.</param>
    /// <param name="nowUtc">Now, used only to accept or ignore each row's sent_at.</param>
    public static SummaryCheck Check(JsonElement? rows, string? bodyDeviceId, Func<string, bool> siteExists, DateOnly today, DateTime nowUtc)
    {
        // Code.gs: rows = Array.isArray(d.rows) ? d.rows : []
        var list = rows is { ValueKind: JsonValueKind.Array } a ? a.EnumerateArray().ToList() : new List<JsonElement>();
        if (list.Count == 0) return new SummaryCheck { Error = "no rows" };
        if (list.Count > MaxRows) return new SummaryCheck { Error = "too many rows" };

        var dev = Clean(bodyDeviceId, 12);
        var rejected = new List<RowError>();
        var good = new List<SummaryRow>(list.Count);
        for (var i = 0; i < list.Count; i++)
        {
            var (error, row) = CheckRow(list[i], dev, siteExists, today, nowUtc);
            if (error.Length > 0) rejected.Add(new RowError(i, error));
            else good.Add(row!);
        }
        // one bad row → nothing is saved; the device keeps its data and can send again
        if (rejected.Count > 0)
            return new SummaryCheck { Error = "bad rows: " + rejected[0].Error, Rejected = rejected.Take(MaxRejected).ToList() };
        return new SummaryCheck { Rows = good };
    }

    /// <summary>Same order of checks as Code.gs checkSummary_ → the first problem found is the same.</summary>
    public static (string Error, SummaryRow? Row) CheckRow(JsonElement r, string dev, Func<string, bool> siteExists, DateOnly today, DateTime nowUtc)
    {
        if (r.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array)) return ("not a row", null);   // JS: !r || typeof r !== 'object'

        var dateText = JsString(Get(r, "date"));
        if (!DateRx().IsMatch(dateText)) return ("bad date", null);
        if (!DateOnly.TryParseExact(dateText, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            || date > today.AddDays(FutureDays) || date < today.AddDays(-PastDays)) return ("date out of range", null);

        var deviceId = JsString(Get(r, "device_id"));
        if (!DeviceRx().IsMatch(deviceId) || deviceId != dev) return ("bad device_id", null);

        var siteCode = JsString(Get(r, "site_code"));
        if (!siteExists(siteCode)) return ("unknown site_code", null);

        // JS indexOf = strict equality → only a JSON string can match
        var game = Get(r, "game") is { ValueKind: JsonValueKind.String } g ? g.GetString()! : null;
        if (game is null || !Games.Contains(game)) return ("unknown game", null);
        var level = Get(r, "level") is { ValueKind: JsonValueKind.String } l ? l.GetString()! : null;
        if (level is null || !Levels.Contains(level)) return ("unknown level", null);

        var songEl = Get(r, "song");
        var song = JsTruthy(songEl) ? JsString(songEl) : "";
        if (!SongRx().IsMatch(song) || (game == "peekaboo" && JsTruthy(songEl))) return ("bad song", null);

        var band = BandRx().Match(JsString(Get(r, "time_band")));
        if (!band.Success || int.Parse(band.Groups[1].Value) >= int.Parse(band.Groups[2].Value) || int.Parse(band.Groups[2].Value) > 24)
            return ("bad time_band", null);

        double plays = JsNumber(Get(r, "plays")), clears = JsNumber(Get(r, "clears"));
        double avg = JsNumber(Get(r, "avg_score")), max = JsNumber(Get(r, "max_score"));
        if (!IsInt(plays) || plays < 1 || plays > MaxPlays) return ("bad plays", null);
        if (!IsInt(clears) || clears < 0 || clears > plays) return ("bad clears", null);
        if (!double.IsFinite(avg) || avg < 0 || avg > MaxScore) return ("bad avg_score", null);
        if (!double.IsFinite(max) || max < avg || max > MaxScore) return ("bad max_score", null);

        var accEl = Get(r, "avg_accuracy");
        var noAcc = accEl is null || accEl.Value.ValueKind == JsonValueKind.Null || accEl is { ValueKind: JsonValueKind.String } s && s.GetString() == "";
        var acc = noAcc ? double.NaN : JsNumber(accEl);
        if (!noAcc && !(acc >= 0 && acc <= 1)) return ("bad avg_accuracy", null);

        var verEl = Get(r, "app_version");
        var version = JsTruthy(verEl) ? JsString(verEl) : "";
        if (!VersionRx().IsMatch(version)) return ("bad app_version", null);

        return ("", new SummaryRow(date, deviceId, siteCode, game, level, song, band.Value,
            (int)plays, (int)clears, JsRound(avg), JsRound(max),
            noAcc ? null : Math.Round((decimal)acc, 2, MidpointRounding.AwayFromZero), version,
            SentAt(Get(r, "sent_at"), nowUtc)));
    }

    /// <summary>Code.gs playedAt_: use the device's time only when it is possible (≤ 10 min ahead, ≤ 7 days old).</summary>
    public static DateTime? SentAt(JsonElement? e, DateTime nowUtc)
    {
        if (!JsTruthy(e)) return null;
        if (!DateTimeOffset.TryParse(JsString(e), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t)) return null;
        var utc = t.UtcDateTime;
        return utc <= nowUtc + SentAtFuture && utc >= nowUtc - SentAtMaxAge ? utc : null;
    }

    /* ---------- JavaScript-like conversions (see the class comment) ---------- */

    // Code.gs clean_: drop leading = + - @ (no formulas), tabs/new lines → space, trim, cut to max
    internal static string Clean(string? v, int max)
    {
        var s = LeadingFormulaRx().Replace(v ?? "", "");
        s = s.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ').Trim();
        return s.Length > max ? s[..max] : s;
    }

    private static JsonElement? Get(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) ? v : null;

    // JS String(x)
    internal static string JsString(JsonElement? e) => e is not { } v ? "undefined" : v.ValueKind switch
    {
        JsonValueKind.String => v.GetString()!,
        JsonValueKind.Number => JsNumberText(v.GetDouble()),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Null => "null",
        JsonValueKind.Array => string.Join(",", v.EnumerateArray().Select(x => x.ValueKind is JsonValueKind.Null ? "" : JsString(x))),
        _ => "[object Object]"
    };

    // JS truthiness (for "x || ''")
    internal static bool JsTruthy(JsonElement? e) => e is { } v && v.ValueKind switch
    {
        JsonValueKind.String => v.GetString()!.Length > 0,
        JsonValueKind.Number => v.GetDouble() is var d && d != 0 && !double.IsNaN(d),
        JsonValueKind.True => true,
        JsonValueKind.Object or JsonValueKind.Array => true,
        _ => false
    };

    // JS Number(x)
    internal static double JsNumber(JsonElement? e)
    {
        if (e is not { } v) return double.NaN;   // undefined
        switch (v.ValueKind)
        {
            case JsonValueKind.Number: return v.GetDouble();
            case JsonValueKind.Null: case JsonValueKind.False: return 0;
            case JsonValueKind.True: return 1;
            case JsonValueKind.String: return JsNumberFromText(v.GetString()!);
            case JsonValueKind.Array:
                var n = v.GetArrayLength();
                return n == 0 ? 0 : n == 1 ? JsNumberFromText(JsString(v)) : double.NaN;
            default: return double.NaN;
        }
    }

    internal static double JsNumberFromText(string text)
    {
        var t = text.Trim();
        if (t.Length == 0) return 0;   // Number("") === 0
        if (t is "Infinity" or "+Infinity") return double.PositiveInfinity;
        if (t == "-Infinity") return double.NegativeInfinity;
        if (t.Length > 2 && t[0] == '0' && char.ToLowerInvariant(t[1]) is 'x' or 'o' or 'b')
        {
            int radix = char.ToLowerInvariant(t[1]) switch { 'x' => 16, 'o' => 8, _ => 2 };
            double acc = 0;
            foreach (var c in t[2..])
            {
                var d = char.IsAsciiDigit(c) ? c - '0' : char.IsAsciiLetter(c) ? (c | 0x20) - 'a' + 10 : 99;
                if (d >= radix) return double.NaN;
                acc = acc * radix + d;
            }
            return acc;
        }
        // JS accepts digits, one ".", an exponent and a sign — no thousands separators, no "1,5"
        if (!JsDecimalRx().IsMatch(t)) return double.NaN;
        return double.Parse(t, NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    private static string JsNumberText(double d) =>
        double.IsNaN(d) ? "NaN" : double.IsPositiveInfinity(d) ? "Infinity" : double.IsNegativeInfinity(d) ? "-Infinity"
        : d == Math.Floor(d) && Math.Abs(d) < 1e21 ? d.ToString("0", CultureInfo.InvariantCulture)
        : d.ToString("R", CultureInfo.InvariantCulture);

    private static bool IsInt(double d) => double.IsFinite(d) && d == Math.Floor(d);   // Number.isInteger
    private static int JsRound(double d) => (int)Math.Floor(d + 0.5);                 // Math.round (scores are ≥ 0 here)

    [GeneratedRegex("^[0-9]{4}-[0-9]{2}-[0-9]{2}$")] private static partial Regex DateRx();
    [GeneratedRegex("^d-[0-9a-f]{6}$")] private static partial Regex DeviceRx();
    [GeneratedRegex("^[a-z0-9_-]{0,20}$", RegexOptions.IgnoreCase)] private static partial Regex SongRx();
    [GeneratedRegex("^([0-9]{2})-([0-9]{2})$")] private static partial Regex BandRx();
    [GeneratedRegex(@"^[A-Za-z0-9_.\-]{1,20}$")] private static partial Regex VersionRx();
    [GeneratedRegex("^[=+\\-@]+")] private static partial Regex LeadingFormulaRx();
    [GeneratedRegex(@"^[+-]?([0-9]+\.?[0-9]*|\.[0-9]+)([eE][+-]?[0-9]+)?$")] private static partial Regex JsDecimalRx();
}
