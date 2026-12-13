using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using MusicTool.Server.Data;
using MusicTool.Server.Security;
using Xunit;

namespace MusicTool.Server.Tests;

/// <summary>A clock the tests can move forward (PIN lock, token expiry).</summary>
public sealed class TestClock : TimeProvider
{
    private DateTimeOffset _now = DateTimeOffset.UtcNow;
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan by) => _now += by;
}

/// <summary>
/// A fresh test database (MusicTool_Test) built from db/001 + db/002 — the same scripts IT will run.
/// SQL Server: env MUSICTOOL_TEST_SQL, or the local SQL Server Express with Windows login (no password).
/// </summary>
public sealed class TestDb : IAsyncLifetime
{
    public const string Name = "MusicTool_Test";
    public static string Server => Environment.GetEnvironmentVariable("MUSICTOOL_TEST_SQL") ?? @".\SQLEXPRESS";
    public static string Conn(string db = Name) => $"Server={Server};Database={db};Integrated Security=true;TrustServerCertificate=true";
    public static string RepoRoot
    {
        get
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d is not null && !File.Exists(Path.Combine(d.FullName, "casio-data.js"))) d = d.Parent;
            return d?.FullName ?? throw new InvalidOperationException("repo root (casio-data.js) not found");
        }
    }

    public async Task InitializeAsync()
    {
        await using (var m = new SqlConnection(Conn("master")))
        {
            await m.OpenAsync();
            await m.ExecuteAsync($"IF DB_ID('{Name}') IS NOT NULL BEGIN ALTER DATABASE [{Name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{Name}]; END; CREATE DATABASE [{Name}];");
        }
        SqlConnection.ClearAllPools();
        await using var c = new SqlConnection(Conn());
        await c.OpenAsync();
        foreach (var file in new[] { "001_schema.sql", "002_sample_sites.sql" })
            foreach (var batch in Regex.Split(await File.ReadAllTextAsync(Path.Combine(RepoRoot, "server", "db", file)), @"^\s*GO\s*$", RegexOptions.Multiline))
                if (!string.IsNullOrWhiteSpace(batch)) await c.ExecuteAsync(batch);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    public static async Task<T> One<T>(string sql, object? p = null)
    {
        await using var c = new SqlConnection(Conn());
        return await c.QuerySingleAsync<T>(sql, p);
    }
}

[CollectionDefinition("db")]
public sealed class DbCollection : ICollectionFixture<TestDb>;

/// <summary>The real app (Program.cs) on an in-memory server, pointed at the test database.</summary>
public sealed class App : WebApplicationFactory<Program>
{
    public TestClock Clock { get; } = new();
    private readonly Dictionary<string, string?> _settings;
    private readonly string _env;

    public App(Dictionary<string, string?>? settings = null, string env = "Testing")
    {
        _env = env;
        _settings = new()
        {
            ["ConnectionStrings:MusicTool"] = TestDb.Conn(),
            ["MusicTool:StaticRoot"] = TestDb.RepoRoot,
            ["MusicTool:Security:StaffPin"] = "8642",   // test value only
            ["MusicTool:RateLimit:ApiPerMinute"] = "100000",
            ["MusicTool:RateLimit:ActivatePerMinute"] = "100000",
            ["MusicTool:Security:QrSigningKey"] = SigningKey,
            ["MusicTool:PublicBaseUrl"] = "https://musictool.test",
            // dummy app registration (no login happens in these tests; it only lets the EntraId mode start)
            ["AzureAd:TenantId"] = "00000000-0000-0000-0000-000000000001",
            ["AzureAd:ClientId"] = "00000000-0000-0000-0000-000000000002",
        };
        foreach (var (k, v) in settings ?? []) _settings[k] = v;
    }

    protected override void ConfigureWebHost(IWebHostBuilder b)
    {
        b.UseEnvironment(_env);
        foreach (var (k, v) in _settings) b.UseSetting(k, v);
        b.ConfigureTestServices(s =>
        {
            s.AddSingleton<TimeProvider>(Clock);
            s.AddSingleton<IStartupFilter>(new FakeIp());   // the in-memory server has no IP; staff logs must show one
        });
    }

    /// <summary>Test signing key (random per test run; the real one is only in the server's environment).</summary>
    public static readonly string SigningKey = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(48));

    private sealed class FakeIp : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((ctx, n) => { ctx.Connection.RemoteIpAddress ??= IPAddress.Parse("10.0.3.25"); return n(ctx); });
            next(app);
        };
    }

    public static string NewDeviceId() => "d-" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(3)).ToLowerInvariant();

    /// <summary>Makes an active device and returns its token (what activate will do in step 4).</summary>
    public async Task<string> AddDeviceAsync(string deviceId, string site = "SCH-DL-001", int days = 400)
    {
        var token = Tokens.New();
        await Services.GetRequiredService<DeviceStore>().UpsertAsync(deviceId, site, Tokens.Hash(token), "test", "t-" + deviceId + "-" + Guid.NewGuid().ToString("N")[..8],
            Clock.GetUtcNow().UtcDateTime.AddDays(days));
        return token;
    }

    public async Task<JsonElement> PostAsync(object body)
    {
        // games send text/plain (no CORS preflight) — the same here
        var r = await CreateClient().PostAsync("/api", new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "text/plain"));
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    public string TodayIndia(int plusDays = 0) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(Clock.GetUtcNow().UtcDateTime, TimeZoneInfo.FindSystemTimeZoneById("India Standard Time")))
            .AddDays(plusDays).ToString("yyyy-MM-dd");
}
