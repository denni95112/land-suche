using LandSearch.Core;

namespace LandSearch.Server;

/// <summary>What was entered for a search, as it is kept. Times in seconds since 1970.</summary>
public sealed record SearchInput
{
    public required GeoPoint Place { get; init; }
    public double Radius { get; init; } = 50;
    public required double Earliest { get; init; }
    public required double Latest { get; init; }
    public string What { get; init; } = "other";
    public Surroundings Surroundings { get; init; }
    public string Travel { get; init; } = "foot";
    /// <summary>The times were entered before anybody had compared the clock of this computer.</summary>
    public EnteredAt? NotCompared { get; init; }
}

/// <summary>Both clocks at the entry: the one of the computer can be set by anybody, the other one by nobody.</summary>
/// <param name="Run">Of the program, the second clock begins again with the computer.</param>
public sealed record EnteredAt(string Run, double Now, double Steady);

/// <param name="Zone">first, then or rest.</param>
/// <param name="Rings">Outlines, the inner ones are holes.</param>
public sealed record AreaView(string Zone, double Distance, double Size, IReadOnlyList<IReadOnlyList<double[]>> Rings);

/// <summary>Everything the page shows. Places are latitude, longitude.</summary>
/// <param name="Version">Counts the changes of the input.</param>
/// <param name="CalculatedAt">The area belongs to this time.</param>
/// <param name="NextAt">When it is calculated again by itself.</param>
/// <param name="Kind">land or none (no result).</param>
/// <param name="MaxDistance">Set by the unit, metres.</param>
public sealed record SearchView(long Id, long Version, SearchInput Input, double Now, double CalculatedAt, double NextAt, double Until, string Kind, Report Report, IReadOnlyList<AreaView> Areas, double MaxDistance, string Handover)
{
    /// <summary>Where the area is drawn, null: nowhere.</summary>
    public DrawingView? Drawing { get; init; }
}

/// <summary>The search on which everybody in the vehicle works. There is only one at a time.</summary>
public sealed class SearchService(Database database, SettingsStore settings, Clock clock, IConfiguration configuration)
{
    /// <summary>In between the area stays as it is, so that a drone can fly it. Every change of the input counts at once.</summary>
    private readonly double every = configuration.GetValue("UpdateEvery", 300.0);
    private readonly Lock gate = new();
    private (string Key, SearchView View)? last;
    private (string Key, Walk Walk)? walked;
    /// <summary>Counts everything that changes the area at once.</summary>
    public int Changes { get; private set; }
    private static readonly string Program = Guid.NewGuid().ToString("N");

    private sealed record Kept(long Id, long Version, SearchInput Input);

    private Kept? Current => database.First("SELECT id, version, value FROM search WHERE ended_at IS NULL ORDER BY id DESC LIMIT 1", row => new Kept(row.GetInt64(0), row.GetInt64(1), Json.Read<SearchInput>(row.GetString(2))!));

    /// <summary>Changes the running search or begins a new one.</summary>
    /// <param name="id">Search that was open in the form, null for a new one.</param>
    /// <param name="version">Its version. Somebody else must not lose what was entered in the meantime.</param>
    /// <param name="isTimeEntered">Somebody has entered the time in this form, even if it is the same.</param>
    /// <returns>Id and new version, so that the page knows its own change.</returns>
    public (long Id, long Version) Set(SearchInput input, long? id, long? version, bool isTimeEntered = true)
    {
        lock (gate)
        {
            var running = Current;
            if (id is null && running is not null) throw new ConflictException("Auf einem anderen Gerät läuft schon eine Suche. Ihre Angaben werden jetzt angezeigt.");
            if (id is not null && running?.Id != id) throw new ConflictException("Diese Suche wurde auf einem anderen Gerät beendet.");
            if (running is not null && running.Version != version) throw new ConflictException("Jemand hat die Angaben inzwischen auf einem anderen Gerät geändert. Prüfe sie und trage deine Änderung noch einmal ein.");
            // It stays noted until the times are entered again
            var isSame = running is not null && Math.Abs(running.Input.Earliest - input.Earliest) < 1 && Math.Abs(running.Input.Latest - input.Latest) < 1;
            input = input with { NotCompared = isSame && !isTimeEntered ? running!.Input.NotCompared : clock.IsObserved ? null : new(Program, clock.Now, Clock.Steady) };
            if (running is not null) database.Execute("UPDATE search SET value = @0, version = version + 1 WHERE id = @1", Json.Write(input), running.Id);
            else database.Execute("INSERT INTO search (started_at, value) VALUES (@0, @1)", clock.Now, Json.Write(input));
            Changed();
            return (Current!.Id, Current!.Version);
        }
    }

    private void Changed()
    {
        last = null;
        Changes++;
    }

    public void End()
    {
        lock (gate)
        {
            database.Execute("UPDATE search SET ended_at = @0 WHERE ended_at IS NULL", clock.Now);
            Changed();
            walked = null; // up to 80 MB
        }
    }

    /// <summary>Ended by mistake: the last search goes on.</summary>
    public void Reopen()
    {
        lock (gate)
        {
            if (Current is not null) throw new ConflictException("Es läuft schon eine neue Suche.");
            if (database.Execute("UPDATE search SET ended_at = NULL WHERE id = (SELECT MAX(id) FROM search) AND ended_at > @0", clock.Now - 3600) == 0) throw new InputException("Die letzte Suche ist schon zu lange beendet.");
            Changed();
        }
    }

    /// <summary>The last search was ended less than an hour ago, and no other one runs.</summary>
    public bool CanReopen => database.First("SELECT COUNT(*) FROM search WHERE id = (SELECT MAX(id) FROM search) AND ended_at > @0", row => row.GetInt64(0), clock.Now - 3600) > 0;

    /// <summary>Of the last search, the map begins there.</summary>
    public GeoPoint? LastPlace => Json.Read<SearchInput>(database.First("SELECT value FROM search ORDER BY id DESC LIMIT 1", row => row.GetString(0)))?.Place;

    public Task<SearchView?> View() => Task.FromResult(Known()?.View);

    /// <summary>The running search with its ways on foot, null: there is none, or it has no area.</summary>
    public (SearchView View, LastSeen Seen, Walk Walk)? WithWalk()
    {
        lock (gate) return Known() is { Walk: { } walk } known ? (known.View, known.Seen, walk) : null;
    }

    private (SearchView View, LastSeen Seen, Walk? Walk)? Known()
    {
        lock (gate)
        {
            if (Current is not { } running) return null;
            var now = clock.Now;
            var set = settings.Current;
            var seen = new LastSeen(running.Input.Place, running.Input.Radius, running.Input.Earliest, PersonType.ById(running.Input.What) ?? PersonType.All[^1], running.Input.Surroundings, Travel.ById(running.Input.Travel) ?? Travel.All[0]) { Latest = running.Input.Latest };
            var walk = WalkOf(seen, set);
            var key = $"{Json.Write(running)}|{WrongClock(running.Input)}|{Json.Write(set with { PasswordHash = "", UavBosKey = "" })}";
            // A time in the future was noted with a wrong clock
            if (last is not { } known || known.Key != key || now >= known.View.NextAt || now < known.View.CalculatedAt - 60) last = known = (key, Calculate(running, seen, walk, set, now));
            return (known.View with { Now = now }, seen, walk);
        }
    }

    /// <summary>On the Rhine or the Weser the next bridge can be 30 km away, metres.</summary>
    private const double Around = 30000;

    private Walk? WalkOf(LastSeen seen, Settings set)
    {
        if (!Terrain.Contains(seen.Place)) return null;
        var limit = Math.Max(set.MaxDistance, set.StopDistance) + seen.Radius;
        var key = $"{Json.Write(seen.Place)}|{seen.Radius}|{seen.Speed}|{limit}";
        if (walked?.Key != key) walked = (key, new(Terrain.Germany, seen.Place, seen.Radius, seen.Speed, limit, Math.Max(Around, limit * 1.3)));
        return walked.Value.Walk;
    }

    private SearchView Calculate(Kept running, LastSeen seen, Walk? walk, Settings set, double now)
    {
        var input = running.Input;
        var next = now + every;
        IReadOnlyList<Zone> zones = walk is null ? [] : Zones.Find(seen, walk, next, set.MaxDistance);
        // In the middle of a lake there is nothing to search on land
        var hasArea = zones.Count > 0 && zones[0].Area.Rings.Count > 0;
        var report = hasArea ? LandWords.Describe(seen, walk!, zones, now, next, set.MaxDistance) : LandWords.Nothing(seen.Place, walk is not null);
        if (WrongClock(input) is { } warning) report = report with { Warnings = [warning, .. report.Warnings] };
        return new(running.Id, running.Version, input, now, now, next, next, hasArea ? "land" : "none", report,
            hasArea ? [.. zones.Select(zone => new AreaView(zone.Id, zone.Distance, zone.Area.Size, [.. zone.Area.Rings.Select(ring => ring.Select(place => new[] { Math.Round(place.Latitude, 6), Math.Round(place.Longitude, 6) }).ToList())]))] : [],
            set.MaxDistance, Handover.Text(input, seen, report, set, now));
    }

    /// <summary>The page takes "30 min ago" from this clock. If it was wrong, nobody knows whether the entry was meant like that.</summary>
    private string? WrongClock(SearchInput input)
    {
        if (input.NotCompared is not { } entered) return null;
        const string check = "Prüfe die Uhrzeit der letzten Sichtung und trage sie neu ein.";
        if (entered.Run != Program) return clock.IsObserved ? $"Beim Eintragen war die Uhr dieses Computers noch nicht geprüft. {check}" : null;
        // Whoever has set it since then, a service or the system: it went on by more than the time that has passed
        var late = clock.Now - entered.Now - (Clock.Steady - entered.Steady);
        return Math.Abs(late) < 90 ? null : $"Beim Eintragen ging die Uhr dieses Computers {(Math.Abs(late) < 5400 ? $"{LandWords.Number(Math.Abs(late) / 60)} min" : $"{LandWords.Number(Math.Abs(late) / 3600, 1)} Stunden")} {(late < 0 ? "vor" : "nach")}. {check}";
    }
}

/// <param name="Problem">Why there is no list, null if there is one.</param>
/// <param name="Notes">What the list does not hold.</param>
/// <param name="Text">For the control centre.</param>
public sealed record RidesView(double Now, TimetableView Timetable, string? Problem, IReadOnlyList<string> Notes, RidesResult? Result, string Text);

/// <summary>Buses and trains that the person can have taken.</summary>
public sealed class RideService(SearchService search, TimetableService timetables, SettingsStore settings)
{
    /// <summary>A vehicle moves on, seconds.</summary>
    private const double Every = 20;
    private readonly Lock gate = new();
    private (string Key, double Time, RidesResult Result)? last;

    public RidesView? View()
    {
        if (search.WithWalk() is not var (view, seen, walk)) return null;
        var status = timetables.View;
        if (view.Kind != "land") return null;
        if (status.State == "none" || status is { State: "loading", LastDay: null })
            return new(view.Now, status, status.State == "none" ? "Ohne Fahrplan gibt es keine Verbindungen. Lade ihn in den Einstellungen." : "Der Fahrplan wird gerade geladen.", [], null, "Bus und Bahn: nicht geprüft, dem Programm fehlt der Fahrplan.");
        var far = settings.Current.StopDistance;
        RidesResult? result;
        lock (gate)
        {
            var key = $"{view.Id}|{view.Version}|{far}|{timetables.Version}|{settings.Current.MaxDistance}";
            if (last is not { } known || known.Key != key || view.Now - known.Time is < 0 or > Every)
            {
                if (timetables.Use(seen.Earliest, view.Now, table => new RideSearch(table, Clock.Germany).Find(walk, seen.Earliest, view.Now, far)) is not { } found) return null;
                last = known = (key, view.Now, found);
            }
            result = known.Result;
        }
        var notes = new List<string>();
        if (!result.IsCovered) notes.Add($"Der Fahrplan reicht nicht für die ganze Zeit seit der letzten Sichtung. Er gilt ab {status.FirstDay} bis {status.LastDay}. Es können Fahrten fehlen.");
        if (view.Now - seen.Earliest > RideSearch.Longest) notes.Add("Gezeigt sind nur Fahrten aus den ersten 24 Stunden nach der letzten Sichtung.");
        return new(view.Now, status, null, notes, result, Handover.Rides(result, notes, far, view.Now));
    }
}

/// <summary>Text for the control centre, to read out or to send.</summary>
public static class Handover
{
    public static string Text(SearchInput input, LastSeen seen, Report report, Settings settings, double now)
    {
        static string Moment(double time) => $"{Clock.Day(time)} {Clock.TimeOfDay(time)}";
        var time = input.Latest - input.Earliest < 60 ? $"{Moment(input.Latest)} Uhr"
            : Clock.Day(input.Earliest) == Clock.Day(input.Latest) ? $"{Clock.Day(input.Latest)} zwischen {Clock.TimeOfDay(input.Earliest)} und {Clock.TimeOfDay(input.Latest)} Uhr" : $"zwischen {Moment(input.Earliest)} Uhr und {Moment(input.Latest)} Uhr";
        return string.Join('\n', new[]
        {
            $"Vermisste Person an Land, Stand {Moment(now)} Uhr{(settings.UnitName == "" ? "" : $", {settings.UnitName}")}",
            $"Gesucht: {seen.What.Name}, {seen.Travel.Name}",
            $"Zuletzt gesehen: {time}, {FormattableString.Invariant($"{input.Place.Latitude:F5}, {input.Place.Longitude:F5}")} (auf {LandWords.Number(input.Radius)} m genau)",
            $"{report.Title}: {report.Value}"
        }.Concat(report.Warnings).Concat(report.Details).Append("Erste Einschätzung nach Statistik, kein amtliches Suchgebiet."));
    }

    public static string NameOf(Vehicle vehicle) => vehicle switch { Vehicle.Bus => "Bus", Vehicle.Tram => "Straßenbahn", Vehicle.Underground => "U-Bahn", Vehicle.Ferry => "Fähre", Vehicle.Train or Vehicle.LongDistance => "Zug", _ => "Linie" };

    /// <summary>"gestern 14:05", today only the time.</summary>
    private static string When(double time, double now) => Clock.Day(time) == Clock.Day(now) ? Clock.TimeOfDay(time) : Clock.Day(time) == Clock.Day(now - 86400) ? $"gestern {Clock.TimeOfDay(time)}" : $"{Clock.Day(time)[..6]} {Clock.TimeOfDay(time)}";

    /// <summary>The first departures are the most likely ones, the last ones the ones that can still run.</summary>
    private static string Times(IReadOnlyList<double> times, double now)
    {
        const int some = 3;
        string List(IEnumerable<double> part) => string.Join(", ", part.Select((time, i) => i > 0 && Clock.Day(time) == Clock.Day(part.ElementAt(i - 1)) ? Clock.TimeOfDay(time) : When(time, now)));
        return times.Count <= 2 * some ? List(times) : $"{List(times.Take(some))} … {List(times.TakeLast(some))} ({times.Count} Fahrten)";
    }

    /// <param name="notes">What the list does not hold. They come first: without them "nothing" would be wrong.</param>
    public static string Rides(RidesResult result, IReadOnlyList<string> notes, double far, double now)
    {
        const int most = 15, mostChanges = 5;
        var lines = new List<string>();
        if (result.Lines.Count == 0) lines.Add(result.IsCovered ? $"Bus und Bahn: Laut Fahrplan fuhr bisher nichts ab, das die Person erreichen konnte (Haltestellen bis {LandWords.Length(far)})." : "Bus und Bahn: unbekannt, der Fahrplan deckt die Zeit nicht ab.");
        else lines.Add($"Bus und Bahn: mögliche Verbindungen laut Fahrplan, Haltestellen bis {LandWords.Length(far)}, Stand {Clock.TimeOfDay(now)} Uhr:");
        lines.AddRange(notes);
        // The same order as on the page and on the map: trains in which the person can be sitting right now are never left out
        var sorted = result.Lines.OrderBy(line => !line.IsRunning).ThenBy(line => line.IsRunning ? Rank(line) : 0).ToList();
        var named = Math.Max(most, sorted.Count(line => line.IsRunning && Rank(line) < 3));
        foreach (var line in sorted.Take(named)) lines.Add($"- {Name(line)}, {Departures(line, now)}{Running(line)}");
        if (sorted.Skip(named).ToList() is { Count: > 0 } left)
            lines.Add($"und {left.Count} weitere Linie{(left.Count == 1 ? "" : "n")}, davon {left.Count(line => line.IsRunning)} noch unterwegs und {left.Count(line => Rank(line) < 2)} mit Zügen.");
        var count = result.Changes.Count + result.Left;
        if (count > 0)
        {
            // Hours later the person has long arrived somewhere: also what does not run any more is told
            lines.Add($"Mit einmal Umsteigen {(count == 1 ? "ist 1 weitere Linie" : $"sind {count} weitere Linien")} möglich, {(result.RunningChanges == 0 ? result.Changes.Any(line => line.Rides.Any(ride => ride.State == RideState.Next)) ? "davon ist gerade keine unterwegs, einige fahren erst noch ab" : "davon ist keine mehr unterwegs" : result.RunningChanges == 1 ? "1 Fahrt ist noch unterwegs" : $"{result.RunningChanges} Fahrten sind noch unterwegs")}. Zum Beispiel:");
            foreach (var line in result.Changes.Take(mostChanges)) lines.Add($"- {Name(line)}, Umstieg aus {line.ChangeFrom}, {Departures(line, now)}{Running(line)}");
            lines.Add("Wer zweimal umsteigt, kommt noch weiter. Das ist nicht gerechnet.");
        }
        lines.Add("Verspätungen und Ausfälle sind nicht berücksichtigt. Umsteigewege: bis 250 m, zu Zügen bis 600 m.");
        return string.Join('\n', lines);
    }

    /// <summary>Trains lead farther and somebody can be asked there. As in lines.ts.</summary>
    private static int Rank(Line line) => line.Vehicle switch { Vehicle.LongDistance => 0, Vehicle.Train => 1, Vehicle.Ferry => 2, _ => 3 };

    private static string Name(Line line) => $"{NameOf(line.Vehicle)} {line.Name} nach {line.To}{(line.Via is null ? "" : $" über {line.Via}")}";

    /// <summary>Every time stands behind the stop where it is true: with it somebody looks for pictures of the camera there.</summary>
    private static string Departures(Line line, double now)
    {
        var left = line.Rides.Where(ride => ride.State != RideState.Next).ToList();
        static string Call(bool onDemand) => onDemand ? " (nur nach Anruf)" : "";
        if (left.Count == 0) return $"{line.Rides[0].From ?? line.From}, nächste Abfahrt {Clock.TimeOfDay(line.Rides[0].Leaves)}{Call(line.Rides[0].OnDemand)}";
        return string.Join("; ", left.GroupBy(ride => (Stop: ride.From ?? line.From, ride.OnDemand)).Select(stop => $"{stop.Key.Stop}, ab {Times([.. stop.Select(ride => ride.Leaves).Order()], now)}{Call(stop.Key.OnDemand)}"));
    }

    private static string Running(Line line)
    {
        var on = line.Rides.Where(ride => ride.State == RideState.Running).Select(ride => $"{Clock.TimeOfDay(ride.NextAt!.Value)} {ride.NextStop}").ToList();
        return on.Count > 0 ? $". Noch unterwegs, nächster Halt: {string.Join("; ", on)}" : "";
    }
}
