using System.Globalization;
using System.IO.Compression;
using LandSearch.Core;

namespace LandSearch.Server;

/// <summary>A made-up drone and made-up buses near Aurich. Nothing leaves the computer.</summary>
public sealed class Demo(Clock clock) : IUavBos, ITimetableSource
{
    public static readonly GeoPoint Home = new(53.4655, 7.5215);
    private readonly double begin = clock.Now;

    public bool IsConfigured => true;
    public Task<IReadOnlyList<Drone>> Drones(CancellationToken stop) => Task.FromResult<IReadOnlyList<Drone>>([new("demo-1", "Drohne 1", "Matrice 30T")]);

    public Task<RawSample?> Latest(string device, CancellationToken stop)
    {
        // There and back in lines
        var along = (clock.Now - begin) * 8;
        var row = (int)(along / 600) % 12;
        var place = Home.Move((row % 2 == 0 ? along % 600 : 600 - along % 600) - 300, row * 40 - 240);
        return Task.FromResult<RawSample?>(new(clock.Now - 1, 78, place.Latitude, place.Longitude, 50));
    }

    public Task<IReadOnlyList<RawSample>> History(string device, double from, double to, CancellationToken stop) => Task.FromResult<IReadOnlyList<RawSample>>([]);
    public Task<IReadOnlyList<Mission>> Missions(CancellationToken stop) => Task.FromResult<IReadOnlyList<Mission>>([new("11111111-1111-4111-8111-111111111111", "Übung Personensuche, Musterstadt")]);
    public Task<IReadOnlyList<string>> Draw(string mission, IReadOnlyList<Shape> shapes, string description, CancellationToken stop) => Task.FromResult<IReadOnlyList<string>>([.. shapes.Select((_, i) => $"demo-{i}")]);
    public Task<IReadOnlyList<string>> Find(string mission, string mark, CancellationToken stop) => Task.FromResult<IReadOnlyList<string>>([]);
    public Task Remove(string mission, string element, CancellationToken stop) => Task.CompletedTask;

    // ---- Timetable ----
    public bool IsFree => true;

    public Task Load(string path, IProgress<double> progress, CancellationToken stop)
    {
        using var file = File.Create(path);
        Write(file, DateOnly.FromDateTime(Clock.Date(clock.Now).UtcDateTime));
        return Task.CompletedTask;
    }

    /// <param name="before">So many days before today it begins.</param>
    /// <summary>Two buses and a train that meets one of them, around the clock.</summary>
    public static void Write(Stream target, DateOnly today, int before = 7)
    {
        (string Id, string Name, double East, double North)[] stops =
        [
            ("a", "Musterdorf, Schule", 250, -150), ("b", "Musterdorf, Kirche", 900, 200), ("c", "Musterhausen, Markt", 4200, 1500), ("d", "Musterstadt, Bahnhof", 9500, 3200), ("e", "Musterdorf, Am Wald", -700, 350),
            ("f", "Musterfehn, Brücke", -5200, -2600), ("g", "Musterfehn, Hafen", -8800, -5000), ("h", "Musterstadt Hbf", 9560, 3240), ("i", "Beispielstadt Hbf", 31000, 21000), ("j", "Musterburg Hbf", 62000, 20000)
        ];
        // Name, type, minutes between two rides, first minute of the day, stops with their minutes
        (string Name, int Type, int Every, int First, (string Stop, int Minute)[] Way)[] lines =
        [
            ("901", 3, 20, 4, [("e", 0), ("a", 3), ("b", 5), ("c", 13), ("d", 26)]), ("901", 3, 20, 9, [("d", 0), ("c", 13), ("b", 21), ("a", 23), ("e", 26)]),
            ("902", 3, 60, 27, [("a", 0), ("e", 4), ("f", 15), ("g", 24)]), ("RE 90", 2, 30, 12, [("h", 0), ("i", 24), ("j", 51)])
        ];
        using var zip = new ZipArchive(target, ZipArchiveMode.Create, leaveOpen: true);
        void File(string name, IEnumerable<string> rows)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open());
            foreach (var row in rows) writer.Write(row + "\n");
        }
        static string Time(int minutes) => $"{minutes / 60:D2}:{minutes % 60:D2}:00";
        File("stops.txt", ["stop_id,stop_name,stop_lat,stop_lon", .. stops.Select(stop => (stop, Place: Home.Move(stop.East, stop.North))).Select(at => string.Create(CultureInfo.InvariantCulture, $"{at.stop.Id},\"{at.stop.Name}\",{at.Place.Latitude:F6},{at.Place.Longitude:F6}"))]);
        File("routes.txt", ["route_id,route_short_name,route_type", .. lines.Select((line, i) => $"r{i},{line.Name},{line.Type}")]);
        File("calendar.txt", ["service_id,monday,tuesday,wednesday,thursday,friday,saturday,sunday,start_date,end_date", $"always,1,1,1,1,1,1,1,{today.AddDays(-before):yyyyMMdd},{today.AddDays(50):yyyyMMdd}"]);
        var trips = lines.SelectMany((line, i) => Enumerable.Range(0, 1440 / line.Every).Select(k => (Id: $"t{i}-{k}", Route: i, line.Way, Start: line.First + k * line.Every))).ToList();
        File("trips.txt", ["trip_id,route_id,service_id", .. trips.Select(trip => $"{trip.Id},r{trip.Route},always")]);
        File("stop_times.txt", ["trip_id,arrival_time,departure_time,stop_id,stop_sequence", .. trips.SelectMany(trip => trip.Way.Select((call, i) => $"{trip.Id},{Time(trip.Start + call.Minute)},{Time(trip.Start + call.Minute)},{call.Stop},{i}"))]);
    }
}
