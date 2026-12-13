namespace MusicTool.Server.Admin;

/// <summary>36 states and union territories (official names) + the 2-letter code used in new site codes (ISO 3166-2:IN).</summary>
public static class India
{
    public static readonly IReadOnlyList<(string Code, string Name)> States =
    [
        ("AN", "Andaman and Nicobar Islands"), ("AP", "Andhra Pradesh"), ("AR", "Arunachal Pradesh"), ("AS", "Assam"), ("BR", "Bihar"),
        ("CH", "Chandigarh"), ("CG", "Chhattisgarh"), ("DH", "Dadra and Nagar Haveli and Daman and Diu"), ("DL", "Delhi"), ("GA", "Goa"),
        ("GJ", "Gujarat"), ("HR", "Haryana"), ("HP", "Himachal Pradesh"), ("JK", "Jammu and Kashmir"), ("JH", "Jharkhand"),
        ("KA", "Karnataka"), ("KL", "Kerala"), ("LA", "Ladakh"), ("LD", "Lakshadweep"), ("MP", "Madhya Pradesh"),
        ("MH", "Maharashtra"), ("MN", "Manipur"), ("ML", "Meghalaya"), ("MZ", "Mizoram"), ("NL", "Nagaland"),
        ("OD", "Odisha"), ("PY", "Puducherry"), ("PB", "Punjab"), ("RJ", "Rajasthan"), ("SK", "Sikkim"),
        ("TN", "Tamil Nadu"), ("TG", "Telangana"), ("TR", "Tripura"), ("UP", "Uttar Pradesh"), ("UK", "Uttarakhand"), ("WB", "West Bengal"),
    ];

    public static readonly string[] Areas = ["North", "South", "East", "West", "Central", "North East"];
    public static readonly IReadOnlyDictionary<string, string> TypePrefix = new Dictionary<string, string> { ["school"] = "SCH", ["dealer"] = "DLR", ["event"] = "EVT" };
    public static readonly IReadOnlyDictionary<string, string> TypeLabel = new Dictionary<string, string> { ["school"] = "🏫 School", ["dealer"] = "🏬 Dealer", ["event"] = "🎪 Event" };

    public static string? StateCode(string? name) => States.FirstOrDefault(s => s.Name == name).Code;
    public static bool IsState(string? name) => StateCode(name) is not null;
}
