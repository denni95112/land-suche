namespace LandSearch.Core;

/// <summary>Running: on the way according to the timetable, and the person can be in it. Over: it has reached its last stop. Next: it only leaves after now.</summary>
public enum RideState { Running, Next, Over }

/// <param name="Minute">Arrival after the departure at the first stop of the way.</param>
public sealed record WayStop(string Name, GeoPoint Place, int Minute);

/// <summary>One bus or train that the person can have taken.</summary>
/// <param name="Id">Two rides of a line can begin in the same minute at different stops.</param>
/// <param name="Way">Number of its way in the line.</param>
/// <param name="Start">Departure at the first stop of its way, there the person can get on at the earliest. Seconds since 1970.</param>
/// <param name="Leaves">Departure at the nearest stop where the person can have got on.</param>
/// <param name="From">This stop, only if it is another one than that of the line.</param>
/// <param name="ChangeFrom">Line with which the person came to the first stop, null: on foot.</param>
/// <param name="Between">Where it is now according to the timetable, only while it runs.</param>
/// <param name="NextStop">There somebody can wait for it.</param>
/// <param name="OnDemand">It only comes after a call.</param>
public sealed record Ride(int Id, int Way, double Start, double Leaves, double Ends, RideState State, string? From, string? ChangeFrom, GeoPoint? Between, string? NextStop, double? NextAt, bool OnDemand);

/// <summary>All rides of a line on the same way to the same destination.</summary>
/// <param name="Id">Stays the same as long as the last known place and its time stay the same.</param>
/// <param name="Via">Tells apart two ways to the same destination, null if there is only one.</param>
/// <param name="Metres">To the stop as the crow flies.</param>
/// <param name="Walk">Seconds to the stop at least, 0 after a change.</param>
/// <param name="ChangeFrom">Null: directly. Otherwise the line with which the person came here.</param>
/// <param name="OnDemand">All of its rides only come after a call.</param>
/// <param name="Rides">The earliest first.</param>
/// <param name="Ways">The first one is the longest and holds all stops of the others.</param>
/// <param name="Reached">Last stop of the first way that the person can have reached by now, 0: none.</param>
public sealed record Line(string Id, string Name, Vehicle Vehicle, string To, string? Via, string From, GeoPoint Place, double Metres, double Walk, string? ChangeFrom, bool OnDemand, IReadOnlyList<Ride> Rides, IReadOnlyList<IReadOnlyList<WayStop>> Ways, int Reached)
{
    public bool IsRunning => Rides.Any(ride => ride.State == RideState.Running);
}

/// <param name="Id">Station.</param>
/// <param name="Lines">Names of all lines that the person can have taken there.</param>
public sealed record NearStop(int Id, string Name, GeoPoint Place, double Metres, double Walk, IReadOnlyList<string> Lines);

/// <param name="Lines">Directly from a stop near the last known place.</param>
/// <param name="Changes">With one change. What still runs comes first, trains before buses.</param>
/// <param name="Left">Lines with a change that are not named, because there are too many.</param>
/// <param name="RunningChanges">Rides after a change that are still on the way, also those that are not named.</param>
/// <param name="IsCovered">The timetable holds all these days.</param>
public sealed record RidesResult(IReadOnlyList<NearStop> Stops, IReadOnlyList<Line> Lines, IReadOnlyList<Line> Changes, int Left, int RunningChanges, bool IsCovered);

/// <summary>Which buses and trains can a missing person have taken?</summary>
public sealed class RideSearch(Timetable timetable, TimeZoneInfo zone)
{
    /// <summary>A bus can be late, and whoever comes too late for the timetable still catches it, seconds.</summary>
    public const double Late = 600;
    /// <summary>Whoever waits at a stop can still be met there, seconds.</summary>
    public const double Ahead = 1800;
    private const double Changing = 120; // seconds
    private const double ChangingDistance = 250; // metres
    /// <summary>From the underground to the platform of a main station it can be far, metres.</summary>
    private const double ChangingToTrain = 600;
    private const double ChangingSpeed = 1.5;
    /// <summary>After this time nobody can list all trains any more, seconds.</summary>
    public const double Longest = 86400;
    /// <summary>A night train that has begun the day before still calls in the morning, seconds.</summary>
    private const double Night = 86400;

    /// <summary>A place where the person can get on.</summary>
    /// <param name="Ready">Earliest time, seconds since 1970.</param>
    private readonly record struct Entry(int Stop, double Ready, double Metres, double Walk, string? ChangeFrom);

    /// <param name="First">First position in the trip at which the person can get on. It does not depend on the present time.</param>
    /// <param name="Begin">Of the trip.</param>
    private readonly record struct Found(int Pattern, int First, int Trip, int Day, double Begin, int Route);

    private sealed class Group
    {
        public required string Name, To;
        public required Vehicle Vehicle;
        public string? Via;
        /// <summary>Pattern and first position, the longest first.</summary>
        public List<(int Pattern, int First)> Ways { get; } = [];
        public List<Found> Rides { get; } = [];
    }

    /// <summary>Begin of a day of operation: twelve hours before noon, so that it is right on the days on which the clock is changed.</summary>
    public double Begin(DateOnly day)
    {
        var noon = day.ToDateTime(new TimeOnly(12, 0));
        return new DateTimeOffset(noon, zone.GetUtcOffset(noon)).ToUnixTimeSeconds() - 43200;
    }

    private DateOnly DayOf(double time) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds((long)(time * 1000)), zone).DateTime);

    /// <summary>Does the timetable hold these days?</summary>
    public bool Covers(double from, double to) => DayOf(from) >= timetable.FirstDay && DayOf(to) <= timetable.LastDay;

    /// <summary>Does it hold everything that a search needs, also the rides that have begun the day before?</summary>
    public bool CoversSearch(double earliest, double now) => Covers(earliest - Night, Math.Min(now, earliest + Longest));

    /// <param name="earliest">The person can have left the place from this time on.</param>
    /// <param name="farthest">Farthest stop, metres.</param>
    public RidesResult Find(Walk walk, double earliest, double now, double farthest, int mostChanges = 40, CancellationToken stop = default)
    {
        // Rides after the first day are not listed any more, but the ones before can still be on the way
        var until = Math.Min(now + Ahead, earliest + Longest);
        // Before the day before yesterday nothing runs any more that has begun then
        var days = new List<double>();
        for (var day = DayOf(earliest).AddDays(-2); day <= DayOf(until); day = day.AddDays(1)) days.Add(Begin(day));
        var firstDay = DayOf(earliest).AddDays(-2);

        var entries = new Dictionary<int, Entry>();
        foreach (var (id, metres) in timetable.Near(walk.Place, farthest + walk.Radius))
            if (walk.To(timetable.PlaceOf(id)) is { } seconds) entries[id] = new(id, earliest + seconds, Math.Max(0, metres - walk.Radius), seconds, null);
        var served = new Dictionary<int, HashSet<string>>();
        var direct = Collect(entries, firstDay, days, until, served, stop);
        var lines = Lines(direct).Select(group => View(group, entries, now))
            .OrderBy(line => line.Rides.All(ride => ride.State == RideState.Next)).ThenBy(line => line.Walk).ThenBy(line => line.Vehicle == Vehicle.Bus).ThenBy(line => line.Rides[0].Leaves).ToList();

        // ---- One change ----
        var reached = new Dictionary<int, (double Time, string Line)>();
        foreach (var ride in direct.Values)
        {
            var calls = timetable.CallsOf(ride.Pattern);
            for (var k = ride.First + 1; k < calls.Length; k++)
            {
                var time = ride.Begin + calls[k].Arrival * 60.0;
                if (time > until) break;
                if (calls[k].CanLeave && (!reached.TryGetValue(calls[k].Stop, out var known) || time < known.Time)) reached[calls[k].Stop] = (time, timetable.RouteAt(ride.Route).Name);
            }
        }
        var after = new Dictionary<int, Entry>();
        foreach (var (id, (time, line)) in reached)
            foreach (var (other, metres) in timetable.Near(timetable.PlaceOf(id), ChangingToTrain))
            {
                if (metres > ChangingDistance && !timetable.IsTrain(id) && !timetable.IsTrain(other)) continue;
                var at = time + Changing + (other == id ? 0 : metres / ChangingSpeed);
                // Also at a stop that can be reached on foot, if the bus is there sooner
                if (entries.TryGetValue(other, out var onFoot) && onFoot.Ready <= at) continue;
                if (!after.TryGetValue(other, out var known) || at < known.Ready) after[other] = new(other, at, 0, 0, line);
            }
        var changed = Collect(after, firstDay, days, until, null, stop);
        // What can be taken directly is already in the list. The part before that is only told if the person can get off there and nobody
        // would find this stop otherwise, or if somebody can be sitting in it right now
        foreach (var (key, ride) in direct)
        {
            if (!changed.TryGetValue(key, out var second)) continue;
            var isNeeded = second.First < ride.First && Start(ride) > now && Start(second) <= now;
            var calls = timetable.CallsOf(ride.Pattern);
            for (var k = second.First + 1; k < ride.First && !isNeeded; k++)
                isNeeded = calls[k].CanLeave && !timetable.Near(timetable.PlaceOf(calls[k].Stop), SamePlace).Any(at => reached.ContainsKey(at.Stop) || entries.ContainsKey(at.Stop));
            if (!isNeeded) changed.Remove(key);
        }
        bool Runs(Found ride)
        {
            var calls = timetable.CallsOf(ride.Pattern);
            return ride.Begin + calls[ride.First].Departure * 60.0 <= now && ride.Begin + calls[^1].Arrival * 60.0 > now;
        }
        // Trains lead farther away and are the ones where somebody can be asked
        var changes = Lines(changed).OrderBy(group => !group.Rides.Any(Runs)).ThenBy(group => group.Vehicle switch { Vehicle.LongDistance => 0, Vehicle.Train => 1, Vehicle.Ferry => 1, _ => 2 }).ThenBy(group => Start(group.Rides[0])).ToList();

        var stops = entries.Values.GroupBy(entry => timetable.StationOf(entry.Stop)).Select(station =>
        {
            var first = station.MinBy(entry => entry.Walk);
            return new NearStop(station.Key, timetable.StopAt(station.Key).Name, timetable.PlaceOf(first.Stop), first.Metres, first.Walk, [.. (served.GetValueOrDefault(station.Key) ?? []).OrderBy(name => name.Length).ThenBy(name => name, StringComparer.Ordinal)]);
        }).OrderBy(at => at.Walk).ToList();
        return new(stops, lines, [.. changes.Take(mostChanges).Select(group => View(group, after, now))], Math.Max(0, changes.Count - mostChanges), changes.Sum(group => group.Rides.Count(Runs)), CoversSearch(earliest, now));
    }

    private double Start(Found ride) => ride.Begin + timetable.CallsOf(ride.Pattern)[ride.First].Departure * 60.0;

    /// <summary>Every ride on which the person can have got, with the first stop where this is possible.</summary>
    /// <param name="served">Lines by station.</param>
    private Dictionary<(int Trip, int Day), Found> Collect(Dictionary<int, Entry> entries, DateOnly firstDay, List<double> days, double until, Dictionary<int, HashSet<string>>? served, CancellationToken stop)
    {
        var found = new Dictionary<(int, int), Found>();
        foreach (var entry in entries.Values)
        {
            stop.ThrowIfCancellationRequested();
            foreach (var visit in timetable.VisitsAt(entry.Stop))
            {
                var calls = timetable.CallsOf(visit.Pattern);
                var call = calls[visit.Position];
                if (visit.Position == calls.Length - 1 || !call.CanEnter) continue;
                var trips = timetable.TripsOf(visit.Pattern);
                var firstTrip = timetable.FirstTripOf(visit.Pattern);
                for (var day = 0; day < days.Count; day++)
                {
                    var from = (entry.Ready - Late - days[day]) / 60 - call.Departure;
                    var to = (until - days[day]) / 60 - call.Departure;
                    if (to < 0) continue;
                    // The trips are sorted by their start
                    var (low, high) = (0, trips.Length);
                    while (low < high)
                    {
                        var middle = (low + high) / 2;
                        if (trips[middle].Start < from) low = middle + 1; else high = middle;
                    }
                    for (var i = low; i < trips.Length && trips[i].Start <= to; i++)
                    {
                        var trip = trips[i];
                        if (!timetable.Runs(trip.Service, firstDay.AddDays(day))) continue;
                        if (served is not null)
                        {
                            var station = timetable.StationOf(entry.Stop);
                            if (!served.TryGetValue(station, out var names)) served[station] = names = [];
                            names.Add(timetable.RouteAt(trip.Route).Name);
                        }
                        var key = (firstTrip + i, day);
                        if (!found.TryGetValue(key, out var known) || visit.Position < known.First) found[key] = new(visit.Pattern, visit.Position, firstTrip + i, day, days[day] + trip.Start * 60.0, trip.Route);
                    }
                }
            }
        }
        return found;
    }

    /// <summary>
    /// Rides with the same name and destination are one line only if the longest way holds every stop of the others. A ring line runs in
    /// both directions, trains are parted on the way, and some buses make a detour through a village: nothing of this may be hidden.
    /// </summary>
    private List<Group> Lines(Dictionary<(int, int), Found> found)
    {
        var groups = new List<Group>();
        // Two operators write the same train as "IC 56" and "IC56"
        foreach (var same in found.Values.GroupBy(ride => (Name: timetable.RouteAt(ride.Route).Name.Replace(" ", ""), To: timetable.StopAt(timetable.CallsOf(ride.Pattern)[^1].Stop).Name, timetable.RouteAt(ride.Route).Vehicle)))
        {
            var parts = new List<Group>();
            foreach (var way in same.GroupBy(ride => (ride.Pattern, ride.First)).OrderByDescending(way => timetable.CallsOf(way.Key.Pattern).Length - way.Key.First).ThenBy(way => way.Key.Pattern).ThenBy(way => way.Key.First))
            {
                var part = parts.FirstOrDefault(part => Match(part.Ways[0], way.Key) is not null);
                if (part is null) parts.Add(part = new() { Name = timetable.RouteAt(way.First().Route).Name, To = same.Key.To, Vehicle = same.Key.Vehicle });
                part.Ways.Add(way.Key);
                part.Rides.AddRange(way);
            }
            foreach (var part in parts)
            {
                // The same ride can stand in the data twice, once for each operator. Of these the one with more stops stays
                var kept = new List<Found>();
                foreach (var ride in part.Rides.OrderBy(Start).ThenByDescending(ride => timetable.CallsOf(ride.Pattern).Length - ride.First).ThenBy(ride => ride.Trip))
                    if (!kept.Any(other => Math.Abs(Start(other) - Start(ride)) < 30 && Math.Abs(End(other) - End(ride)) < 300 && timetable.PlaceOf(timetable.CallsOf(other.Pattern)[other.First].Stop).DistanceTo(timetable.PlaceOf(timetable.CallsOf(ride.Pattern)[ride.First].Stop)) < SamePlace)) kept.Add(ride);
                part.Rides.Clear();
                part.Rides.AddRange(kept);
                if (parts.Count > 1)
                {
                    // A stop in the middle that no other way has
                    var others = parts.Where(other => other != part).SelectMany(other => Places(other.Ways[0])).ToList();
                    var calls = timetable.CallsOf(part.Ways[0].Pattern)[part.Ways[0].First..].ToArray();
                    var own = calls.Skip(1).SkipLast(1).Where(call => !others.Any(other => IsSame(other, timetable.PlaceOf(call.Stop)))).ToList();
                    if (own.Count > 0) part.Via = timetable.StopAt(own[own.Count / 2].Stop).Name;
                }
            }
            groups.AddRange(parts);
        }
        return groups;
    }

    private double End(Found ride) => ride.Begin + timetable.CallsOf(ride.Pattern)[^1].Arrival * 60.0;

    /// <summary>Two platforms of a stop, or the same stop in the data of two operators, metres.</summary>
    private const double SamePlace = 300;

    /// <summary>Quick, it is asked millions of times.</summary>
    private static bool IsSame(GeoPoint a, GeoPoint b)
    {
        var (north, east) = ((a.Latitude - b.Latitude) * 111195, (a.Longitude - b.Longitude) * 69500);
        return north * north + east * east < SamePlace * SamePlace;
    }

    private GeoPoint[] Places((int Pattern, int First) way)
    {
        var calls = timetable.CallsOf(way.Pattern)[way.First..];
        var places = new GeoPoint[calls.Length];
        for (var i = 0; i < places.Length; i++) places[i] = timetable.PlaceOf(calls[i].Stop);
        return places;
    }

    /// <summary>Where the stops of the shorter way lie on the longer one, in the same order.</summary>
    /// <returns>Null: at least one of them is not on it.</returns>
    private int[]? Match((int Pattern, int First) longer, (int Pattern, int First) shorter)
    {
        if (longer.Pattern == shorter.Pattern) return [.. Enumerable.Range(shorter.First - longer.First, timetable.CallsOf(shorter.Pattern).Length - shorter.First)];
        var (all, few) = (Places(longer), Places(shorter));
        var result = new int[few.Length];
        // Both end at the destination, so from there. Each stop as late as possible leaves the most room for the ones before
        for (int i = few.Length - 1, k = all.Length - 1; i >= 0; i--, k--)
        {
            while (k >= 0 && !IsSame(all[k], few[i])) k--;
            if (k < 0) return null;
            result[i] = k;
        }
        return result;
    }

    private Line View(Group group, Dictionary<int, Entry> entries, double now)
    {
        // Where the person gets on: the nearest stop that the bus has left already, otherwise the nearest one at all
        (Found Ride, int Position, Entry Entry) Board(Found ride)
        {
            var calls = timetable.CallsOf(ride.Pattern);
            (int Position, Entry Entry, bool HasLeft)? best = null;
            for (var i = ride.First; i < calls.Length - 1; i++)
            {
                if (!calls[i].CanEnter || !entries.TryGetValue(calls[i].Stop, out var entry)) continue;
                var leaves = ride.Begin + calls[i].Departure * 60.0;
                if (leaves + Late < entry.Ready - 1) continue; // the search has counted in minutes
                var hasLeft = leaves <= now;
                if (best is null || hasLeft == best.Value.HasLeft && entry.Walk < best.Value.Entry.Walk) best = (i, entry, hasLeft);
            }
            return (ride, best!.Value.Position, best.Value.Entry);
        }
        var rides = group.Rides.Select(Board).ToList();
        var named = rides.MinBy(ride => (ride.Entry.Walk, ride.Ride.Begin));
        var at = timetable.StopAt(named.Entry.Stop);
        var station = timetable.StationOf(at.Id);

        // Only what is still used after the double rides are gone
        var ways = group.Ways.Where((way, i) => i == 0 || group.Rides.Any(ride => (ride.Pattern, ride.First) == way)).ToList();
        var views = ways.Select(way =>
        {
            var calls = timetable.CallsOf(way.Pattern);
            var list = new List<WayStop>();
            for (var i = way.First; i < calls.Length; i++) list.Add(new(timetable.StopAt(calls[i].Stop).Name, timetable.PlaceOf(calls[i].Stop), i == way.First ? 0 : calls[i].Arrival - calls[way.First].Departure));
            return (IReadOnlyList<WayStop>)list;
        }).ToList();
        var reached = 0;
        var result = new List<Ride>();
        foreach (var (ride, position, entry) in rides)
        {
            var way = ways.IndexOf((ride.Pattern, ride.First));
            var start = Start(ride);
            var last = views[way].Count - 1;
            while (last > 0 && start + views[way][last].Minute * 60.0 > now) last--;
            if (last > 0) reached = Math.Max(reached, Match(ways[0], ways[way]) is { } match ? match[last] : 0);
            result.Add(View(ride, way, position, timetable.StationOf(entry.Stop) == station ? null : timetable.StopAt(entry.Stop).Name, entries[timetable.CallsOf(ride.Pattern)[ride.First].Stop].ChangeFrom, now));
        }
        var first = group.Rides[0];
        return new($"{(named.Entry.ChangeFrom is null ? "" : "+")}{group.Vehicle}|{group.Name}|{group.To}|{first.Trip}", group.Name, group.Vehicle, group.To, group.Via, at.Name, at.Place, named.Entry.Metres, named.Entry.Walk, named.Entry.ChangeFrom,
            group.Rides.All(IsOnDemand), result, views, reached);
    }

    private bool IsOnDemand(Found ride) => (timetable.CallsOf(ride.Pattern)[ride.First].Flags & Call.OnDemand) != 0;

    private Ride View(Found ride, int way, int position, string? from, string? changeFrom, double now)
    {
        var calls = timetable.CallsOf(ride.Pattern);
        var (start, leaves, ends) = (Start(ride), ride.Begin + calls[position].Departure * 60.0, End(ride));
        if (start > now) return new(ride.Trip * 4 + ride.Day, way, start, leaves, ends, RideState.Next, from, changeFrom, null, null, null, IsOnDemand(ride));
        for (var i = ride.First + 1; i < calls.Length; i++)
        {
            var arrives = ride.Begin + calls[i].Arrival * 60.0;
            if (arrives <= now) continue;
            var left = ride.Begin + calls[i - 1].Departure * 60.0;
            var part = arrives <= left ? 0 : Math.Clamp((now - left) / (arrives - left), 0, 1);
            var (a, b) = (timetable.PlaceOf(calls[i - 1].Stop), timetable.PlaceOf(calls[i].Stop));
            return new(ride.Trip * 4 + ride.Day, way, start, leaves, ends, RideState.Running, from, changeFrom, new(a.Latitude + (b.Latitude - a.Latitude) * part, a.Longitude + (b.Longitude - a.Longitude) * part), timetable.StopAt(calls[i].Stop).Name, arrives, IsOnDemand(ride));
        }
        return new(ride.Trip * 4 + ride.Day, way, start, leaves, ends, RideState.Over, from, changeFrom, null, null, null, IsOnDemand(ride));
    }
}
