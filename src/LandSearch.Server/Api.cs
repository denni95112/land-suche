using System.Reflection;
using LandSearch.Core;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace LandSearch.Server;

/// <summary>Is this the demo with made-up drones?</summary>
public sealed record Mode(bool IsDemo);

public sealed record PasswordBody(string? Password, string? Old);
public sealed record DrawBody(string? Mission);
public sealed record ConnectionBody(string? UavBosUrl, string? UavBosKey);
public sealed record OptionsBody(double? MaxDistance, double? StopDistance, bool? LoadsTimetable, string? UnitName);

/// <summary>Everything can be missing, whatever is wrong is told.</summary>
/// <param name="Id">Search that was open in the form, null for a new one.</param>
public sealed record SearchBody(long? Id, long? Version, double[]? Place, double? Radius, double? Earliest, double? Latest, string? What, string? Surroundings, string? Travel, bool? IsTimeEntered);

/// <summary>Something the user can correct.</summary>
public class InputException(string message) : Exception(message);

/// <summary>Somebody else was faster.</summary>
public sealed class ConflictException(string message) : InputException(message);

public static class Api
{
    public static readonly string Version = typeof(Api).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];

    /// <summary>Why the program must not be stopped right now, null if it may.</summary>
    private static string? Busy(Database database) => database.First("SELECT COUNT(*) FROM search WHERE ended_at IS NULL", row => row.GetInt64(0)) == 0 ? null : "Es läuft eine Suche. Beende sie, bevor du aktualisierst.";

    public static void Map(WebApplication app)
    {
        var open = app.MapGroup("/api");
        open.MapGet("/session", (HttpContext context, Login login, Mode mode, Updates updates) =>
            new { version = Version, demo = mode.IsDemo, setUp = login.IsSetUp || mode.IsDemo, loggedIn = context.User.Identity?.IsAuthenticated == true, hasUpdate = !mode.IsDemo && context.User.Identity?.IsAuthenticated == true && updates.HasNew });
        open.MapPost("/setup", async (PasswordBody body, Login login, HttpContext context) =>
        {
            if (login.IsSetUp) throw new InputException("Es gibt schon ein Passwort. Melde dich damit an.");
            login.SetPassword(NewPassword(body.Password));
            await login.SignIn(context);
        });
        open.MapPost("/login", async (PasswordBody body, Login login, HttpContext context) =>
        {
            if (login.Check(context.Connection.RemoteIpAddress?.ToString() ?? "", body.Password ?? "") is { } problem) throw new InputException(problem);
            await login.SignIn(context);
        });
        open.MapPost("/logout", (HttpContext context) => context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme));

        open.MapGet("/beschaeftigt", (HttpContext context, Database database) => Updates.Busy(context, Busy(database)));

        var api = app.MapGroup("/api").RequireAuthorization();
        MapSearch(api);
        MapSettings(api);
        api.MapGet("/update", (Updates updates) => Results.Json(updates.View, Json.Options));
        // The restart takes a minute: never in the middle of an operation
        api.MapPost("/update", (UpdateBody body, Updates updates, Database database) => updates.Ask(body.Action, Busy(database)));
        api.MapFallback("{**path}", () => Results.Json(new { error = "Diese Abfrage gibt es nicht." }, statusCode: 404));
    }

    private static double Between(double? value, double lowest, double highest, string name) =>
        value >= lowest && value <= highest ? value.Value : throw new InputException($"{name}: Der Wert muss zwischen {LandWords.Number(lowest)} und {LandWords.Number(highest)} liegen.");

    private static string NewPassword(string? password) => password is { Length: >= 8 } ? password : throw new InputException("Das Passwort braucht mindestens 8 Zeichen.");

    private static GeoPoint Place(double[]? place, string name) =>
        place is [var latitude, var longitude] && new GeoPoint(latitude, longitude) is var point && Terrain.Contains(point) ? point : throw new InputException($"{name}: Tippe einen Ort in Deutschland auf der Karte an.");

    // ---- Search ----
    private static void MapSearch(RouteGroupBuilder api)
    {
        api.MapGet("/options", (Clock clock, SearchService search, Mode mode) => new
        {
            now = clock.Now, people = PersonType.All.Select(type => new { type.Id, type.Name, hasSurroundings = type.Country is not null }), travels = Travel.All.Select(travel => new { travel.Id, travel.Name }),
            canReopen = search.CanReopen, home = search.LastPlace ?? (mode.IsDemo ? Demo.Home : null)
        });
        api.MapGet("/search", async (SearchService search, Drawer drawer) => Results.Json(await search.View() is { } view ? view with { Drawing = drawer.View } : null, Json.Options));
        api.MapGet("/rides", (RideService rides) => Results.Json(rides.View(), Json.Options));
        // Names of stops, so that a town is found without sending its name to anybody
        api.MapGet("/places", (string? q, TimetableService timetables) =>
        {
            var found = timetables.Use(table => table.Search(q is { Length: <= 80 } ? q : "", 10).Select(stop => new { Name = !table.HasTrains(stop.Place) && table.StationNear(stop.Place) is { } near ? $"{stop.Name} (bei {near})" : stop.Name, stop.Place }).ToList());
            return new { hasTimetable = found is not null, list = found ?? [] };
        });
        api.MapGet("/missions", async (IUavBos uavBos, CancellationToken stop) =>
        {
            if (!uavBos.IsConfigured) throw new InputException("UAV-BOS ist noch nicht eingetragen.");
            try
            {
                return await uavBos.Missions(stop);
            }
            catch (ServiceException error)
            {
                throw new InputException(error.Status == 403 ? "Dem Key fehlt das Recht missions:read." : $"{error.Message}.");
            }
        });
        // Also without a search: an old area can still stand there
        api.MapGet("/drawing", (Drawer drawer) => Results.Json(drawer.View));
        api.MapPut("/drawing", async (DrawBody body, Drawer drawer, CancellationToken stop) =>
        {
            try
            {
                await drawer.Start(body.Mission ?? "", stop);
            }
            catch (ServiceException error)
            {
                throw new InputException($"{error.Message}.");
            }
        });
        api.MapDelete("/drawing", (Drawer drawer) => drawer.Stop());
        api.MapPut("/search", (SearchBody body, SearchService search, Clock clock) =>
        {
            var latest = body.Latest ?? throw new InputException("Trage ein, wann die Person zuletzt gesehen wurde.");
            var earliest = body.Earliest ?? latest;
            if (latest > clock.Now + 90) throw new InputException("Die Uhrzeit liegt in der Zukunft.");
            if (earliest > latest) throw new InputException("Die früheste Uhrzeit liegt nach der spätesten.");
            if (clock.Now - earliest > 30 * 86400) throw new InputException("Die Sichtung ist über einen Monat her. Dafür ist das Programm nicht gemacht.");
            var (id, version) = search.Set(new()
            {
                Place = Place(body.Place, "Letzte Position"), Radius = Between(body.Radius ?? 50, 5, 3000, "Genauigkeit in Metern"), Earliest = Math.Min(earliest, clock.Now), Latest = Math.Min(latest, clock.Now),
                What = PersonType.ById(body.What)?.Id ?? throw new InputException("Wähle, wer gesucht wird."), Travel = Travel.ById(body.Travel ?? "foot")?.Id ?? throw new InputException("Wähle, wie die Person unterwegs ist."),
                Surroundings = Enum.TryParse<Surroundings>(body.Surroundings ?? "unknown", true, out var surroundings) && Enum.IsDefined(surroundings) ? surroundings : throw new InputException("Wähle, ob im Ort oder auf dem Land.")
            }, body.Id, body.Version, body.IsTimeEntered != false);
            return new { id, version };
        });
        api.MapDelete("/search", (SearchService search) => search.End());
        api.MapPost("/search/reopen", (SearchService search) => search.Reopen());

        api.MapGet("/drones", (DroneService drones, IUavBos uavBos) => new { list = drones.Views(), problem = uavBos.IsConfigured ? drones.Problem : "UAV-BOS ist noch nicht eingetragen." });
    }

    // ---- Settings ----
    private static string Address(string text, string name)
    {
        var address = text.Trim().TrimEnd('/');
        if (address == "") return "";
        if (!address.Contains("://")) address = "https://" + address;
        return Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" && uri.UserInfo == "" && uri.Query == "" ? address : throw new InputException($"{name}: Das ist keine gültige Adresse.");
    }

    private static string Short(string? text, int length) => text?.Trim() is { } value ? value[..Math.Min(length, value.Length)] : "";

    private static void MapSettings(RouteGroupBuilder api)
    {
        // The key is only shown as "entered"
        api.MapGet("/settings", (SettingsStore settings, TimetableService timetables) => new
        {
            settings.Current.UavBosUrl, hasUavBosKey = settings.Current.UavBosKey != "", settings.Current.MaxDistance, settings.Current.StopDistance, settings.Current.LoadsTimetable, settings.Current.UnitName,
            timetable = timetables.View
        });
        api.MapPut("/settings", (OptionsBody body, SettingsStore settings) =>
        {
            settings.Update(current => current with
            {
                MaxDistance = body.MaxDistance is null ? current.MaxDistance : Between(body.MaxDistance, 500, 30000, "Höchste Entfernung in Metern"),
                StopDistance = body.StopDistance is null ? current.StopDistance : Between(body.StopDistance, 200, 5000, "Weg bis zur Haltestelle in Metern"),
                LoadsTimetable = body.LoadsTimetable ?? current.LoadsTimetable,
                UnitName = body.UnitName is null ? current.UnitName : Short(body.UnitName, 80)
            });
        });
        api.MapPost("/timetable", (TimetableService timetables) => timetables.Load());
        api.MapPut("/connection", (ConnectionBody body, SettingsStore settings, Mode mode) =>
        {
            if (mode.IsDemo) throw new InputException("In der Vorführung lassen sich keine Verbindungen eintragen.");
            settings.Update(current =>
            {
                var url = body.UavBosUrl is null ? current.UavBosUrl : System.Text.RegularExpressions.Regex.Replace(Address(body.UavBosUrl, "UAV-BOS"), "/(v1|docs)$", "");
                // The key is never sent to another address than the one for which it was entered
                if (url != "" && url != current.UavBosUrl && current.UavBosKey != "" && string.IsNullOrWhiteSpace(body.UavBosKey)) throw new InputException("Die Adresse ist neu. Trage auch den Key noch einmal ein.");
                return current with { UavBosUrl = url, UavBosKey = !string.IsNullOrWhiteSpace(body.UavBosKey) ? body.UavBosKey.Trim() : url == current.UavBosUrl ? current.UavBosKey : "" };
            });
        });
        api.MapPost("/connection/test", async (IUavBos uavBos, CancellationToken stop) =>
        {
            if (!uavBos.IsConfigured) throw new InputException("Trage Adresse und Key ein.");
            try
            {
                var drones = await uavBos.Drones(stop);
                foreach (var drone in drones.Take(1)) await uavBos.Latest(drone.Id, stop);
                return new { ok = drones.Count > 0, text = drones.Count > 0 ? $"Verbunden, {drones.Count} Drohnen: {string.Join(", ", drones.Select(drone => drone.Name))}." : "Verbunden, aber es kommen keine Drohnen. Prüfe die Rechte des Keys." };
            }
            catch (ServiceException error)
            {
                return new { ok = false, text = error.Status switch { 401 => "UAV-BOS nimmt den Key nicht an.", 403 => "Dem Key fehlt ein Recht: devices:read und telemetry:read.", _ => $"{error.Message}." } };
            }
        });
        api.MapPut("/password", async (PasswordBody body, Login login, HttpContext context, Mode mode) =>
        {
            if (mode.IsDemo) throw new InputException("In der Vorführung gibt es kein Passwort.");
            if (login.Check(context.Connection.RemoteIpAddress?.ToString() ?? "", body.Old ?? "") is { } problem) throw new InputException($"Bisheriges Passwort: {problem}");
            login.SetPassword(NewPassword(body.Password));
            await login.SignIn(context);
        });
    }
}
