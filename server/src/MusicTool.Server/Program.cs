// MusicTool company server — SPEC_server.md
// Step 2: only the checking logic exists (Api/SummaryValidator.cs, Security/ActivationCode.cs).
// The /api endpoints, admin pages, authentication and rate limits are added in steps 3–5.
var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();
app.MapGet("/healthz", () => Results.Text("ok"));
app.Run();

// lets the test project start the app later (WebApplicationFactory)
public partial class Program { }
