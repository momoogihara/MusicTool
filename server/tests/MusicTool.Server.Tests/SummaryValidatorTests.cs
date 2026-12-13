using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MusicTool.Server.Api;
using Xunit;

namespace MusicTool.Server.Tests;

/// <summary>
/// SummaryValidator = Code.gs checkSummary_. The shared cases (fixtures/summary_cases.json) are the SAME ones that
/// check_codegs_parity.js runs through Code.gs v5, so passing both means: same input → same error.
/// </summary>
public class SummaryValidatorTests
{
    private static readonly DateOnly Today = new(2027, 1, 15);
    private static readonly DateTime NowUtc = new(2027, 1, 15, 12, 0, 0, DateTimeKind.Utc);   // 17:30 in India, same day as Today
    private static readonly JsonObject Fx = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "summary_cases.json")))!.AsObject();
    private static readonly string Dev = Fx["device_id"]!.GetValue<string>();
    private static readonly HashSet<string> Sites = Fx["sites"]!.AsArray().Select(x => x!.GetValue<string>()).ToHashSet();

    private static JsonNode? Fill(JsonNode? v)
    {
        if (v is JsonValue jv && jv.TryGetValue<string>(out var s))
        {
            var m = Regex.Match(s, @"^\{today([+-]\d+)?\}$");
            if (m.Success) return JsonValue.Create(Today.AddDays(m.Groups[1].Success ? int.Parse(m.Groups[1].Value) : 0).ToString("yyyy-MM-dd"));
        }
        return v?.DeepClone();
    }

    private static JsonNode? MakeRow(JsonNode? patch)
    {
        if (patch is JsonValue pv && pv.TryGetValue<string>(out var special))
            return special switch { "__null__" => null, "__text__" => JsonValue.Create("x"), _ => throw new InvalidOperationException(special) };
        var row = new JsonObject();
        foreach (var (k, v) in Fx["base"]!.AsObject()) row[k] = Fill(v);
        if (patch is JsonObject po)
            foreach (var (k, v) in po)
            {
                if (v is JsonValue d && d.TryGetValue<string>(out var t) && t == "__delete__") row.Remove(k);
                else row[k] = Fill(v);
            }
        return row;
    }

    private static JsonElement El(JsonNode? n) => JsonDocument.Parse(n?.ToJsonString() ?? "null").RootElement;
    private static SummaryCheck Run(JsonNode? rows) => SummaryValidator.Check(rows is null ? null : El(rows), Dev, Sites.Contains, Today, NowUtc);
    private static string ErrorOf(JsonNode? row) => SummaryValidator.CheckRow(El(row), Dev, Sites.Contains, Today, NowUtc).Error;

    public static IEnumerable<object[]> RowCases() =>
        Fx["rows"]!.AsArray().Select(c => new object[] { c!["name"]!.GetValue<string>() });

    [Theory]
    [MemberData(nameof(RowCases))]
    public void Same_error_as_CodeGs_for_each_row_case(string name)
    {
        var c = Fx["rows"]!.AsArray().First(x => x!["name"]!.GetValue<string>() == name)!;
        Assert.Equal(c["error"]!.GetValue<string>(), ErrorOf(MakeRow(c["patch"])));
    }

    public static IEnumerable<object[]> BatchCases() =>
        Fx["batches"]!.AsArray().Select(c => new object[] { c!["name"]!.GetValue<string>() });

    [Theory]
    [MemberData(nameof(BatchCases))]
    public void Same_error_as_CodeGs_for_each_batch_case(string name)
    {
        var b = Fx["batches"]!.AsArray().First(x => x!["name"]!.GetValue<string>() == name)!.AsObject();
        JsonNode? rows;
        if (b["repeat"] is { } rep)
        {
            var arr = new JsonArray();
            for (var i = 0; i < rep.GetValue<int>(); i++)
            {
                var patch = new JsonObject { ["time_band"] = $"{i % 23:00}-{i % 23 + 1:00}", ["song"] = "s" + i };
                if (b["patch"] is JsonObject extra) foreach (var (k, v) in extra) patch[k] = v?.DeepClone();
                arr.Add(MakeRow(patch));
            }
            rows = arr;
        }
        else rows = b["rows"] is JsonArray list ? new JsonArray(list.Select(p => MakeRow(p)).ToArray()) : null;   // "__delete__" → missing

        var r = Run(rows);
        Assert.Equal(b["error"]!.GetValue<string>(), r.Error ?? "");
        if (b["rejected"] is JsonArray want) Assert.Equal(want.Select(x => x!.GetValue<int>()), r.Rejected.Select(x => x.I));
        if (b["rejectedCount"] is { } n) Assert.Equal(n.GetValue<int>(), r.Rejected.Count);
        if (r.Ok) Assert.Equal(((JsonArray)rows!).Count, r.Rows.Count);
        else Assert.Empty(r.Rows);   // one bad row → nothing to save
    }

    /* ---------- rules that are only in the spec (whole India days), not in the shared cases ---------- */

    [Theory]
    [InlineData(2, "")]
    [InlineData(3, "date out of range")]
    [InlineData(-31, "")]
    [InlineData(-32, "date out of range")]
    public void Date_range_is_today_plus_2_to_minus_31_days(int days, string error) =>
        Assert.Equal(error, ErrorOf(MakeRow(new JsonObject { ["date"] = Today.AddDays(days).ToString("yyyy-MM-dd") })));

    [Fact]
    public void A_good_row_comes_back_ready_to_save()
    {
        var r = Run(new JsonArray(MakeRow(new JsonObject { ["plays"] = "3", ["avg_score"] = "500.5", ["max_score"] = 900.4, ["avg_accuracy"] = "0.845" })));
        Assert.True(r.Ok);
        var row = Assert.Single(r.Rows);
        Assert.Equal(new SummaryRow(Today, Dev, "SCH-DL-001", "piano", "beginner", "mary", "10-12", 3, 2, 501, 900, 0.85m, "2027.01.1",
            new DateTime(2027, 1, 15, 10, 0, 0, DateTimeKind.Utc)), row);
    }

    [Fact]
    public void No_accuracy_is_saved_as_null_and_peekaboo_song_as_empty_text()
    {
        var r = Run(new JsonArray(MakeRow(new JsonObject { ["game"] = "peekaboo", ["song"] = "", ["avg_accuracy"] = "" })));
        var row = Assert.Single(r.Rows);
        Assert.Null(row.AvgAccuracy);
        Assert.Equal("", row.Song);
    }

    [Theory]
    [InlineData("2027-01-15T12:05:00Z", true)]    // 5 min ahead of the server: device clocks are a bit off
    [InlineData("2027-01-15T12:11:00Z", false)]   // more than 10 min ahead → wrong clock
    [InlineData("2027-01-08T12:00:00Z", true)]    // 7 days old
    [InlineData("2027-01-08T11:59:00Z", false)]   // older than 7 days
    [InlineData("not a time", false)]
    [InlineData("", false)]
    public void Sent_at_is_used_only_when_possible(string sentAt, bool used)
    {
        var row = Assert.Single(Run(new JsonArray(MakeRow(new JsonObject { ["sent_at"] = sentAt }))).Rows);
        Assert.Equal(used, row.SentUtc is not null);
    }

    // Code.gs clean_: first drop leading = + - @, then trim → a space BEFORE "=" keeps the "=" (checked in Node)
    [Theory]
    [InlineData("=d-26c584", true)]
    [InlineData("@=d-26c584", true)]
    [InlineData(" d-26c584  ", true)]
    [InlineData("  =d-26c584 ", false)]
    public void Device_id_of_the_body_is_cleaned_like_CodeGs(string bodyDeviceId, bool ok)
    {
        var r = SummaryValidator.Check(El(new JsonArray(MakeRow(null))), bodyDeviceId, Sites.Contains, Today, NowUtc);
        Assert.Equal(ok ? null : "bad rows: bad device_id", r.Error);
    }

    [Theory]
    [InlineData("12", 12d)]
    [InlineData(" 7 ", 7d)]
    [InlineData("", 0d)]
    [InlineData("1e3", 1000d)]
    [InlineData("0x10", 16d)]
    [InlineData(".5", 0.5d)]
    [InlineData("1,5", double.NaN)]
    [InlineData("abc", double.NaN)]
    public void Text_to_number_works_like_JavaScript_Number(string text, double want) =>
        Assert.Equal(want, SummaryValidator.JsNumberFromText(text));
}
