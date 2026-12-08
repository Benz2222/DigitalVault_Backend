using Npgsql;

namespace DigitalVault.DAL.Context;

/// <summary>Classifies the database a connection string points to (used to guard startup migration/seeding).</summary>
public static class DatabaseTarget
{
    private static readonly HashSet<string> LocalHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "localhost", "127.0.0.1", "::1", "host.docker.internal", "db",
    };

    /// <summary>True only when every host in the connection string is local. Empty/unparseable is not local.</summary>
    public static bool IsLocal(string? connectionString)
    {
        var hosts = GetHosts(connectionString);
        return hosts.Count > 0 && hosts.All(h => LocalHosts.Contains(h));
    }

    /// <summary>Host names only (no ports, credentials or other settings); safe to log.</summary>
    public static IReadOnlyList<string> GetHosts(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString)) return [];
        try
        {
            var host = new NpgsqlConnectionStringBuilder(connectionString).Host;
            if (string.IsNullOrWhiteSpace(host)) return [];
            return host.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        }
        catch (Exception)
        {
            return [];
        }
    }
}
