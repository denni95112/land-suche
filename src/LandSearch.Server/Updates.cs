using System.Text.Json;

namespace LandSearch.Server;

/// <summary>What the page shows about new versions.</summary>
/// <param name="State">unmanaged: nobody looks after it. ready, running, done or failed.</param>
/// <param name="Available">Newer version, null: there is none.</param>
public sealed record UpdateView(string State, string Message, string Version, string? Available, string? Notes, string? Url, string? Channel, double? CheckedAt);

public sealed record UpdateBody(string? Action);

/// <summary>
/// New versions of this program. The program itself neither asks GitHub nor changes its own files: that is the work of
/// "drohnen-programme", which runs with more rights. It writes what it has found into a file, and here only a wish is noted.
/// </summary>
public sealed class Updates(DataFolder folder, Mode mode, IConfiguration configuration)
{
    public const string Id = "landsuche";
    /// <summary>After this time without a sign the wish is told as not heard, seconds.</summary>
    private const double Patience = 300;

    private sealed record Status(string? Installed, string? State, string? Message, string? Channel, double? ChangedAt, string? Available, string? Notes, string? Url);

    private readonly string file = configuration["UpdateStatus"] ?? Path.Combine(OperatingSystem.IsWindows() ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Drohnen-Programme", "Verwaltung", "status") : "/var/lib/drohnen-programme/status", $"{Id}.json");
    private string Wish => folder.File("update-wunsch");

    private Status? Read()
    {
        try
        {
            return File.Exists(file) ? Json.Read<Status>(File.ReadAllText(file)) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public UpdateView? View
    {
        get
        {
            if (mode.IsDemo) return null;
            if (Read() is not { } status) return new("unmanaged", "", Api.Version, null, null, null, null, null);
            var state = status.State is "running" or "failed" or "done" ? status.State : "ready";
            var message = status.Message ?? "";
            // The file can be older than this program
            var available = !string.IsNullOrEmpty(status.Available) && IsNewer(status.Available, Api.Version) ? status.Available : null;
            if (state == "done" && available is not null) (state, message) = ("ready", "");
            if (File.Exists(Wish))
            {
                var waits = (DateTime.UtcNow - File.GetLastWriteTimeUtc(Wish)).TotalSeconds; // both from the clock of this computer
                (state, message) = waits > Patience ? ("failed", "Das Installationsprogramm antwortet nicht. Starte „drohnen-programme“ auf dem Rechner selbst.") : ("running", "Gleich geht es los.");
            }
            return new(state, message, Api.Version, available, available is null ? null : status.Notes, Address(status.Url), status.Channel, status.ChangedAt);
        }
    }

    /// <summary>Is there something new? Shown beside "Einstellungen".</summary>
    public bool HasNew => View is { Available: not null };

    /// <summary>Only a page on GitHub may become a link.</summary>
    private static string? Address(string? url) => url?.StartsWith("https://github.com/", StringComparison.Ordinal) == true ? url : null;

    /// <summary>For the installer on the same computer, which asks again right before it stops the program. Nobody else needs to know it.</summary>
    public static IResult Busy(HttpContext context, string? busy) =>
        context.Connection.RemoteIpAddress is { } address && System.Net.IPAddress.IsLoopback(address) ? Results.Json(new { busy }) : Results.NotFound();

    /// <param name="busy">Why it must not be restarted right now, null if it may.</param>
    public void Ask(string? action, string? busy)
    {
        if (mode.IsDemo) throw new InputException("In der Vorführung gibt es keine Updates.");
        if (action is not ("aktualisieren" or "suchen")) throw new InputException("Diesen Auftrag gibt es nicht.");
        if (View is not { State: not "unmanaged" } view) throw new InputException("Dieses Programm wurde nicht mit „drohnen-programme“ installiert.");
        if (view.State == "running") throw new InputException("Es läuft schon ein Update.");
        if (action == "aktualisieren")
        {
            if (view.Available is null) throw new InputException("Es gibt keine neuere Version.");
            if (busy is not null) throw new InputException(busy);
        }
        // Complete from the first moment on: somebody is waiting for this file
        File.WriteAllText(Wish + ".neu", action);
        File.Move(Wish + ".neu", Wish, true);
    }

    /// <summary>0.3.0-beta.2 comes after 0.3.0-beta.1 and before 0.3.0.</summary>
    public static bool IsNewer(string version, string than)
    {
        static (int[] Numbers, string[] Beta)? Parse(string text)
        {
            var parts = text.Split('-', 2);
            var numbers = parts[0].Split('.').Select(part => int.TryParse(part, out var number) && number >= 0 ? number : -1).ToArray();
            return numbers.Length == 3 && !numbers.Contains(-1) ? (numbers, parts.Length > 1 ? parts[1].Split('.') : []) : null;
        }
        if (Parse(version) is not var (a, betaA) || Parse(than) is not var (b, betaB)) return false;
        for (var i = 0; i < 3; i++)
            if (a[i] != b[i]) return a[i] > b[i];
        if (betaA.Length == 0 || betaB.Length == 0) return betaA.Length == 0 && betaB.Length > 0;
        for (var i = 0; i < Math.Min(betaA.Length, betaB.Length); i++)
        {
            if (betaA[i] == betaB[i]) continue;
            var (isA, isB) = (int.TryParse(betaA[i], out var x), int.TryParse(betaB[i], out var y));
            return isA && isB ? x > y : isA != isB ? isB : string.CompareOrdinal(betaA[i], betaB[i]) > 0;
        }
        return betaA.Length > betaB.Length;
    }
}
