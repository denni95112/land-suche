using System.IO.MemoryMappedFiles;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace LandSearch.Core;

public enum Vehicle { Bus, Tram, Underground, Train, LongDistance, Ferry, Other }

/// <summary>A stop of a pattern. Times are whole minutes after the start of the trip.</summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public readonly record struct Call(int Stop, ushort Arrival, ushort Departure, int Flags)
{
    public const int NoEntry = 1, NoExit = 2, OnDemand = 4;
    public bool CanEnter => (Flags & NoEntry) == 0;
    public bool CanLeave => (Flags & NoExit) == 0;
}

/// <summary>Many trips share the same stops and times, only their start differs.</summary>
/// <param name="Start">Minutes after the begin of the day of operation, can be more than 24 hours.</param>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public readonly record struct Trip(int Start, int Route, int Service);

/// <summary>This pattern calls here, as its so many-th stop.</summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public readonly record struct Visit(int Pattern, int Position);

[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal readonly record struct StopRow(float Latitude, float Longitude, int Name, int Station, int FirstVisit);

[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal readonly record struct RouteRow(int Name, int Vehicle);

[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal readonly record struct PatternRow(int FirstCall, int FirstTrip);

[StructLayout(LayoutKind.Sequential, Pack = 8)]
internal struct Header
{
    public long Magic;
    public int FirstDay, Days; // day number of DateOnly, length of the timetable
    public double BuiltAt;
    public int Stops, Routes, Patterns, Calls, Trips, Visits, Services, Text;
}

public readonly record struct Stop(int Id, string Name, GeoPoint Place, int Station);

/// <summary>
/// Timetable of all buses and trains in Germany, made by <see cref="TimetableBuilder"/>. The file stays on the disk and only the
/// needed parts are read, so that it also fits on a small computer.
/// </summary>
public sealed unsafe class Timetable : IDisposable
{
    internal const long Magic = 0x31304F5244_4E414C;
    private const double CellNorth = 0.01, CellEast = 0.015;

    private readonly MemoryMappedFile file;
    private readonly MemoryMappedViewAccessor view;
    private readonly byte* data;
    private readonly Header header;
    private readonly long[] offsets = new long[9];
    private readonly Dictionary<(int, int), List<int>> grid = [];

    public Timetable(string path)
    {
        file = MemoryMappedFile.CreateFromFile(path, FileMode.Open, null, 0, MemoryMappedFileAccess.Read);
        view = file.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
        view.SafeMemoryMappedViewHandle.AcquirePointer(ref data);
        trains = [];
        var length = new FileInfo(path).Length;
        if (length < sizeof(Header) || (header = *(Header*)data).Magic != Magic)
        {
            Dispose();
            throw new InvalidDataException("Fahrplan");
        }
        // One more stop and pattern than there are: the end of the last one
        long[] sizes = [sizeof(Header), (header.Stops + 1L) * sizeof(StopRow), (long)header.Routes * sizeof(RouteRow), (header.Patterns + 1L) * sizeof(PatternRow), (long)header.Calls * sizeof(Call),
            (long)header.Trips * sizeof(Trip), (long)header.Visits * sizeof(Visit), header.Services * 8L, header.Text];
        for (var i = 1; i < offsets.Length; i++) offsets[i] = offsets[i - 1] + (sizes[i - 1] + 7) / 8 * 8;
        if (length < offsets[^1] + header.Text)
        {
            Dispose();
            throw new InvalidDataException("Fahrplan");
        }
        trains = new byte[header.Stops];
        for (var i = 0; i < header.Stops; i++)
        {
            var stop = StopRows[i];
            if (StopRows[i + 1].FirstVisit == stop.FirstVisit) continue;
            var cell = Cell(stop.Latitude, stop.Longitude);
            if (!grid.TryGetValue(cell, out var list)) grid[cell] = list = [];
            list.Add(i);
        }
    }

    private ReadOnlySpan<T> Part<T>(int part, int count) where T : unmanaged => new(data + offsets[part], count);
    private ReadOnlySpan<StopRow> StopRows => Part<StopRow>(1, header.Stops + 1);
    private ReadOnlySpan<RouteRow> Routes => Part<RouteRow>(2, header.Routes);
    private ReadOnlySpan<PatternRow> Patterns => Part<PatternRow>(3, header.Patterns + 1);
    private ReadOnlySpan<ulong> Services => Part<ulong>(7, header.Services);

    private string Text(int at)
    {
        var text = data + offsets[8] + at;
        return Encoding.UTF8.GetString(text + 2, *(ushort*)text);
    }

    public DateOnly FirstDay => DateOnly.FromDayNumber(header.FirstDay);
    public DateOnly LastDay => DateOnly.FromDayNumber(header.FirstDay + header.Days - 1);
    /// <summary>Seconds since 1970.</summary>
    public double BuiltAt => header.BuiltAt;
    public int TripCount => header.Trips;
    public int StopCount => header.Stops;

    public Stop StopAt(int id) => StopRows[id] is var row ? new(id, Text(row.Name), new(row.Latitude, row.Longitude), row.Station) : default;
    public int StationOf(int stop) => StopRows[stop].Station;
    public (string Name, Vehicle Vehicle) RouteAt(int id) => (Text(Routes[id].Name), (Vehicle)Routes[id].Vehicle);
    public ReadOnlySpan<Call> CallsOf(int pattern) => Part<Call>(4, header.Calls)[Patterns[pattern].FirstCall..Patterns[pattern + 1].FirstCall];
    /// <summary>The earliest start first.</summary>
    public ReadOnlySpan<Trip> TripsOf(int pattern) => Part<Trip>(5, header.Trips)[Patterns[pattern].FirstTrip..Patterns[pattern + 1].FirstTrip];
    public int FirstTripOf(int pattern) => Patterns[pattern].FirstTrip;
    public ReadOnlySpan<Visit> VisitsAt(int stop) => Part<Visit>(6, header.Visits)[StopRows[stop].FirstVisit..StopRows[stop + 1].FirstVisit];
    public bool Runs(int service, DateOnly day) => day.DayNumber - header.FirstDay is >= 0 and < 64 and var i && (Services[service] >> i & 1) != 0;

    private static (int, int) Cell(double latitude, double longitude) => ((int)Math.Floor(latitude / CellNorth), (int)Math.Floor(longitude / CellEast));

    /// <summary>Stops at which something calls, within this distance.</summary>
    public IEnumerable<(int Stop, double Metres)> Near(GeoPoint place, double metres)
    {
        var north = metres / 111195;
        var east = north / Math.Cos(place.Latitude * Math.PI / 180);
        var (fromRow, fromColumn) = Cell(place.Latitude - north, place.Longitude - east);
        var (toRow, toColumn) = Cell(place.Latitude + north, place.Longitude + east);
        for (var row = fromRow; row <= toRow; row++)
            for (var column = fromColumn; column <= toColumn; column++)
                foreach (var stop in grid.GetValueOrDefault((row, column)) ?? [])
                {
                    var distance = PlaceOf(stop).DistanceTo(place);
                    if (distance <= metres) yield return (stop, distance);
                }
    }

    public GeoPoint PlaceOf(int stop) => new(StopRows[stop].Latitude, StopRows[stop].Longitude);

    /// <summary>Everybody calls it differently.</summary>
    private static readonly string[] StationWords = ["bahnhof", "bhf", "bf", "hbf", "hauptbahnhof"];

    /// <summary>Stations whose name holds all these words. Finds a town without any connection.</summary>
    public IReadOnlyList<Stop> Search(string text, int most)
    {
        var words = text.Split([' ', ',', '-', '/', '(', ')', '.'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0 || text.Trim().Length < 3) return [];
        var found = new List<(Stop Stop, int Rank)>();
        for (var i = 0; i < header.Stops; i++)
        {
            if (StopRows[i].Station != i) continue;
            var name = Text(StopRows[i].Name);
            if (!words.All(word => name.Contains(word, StringComparison.OrdinalIgnoreCase) || StationWords.Contains(word.ToLowerInvariant()) && StationWords.Any(other => name.Contains(other, StringComparison.OrdinalIgnoreCase)))) continue;
            // "Norden" is the town and not Nordenham
            var isWhole = name.StartsWith(words[0], StringComparison.OrdinalIgnoreCase) && (name.Length == words[0].Length || !char.IsLetter(name[words[0].Length]));
            found.Add((StopAt(i), isWhole ? 0 : name.StartsWith(words[0], StringComparison.OrdinalIgnoreCase) ? 1 : 2));
        }
        var result = new List<Stop>();
        foreach (var (stop, _) in found.OrderBy(item => item.Rank).ThenBy(item => item.Rank > 0 || !HasTrains(item.Stop.Place)).ThenBy(item => item.Stop.Name.Length).ThenBy(item => item.Stop.Name, StringComparer.Ordinal))
        {
            // The same name far away is another town
            if (result.Any(other => other.Name == stop.Name && other.Place.DistanceTo(stop.Place) < 3000)) continue;
            result.Add(stop);
            if (result.Count == most) break;
        }
        return result;
    }

    /// <summary>0: not known yet, 1: no, 2: yes.</summary>
    private readonly byte[] trains;

    public bool IsTrain(int stop)
    {
        if (trains[stop] == 0) trains[stop] = FindTrain(stop) ? (byte)2 : (byte)1;
        return trains[stop] == 2;
    }

    private bool FindTrain(int stop)
    {
        foreach (var visit in VisitsAt(stop))
            foreach (var trip in TripsOf(visit.Pattern))
                if ((Vehicle)Routes[trip.Route].Vehicle is Vehicle.Train or Vehicle.LongDistance) return true;
        return false;
    }

    /// <summary>Do trains stop here?</summary>
    public bool HasTrains(GeoPoint place) => Near(place, 200).Any(at => IsTrain(at.Stop));

    /// <summary>The nearest station with trains, to tell apart two places with the same name.</summary>
    public string? StationNear(GeoPoint place)
    {
        foreach (var metres in new[] { 5000.0, 15000, 40000 })
            foreach (var (stop, _) in Near(place, metres).OrderBy(at => at.Metres))
                if (IsTrain(stop)) return StopAt(StationOf(stop)).Name;
        return null;
    }

    public void Dispose()
    {
        view.SafeMemoryMappedViewHandle.ReleasePointer();
        view.Dispose();
        file.Dispose();
    }
}
