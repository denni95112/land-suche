using System.Globalization;
using System.IO.Compression;
using System.IO.Hashing;
using System.Runtime.InteropServices;
using System.Text;

namespace LandSearch.Core;

/// <summary>Turns a timetable in the format GTFS, for example the one of all Germany from gtfs.de, into the file that <see cref="Timetable"/> reads.</summary>
public static class TimetableBuilder
{
    /// <summary>One line of a CSV file as pieces of a buffer. Fast: the times of all trips are 1.5 GB of text.</summary>
    private sealed class Csv : IDisposable
    {
        private readonly Stream stream;
        private readonly string name;
        private byte[] buffer = new byte[1 << 20];
        private int start, end;
        private readonly List<(int From, int Length, bool IsQuoted)> fields = [];
        private readonly Dictionary<string, int> columns;

        public Csv(ZipArchive zip, string name)
        {
            this.name = name;
            stream = (zip.GetEntry(name) ?? throw new InvalidDataException($"{name} fehlt")).Open();
            if (!Read()) throw new InvalidDataException($"{name} ist leer");
            columns = Enumerable.Range(0, fields.Count).ToDictionary(i => Text(i).Trim('﻿', ' '), i => i);
        }

        public static bool Has(ZipArchive zip, string name) => zip.GetEntry(name) is not null;

        /// <returns>-1: this column is missing.</returns>
        public int Column(string column, bool isNeeded = true) => columns.TryGetValue(column, out var i) ? i : isNeeded ? throw new InvalidDataException($"{name}: Spalte {column} fehlt") : -1;

        public bool Read()
        {
            while (true)
            {
                fields.Clear();
                var (from, isQuoted, wasQuoted) = (start, false, false);
                for (var i = start; ; i++)
                {
                    if (i == end)
                    {
                        if (Fill() is var moved && moved < 0)
                        {
                            if (from == end && fields.Count == 0) return false;
                            Add(from, end, wasQuoted);
                            start = end;
                            return true;
                        }
                        // What was read of this line now lies at the front
                        from -= moved;
                        i -= moved;
                        for (var k = 0; k < fields.Count; k++) fields[k] = fields[k] with { From = fields[k].From - moved };
                    }
                    var letter = buffer[i];
                    if (letter == '"') (isQuoted, wasQuoted) = (!isQuoted, true);
                    else if (letter == ',' && !isQuoted)
                    {
                        Add(from, i, wasQuoted);
                        (from, wasQuoted) = (i + 1, false);
                    }
                    else if (letter == '\n' && !isQuoted)
                    {
                        Add(from, i > from && buffer[i - 1] == '\r' ? i - 1 : i, wasQuoted);
                        start = i + 1;
                        break;
                    }
                }
                if (fields.Count > 1 || fields[0].Length > 0) return true; // not an empty line
            }
        }

        private void Add(int from, int to, bool isQuoted) => fields.Add((from, to - from, isQuoted));

        /// <returns>By how much the line has moved, -1 at the end of the file.</returns>
        private int Fill()
        {
            var moved = start;
            buffer.AsSpan(start, end - start).CopyTo(buffer);
            (start, end) = (0, end - start);
            if (end == buffer.Length) Array.Resize(ref buffer, buffer.Length * 2);
            var count = stream.Read(buffer, end, buffer.Length - end);
            if (count == 0)
            {
                // Nothing more comes, so nothing may have moved for the one who asks
                Buffer.BlockCopy(buffer, 0, buffer = new byte[buffer.Length + moved], moved, end);
                (start, end) = (moved, end + moved);
                return -1;
            }
            end += count;
            return moved;
        }

        public ReadOnlySpan<byte> Bytes(int column) => column >= 0 && column < fields.Count ? buffer.AsSpan(fields[column].From, fields[column].Length) : default;

        public string Text(int column)
        {
            var text = Encoding.UTF8.GetString(Bytes(column)).Trim();
            return column >= 0 && column < fields.Count && fields[column].IsQuoted ? text.Trim('"').Replace("\"\"", "\"") : text;
        }

        public double Number(int column) => double.TryParse(Text(column), CultureInfo.InvariantCulture, out var value) ? value : 0;

        /// <summary>IDs are only compared.</summary>
        public UInt128 Id(int column)
        {
            var bytes = Bytes(column);
            if (bytes.Length > 1 && bytes[0] == '"') bytes = bytes[1..^1];
            return XxHash128.HashToUInt128(bytes);
        }

        /// <summary>"25:10:30" in seconds, -1: empty.</summary>
        public int Time(int column)
        {
            var (sum, part, isEmpty) = (0, 0, true);
            foreach (var letter in Bytes(column))
                if (letter is >= (byte)'0' and <= (byte)'9') (part, isEmpty) = (part * 10 + letter - '0', false);
                else if (letter == ':') (sum, part) = ((sum + part) * 60, 0);
            return isEmpty ? -1 : sum + part;
        }

        public int Digit(int column)
        {
            foreach (var letter in Bytes(column))
                if (letter is >= (byte)'0' and <= (byte)'9') return letter - '0'; // some write "1" with quotes
            return 0;
        }

        public void Dispose() => stream.Dispose();
    }

    private sealed class Texts
    {
        private readonly Dictionary<string, int> known = [];
        private readonly MemoryStream bytes = new();
        public int Length => (int)bytes.Length;
        public int Add(string text)
        {
            if (known.TryGetValue(text, out var at)) return at;
            var letters = Encoding.UTF8.GetBytes(text.Length > 200 ? text[..200] : text);
            if (bytes.Length % 2 == 1) bytes.WriteByte(0);
            known[text] = at = Length;
            bytes.Write(BitConverter.GetBytes((ushort)letters.Length));
            bytes.Write(letters);
            return at;
        }
        public ReadOnlySpan<byte> All => bytes.GetBuffer().AsSpan(0, Length);
    }

    private static Vehicle VehicleOf(int type) => type switch
    {
        0 or (>= 900 and < 1000) => Vehicle.Tram, 1 or (>= 400 and < 700) => Vehicle.Underground,
        101 or 102 or 103 or 105 => Vehicle.LongDistance, 2 or (>= 100 and < 200) or (>= 300 and < 400) => Vehicle.Train,
        3 or 11 or (>= 200 and < 300) or (>= 700 and < 900) => Vehicle.Bus, 4 or 1000 or 1200 => Vehicle.Ferry, _ => Vehicle.Other
    };

    /// <summary>The free timetable calls all trains the same, their name tells more.</summary>
    private static bool IsLongDistance(string name) => new[] { "ICE", "IC", "EC", "ECE", "EN", "NJ", "RJ", "RJX", "TGV", "FLX", "D", "ES" }.Contains(name.Split(' ', '0', '1', '2', '3', '4', '5', '6', '7', '8', '9')[0]);

    private sealed record Built(List<Call> Calls, List<int> FirstCalls, List<(int Pattern, Trip Trip)> Trips);

    /// <param name="progress">0 to 1.</param>
    public static void Build(Stream gtfs, string path, double now, IProgress<double>? progress = null, CancellationToken stop = default)
    {
        using var zip = new ZipArchive(gtfs, ZipArchiveMode.Read, leaveOpen: true);
        var texts = new Texts();
        texts.Add("");

        var stopIds = new Dictionary<UInt128, int>();
        var stops = new List<(float Latitude, float Longitude, int Name, UInt128 Parent)>();
        using (var csv = new Csv(zip, "stops.txt"))
        {
            var (id, name, latitude, longitude, parent) = (csv.Column("stop_id"), csv.Column("stop_name"), csv.Column("stop_lat"), csv.Column("stop_lon"), csv.Column("parent_station", false));
            while (csv.Read())
                if (stopIds.TryAdd(csv.Id(id), stops.Count)) stops.Add(((float)csv.Number(latitude), (float)csv.Number(longitude), texts.Add(csv.Text(name)), csv.Bytes(parent).IsEmpty ? 0 : csv.Id(parent)));
        }
        var stations = new int[stops.Count];
        for (var i = 0; i < stations.Length; i++)
        {
            var station = i;
            for (var depth = 0; depth < 3 && stops[station].Parent != 0 && stopIds.TryGetValue(stops[station].Parent, out var above); depth++) station = above;
            stations[i] = station;
        }

        var routeIds = new Dictionary<UInt128, int>();
        var routes = new List<RouteRow>();
        using (var csv = new Csv(zip, "routes.txt"))
        {
            var (id, name, longName, type) = (csv.Column("route_id"), csv.Column("route_short_name", false), csv.Column("route_long_name", false), csv.Column("route_type"));
            while (csv.Read())
            {
                var text = csv.Text(name) is { Length: > 0 } given ? given : csv.Text(longName);
                var vehicle = VehicleOf((int)csv.Number(type));
                if (vehicle == Vehicle.Train && IsLongDistance(text)) vehicle = Vehicle.LongDistance;
                if (routeIds.TryAdd(csv.Id(id), routes.Count)) routes.Add(new(texts.Add(text), (int)vehicle));
            }
        }

        // ---- Days ----
        static int Day(string text) => DateOnly.TryParseExact(text, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day.DayNumber : throw new InvalidDataException("Datum");
        var spans = new List<(UInt128 Id, bool[] Week, int From, int To)>();
        var changes = new List<(UInt128 Id, bool Runs, int Day)>();
        if (Csv.Has(zip, "calendar.txt"))
        {
            using var csv = new Csv(zip, "calendar.txt");
            var days = new[] { "sunday", "monday", "tuesday", "wednesday", "thursday", "friday", "saturday" }.Select(day => csv.Column(day)).ToArray();
            var (id, from, to) = (csv.Column("service_id"), csv.Column("start_date"), csv.Column("end_date"));
            while (csv.Read()) spans.Add((csv.Id(id), [.. days.Select(day => csv.Digit(day) == 1)], Day(csv.Text(from)), Day(csv.Text(to))));
        }
        if (Csv.Has(zip, "calendar_dates.txt"))
        {
            using var csv = new Csv(zip, "calendar_dates.txt");
            var (id, type, date) = (csv.Column("service_id"), csv.Column("exception_type"), csv.Column("date"));
            while (csv.Read()) changes.Add((csv.Id(id), csv.Digit(type) == 1, Day(csv.Text(date))));
        }
        if (spans.Count + changes.Count == 0) throw new InvalidDataException("Der Fahrplan hat keine Tage");
        // Many services do not run every day, but only days with a span or a change belong to the timetable
        var first = Math.Min(spans.Count > 0 ? spans.Min(span => span.From) : int.MaxValue, changes.Count > 0 ? changes.Min(change => change.Day) : int.MaxValue);
        var last = Math.Max(spans.Count > 0 ? spans.Max(span => span.To) : 0, changes.Count > 0 ? changes.Max(change => change.Day) : 0);
        // There is room for 64 days. A feed that begins long ago is only needed from a week before today
        var today = DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeSeconds((long)now).UtcDateTime).DayNumber;
        if (last - first >= 64) first = Math.Clamp(today - 7, first, last);
        last = Math.Min(last, first + 63);
        var serviceIds = new Dictionary<UInt128, int>();
        var services = new List<ulong>();
        int Service(UInt128 id)
        {
            if (serviceIds.TryGetValue(id, out var i)) return i;
            services.Add(0);
            return serviceIds[id] = services.Count - 1;
        }
        foreach (var span in spans)
        {
            var i = Service(span.Id);
            for (var day = Math.Max(first, span.From); day <= Math.Min(last, span.To); day++)
                if (span.Week[(int)DateOnly.FromDayNumber(day).DayOfWeek]) services[i] |= 1UL << (day - first);
        }
        foreach (var change in changes.Where(change => change.Day >= first && change.Day <= last))
        {
            var i = Service(change.Id);
            services[i] = change.Runs ? services[i] | 1UL << (change.Day - first) : services[i] & ~(1UL << (change.Day - first));
        }

        var trips = new Dictionary<UInt128, (int Route, int Service)>();
        using (var csv = new Csv(zip, "trips.txt"))
        {
            var (id, route, service) = (csv.Column("trip_id"), csv.Column("route_id"), csv.Column("service_id"));
            while (csv.Read())
                if (routeIds.TryGetValue(csv.Id(route), out var r) && serviceIds.TryGetValue(csv.Id(service), out var s) && services[s] != 0) trips[csv.Id(id)] = (r, s);
        }
        progress?.Report(0.05);
        stop.ThrowIfCancellationRequested();

        var built = Times(zip, stopIds, trips, progress, stop);
        // Never in place of a good one
        if (built.Trips.Count == 0) throw new InvalidDataException("Der Fahrplan hat keine Fahrten");
        progress?.Report(0.95);
        Write(path, now, first, last - first + 1, stops, stations, routes, services, built, texts);
        progress?.Report(1);
    }

    private static Built Times(ZipArchive zip, Dictionary<UInt128, int> stopIds, Dictionary<UInt128, (int Route, int Service)> trips, IProgress<double>? progress, CancellationToken stop)
    {
        var patternIds = new Dictionary<UInt128, int>();
        var calls = new List<Call>();
        var firstCalls = new List<int>();
        var result = new List<(int, Trip)>(trips.Count);
        var current = new List<(int Sequence, int Stop, int Arrival, int Departure, int Flags)>();
        UInt128 trip = 0;
        var done = 0;

        void Finish()
        {
            if (current.Count > 1 && trips.Remove(trip, out var of)) // a trip that comes in two pieces is an error of the data
            {
                current.Sort((a, b) => a.Sequence.CompareTo(b.Sequence));
                // Only the first and the last stop must have times, in between somebody has to guess
                for (var i = 0; i < current.Count; i++)
                {
                    var call = current[i];
                    if (call.Arrival < 0) call.Arrival = call.Departure;
                    if (call.Departure < 0) call.Departure = call.Arrival;
                    if (call.Arrival < 0 && i > 0) call.Arrival = call.Departure = current[i - 1].Departure;
                    current[i] = call;
                }
                var start = current[0].Departure / 60;
                var row = new Call[current.Count];
                for (var i = 0; i < row.Length; i++)
                    row[i] = new(current[i].Stop, (ushort)Math.Clamp(current[i].Arrival / 60 - start, 0, ushort.MaxValue), (ushort)Math.Clamp(current[i].Departure / 60 - start, 0, ushort.MaxValue), current[i].Flags);
                var key = XxHash128.HashToUInt128(MemoryMarshal.AsBytes(row.AsSpan()));
                if (!patternIds.TryGetValue(key, out var pattern))
                {
                    patternIds[key] = pattern = firstCalls.Count;
                    firstCalls.Add(calls.Count);
                    calls.AddRange(row);
                }
                result.Add((pattern, new(start, of.Route, of.Service)));
            }
            current.Clear();
        }

        var total = Math.Max(1, trips.Count);
        using var csv = new Csv(zip, "stop_times.txt");
        var (id, arrival, departure, stopId, sequence, pickup, dropOff) = (csv.Column("trip_id"), csv.Column("arrival_time"), csv.Column("departure_time"), csv.Column("stop_id"), csv.Column("stop_sequence"), csv.Column("pickup_type", false), csv.Column("drop_off_type", false));
        while (csv.Read())
        {
            var now = csv.Id(id);
            if (now != trip)
            {
                Finish();
                trip = now;
                if (++done % 20000 == 0)
                {
                    stop.ThrowIfCancellationRequested();
                    progress?.Report(0.05 + 0.9 * Math.Min(1, (double)result.Count / total));
                }
            }
            if (!stopIds.TryGetValue(csv.Id(stopId), out var at)) continue;
            var (enter, leave) = (csv.Digit(pickup), csv.Digit(dropOff));
            current.Add(((int)csv.Number(sequence), at, csv.Time(arrival), csv.Time(departure), (enter == 1 ? Call.NoEntry : 0) | (leave == 1 ? Call.NoExit : 0) | (enter is 2 or 3 || leave is 2 or 3 ? Call.OnDemand : 0)));
        }
        Finish();
        firstCalls.Add(calls.Count);
        return new(calls, firstCalls, result);
    }

    private static void Write(string path, double now, int firstDay, int days, List<(float Latitude, float Longitude, int Name, UInt128 Parent)> stops, int[] stations, List<RouteRow> routes, List<ulong> services, Built built, Texts texts)
    {
        var trips = built.Trips;
        trips.Sort((a, b) => a.Pattern != b.Pattern ? a.Pattern.CompareTo(b.Pattern) : a.Trip.Start.CompareTo(b.Trip.Start));
        var patterns = new PatternRow[built.FirstCalls.Count];
        for (int pattern = 0, trip = 0; pattern < patterns.Length; pattern++)
        {
            while (trip < trips.Count && trips[trip].Pattern < pattern) trip++;
            patterns[pattern] = new(built.FirstCalls[pattern], trip);
        }
        // Which patterns call at a stop, sorted by stop
        var firstVisits = new int[stops.Count + 1];
        foreach (var call in built.Calls) firstVisits[call.Stop + 1]++;
        for (var i = 0; i < stops.Count; i++) firstVisits[i + 1] += firstVisits[i];
        var visits = new Visit[built.Calls.Count];
        var next = firstVisits.ToArray();
        for (var pattern = 0; pattern < patterns.Length - 1; pattern++)
            for (var i = patterns[pattern].FirstCall; i < patterns[pattern + 1].FirstCall; i++) visits[next[built.Calls[i].Stop]++] = new(pattern, i - patterns[pattern].FirstCall);
        var stopRows = Enumerable.Range(0, stops.Count + 1).Select(i => i == stops.Count ? new StopRow(0, 0, 0, i, firstVisits[i]) : new(stops[i].Latitude, stops[i].Longitude, stops[i].Name, stations[i], firstVisits[i])).ToArray();

        try
        {
            // Completely beside it first: whoever pulls the plug keeps the old one
            using (var file = File.Create(path + ".neu"))
            {
                void Put<T>(ReadOnlySpan<T> rows) where T : unmanaged
                {
                    file.Write(MemoryMarshal.AsBytes(rows));
                    while (file.Position % 8 != 0) file.WriteByte(0);
                }
                var header = new Header
                {
                    Magic = Timetable.Magic, FirstDay = firstDay, Days = days, BuiltAt = now, Stops = stops.Count, Routes = routes.Count, Patterns = patterns.Length - 1, Calls = built.Calls.Count,
                    Trips = trips.Count, Visits = visits.Length, Services = services.Count, Text = texts.Length
                };
                Put<Header>([header]);
                Put<StopRow>(stopRows);
                Put<RouteRow>(CollectionsMarshal.AsSpan(routes));
                Put<PatternRow>(patterns);
                Put<Call>(CollectionsMarshal.AsSpan(built.Calls));
                Put<Trip>(trips.Select(item => item.Trip).ToArray());
                Put<Visit>(visits);
                Put<ulong>(CollectionsMarshal.AsSpan(services));
                Put(texts.All);
                file.Flush(true);
            }
            File.Move(path + ".neu", path, true);
        }
        catch
        {
            // Half of it only takes the space that the next try needs
            File.Delete(path + ".neu");
            throw;
        }
    }
}
