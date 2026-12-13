using Dapper;

namespace MusicTool.Server.Data;

/// <summary>One row of op_log (SPEC_server.md §3-4). Never put a token, code, key, PIN or connection string here.</summary>
public sealed record OpEntry(string ActorType, string ActorId, string ActorRole, string Place, string Action, string Result)
{
    public string? Ip { get; init; }
    public string? Client { get; init; }
    public string? Target { get; init; }
    public string? Change { get; init; }
    public string? Error { get; init; }
    public int? Ms { get; init; }
}

/// <summary>
/// Operation log in one place, so every feature writes it in one line.
/// A failed log write never stops the real work: it is caught and goes to the error log only (§7).
/// </summary>
public sealed class OpLog(Db db, TimeProvider clock, TimeZoneInfo zone, ILogger<OpLog> errors)
{
    public async Task WriteAsync(OpEntry e)
    {
        try
        {
            var utc = clock.GetUtcNow().UtcDateTime;
            await using var c = await db.OpenAsync();
            await c.ExecuteAsync(
                """
                INSERT dbo.op_log (ts_utc, ts_local, actor_type, actor_id, actor_role, ip, client, place, [action], [target],
                                   change_detail, result, error, ms)
                VALUES (@utc, @local, @ActorType, @ActorId, @ActorRole, @Ip, @Client, @Place, @Action, @Target, @Change, @Result, @Error, @Ms)
                """,
                new
                {
                    utc, local = TimeZoneInfo.ConvertTimeFromUtc(utc, zone),
                    e.ActorType, ActorId = Cut(e.ActorId, 120) ?? "-", e.ActorRole,
                    Ip = e.ActorType == "device" ? null : Cut(e.Ip, 45),   // children's devices: never an IP
                    Client = Cut(e.Client, 120), Place = Cut(e.Place, 60), Action = Cut(e.Action, 30), Target = Cut(e.Target, 120),
                    Change = Cut(e.Change, 400), e.Result, Error = Cut(e.Error, 200), e.Ms
                });
        }
        catch (Exception ex)
        {
            errors.LogError(ex, "op_log write failed for action {Action}", e.Action);
        }
    }

    private static string? Cut(string? s, int max) => s is null ? null : s.Length > max ? s[..max] : s;
}
