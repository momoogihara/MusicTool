using Microsoft.Data.SqlClient;

namespace MusicTool.Server.Data;

/// <summary>Opens SQL Server connections. The connection string comes from env ConnectionStrings__MusicTool only.</summary>
public sealed class Db(string connectionString)
{
    public async Task<SqlConnection> OpenAsync(CancellationToken ct = default)
    {
        var c = new SqlConnection(connectionString);
        await c.OpenAsync(ct);
        return c;
    }
}
