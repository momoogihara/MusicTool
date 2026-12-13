namespace MusicTool.Server;

/// <summary>Settings (SPEC_server.md §9). Secrets come from environment variables only, never from a file.</summary>
public sealed class MusicToolOptions
{
    public const string Section = "MusicTool";
    public string TimeZone { get; set; } = "India Standard Time";
    /// <summary>Folder with the game pages. Relative paths are from the app folder (ContentRoot).</summary>
    public string StaticRoot { get; set; } = "";
    public string PublicBaseUrl { get; set; } = "";
    public int DeviceTokenDays { get; set; } = 400;
    public int ActivationCodeHours { get; set; } = 24;
    public AuthOptions Auth { get; set; } = new();
    public RetentionOptions Retention { get; set; } = new();
    public SecurityOptions Security { get; set; } = new();
    public RateLimitOptions RateLimit { get; set; } = new();

    /// <summary>EntraId (real) | Dev (development only: a fixed user with DevRole) | Windows (waiting for IT, §13).</summary>
    public sealed class AuthOptions
    {
        public string Mode { get; set; } = "EntraId";
        public string DevUser { get; set; } = "dev.sales@local";
        public string DevRole { get; set; } = "Sales";
    }
    public sealed class RetentionOptions { public int OpLogDays { get; set; } = 365; public int SummaryDays { get; set; } }
    /// <summary>Env: MusicTool__Security__StaffPin / MusicTool__Security__QrSigningKey. Never logged.</summary>
    public sealed class SecurityOptions { public string? StaffPin { get; set; } public string? QrSigningKey { get; set; } }
    public sealed class RateLimitOptions { public int ApiPerMinute { get; set; } = 120; public int ActivatePerMinute { get; set; } = 10; }

    public TimeZoneInfo Zone() => TimeZoneInfo.FindSystemTimeZoneById(TimeZone);
}
