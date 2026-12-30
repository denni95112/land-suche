using LandSearch.Core;

namespace LandSearch.Server;

/// <summary>Everything that is entered on the settings page. Password and key never leave the server again.</summary>
public sealed record Settings
{
    public string PasswordHash { get; init; } = "";
    public string UavBosUrl { get; init; } = "";
    public string UavBosKey { get; init; } = "";
    /// <summary>The search area never goes farther than this from the last known place, metres.</summary>
    public double MaxDistance { get; init; } = 10000;
    /// <summary>Stops within this distance are looked at, metres.</summary>
    public double StopDistance { get; init; } = 1500;
    /// <summary>285 MB each time: only if somebody has allowed it.</summary>
    public bool LoadsTimetable { get; init; }
    public string UnitName { get; init; } = "";
}

public sealed class SettingsStore(Database database)
{
    private readonly Lock gate = new();
    private volatile Settings current = Json.Read<Settings>(database.First("SELECT value FROM setting WHERE name = 'settings'", row => row.GetString(0))) ?? new();

    public Settings Current => current;

    public Settings Update(Func<Settings, Settings> change)
    {
        lock (gate)
        {
            var after = change(current);
            database.Execute("INSERT OR REPLACE INTO setting (name, value) VALUES ('settings', @0)", Json.Write(after));
            return current = after;
        }
    }
}
