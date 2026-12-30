using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace LandSearch.Core.Tests;

public class RideTests
{
    private static readonly GeoPoint Middle = Maps.Middle;
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
    private static double At(string time) => new DateTimeOffset(DateTime.Parse(time, CultureInfo.InvariantCulture), Zone.GetUtcOffset(DateTime.Parse(time, CultureInfo.InvariantCulture))).ToUnixTimeSeconds();
    private static string Clock(double time) => TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds((long)time), Zone).ToString("HH:mm");

    private static string Row(string id, string name, double east, double north, string parent = "") =>
        string.Create(CultureInfo.InvariantCulture, $"{id},\"{name}\",{Middle.Move(east, north).Latitude:F6},{Middle.Move(east, north).Longitude:F6},{parent}\r\n");

    /// <summary>A line past the place, another one from its last stop, and a night bus.</summary>
    private static Dictionary<string, string> Files() => new()
    {
        ["stops.txt"] = "﻿stop_id,stop_name,stop_lat,stop_lon,parent_station\r\n" + Row("a", "Am \"\"Dorf\"\", Kirche", 600, 0) + Row("b", "Markt", 3000, 0) + Row("c1", "Bahnhof", 8000, 0, "c") + Row("c", "Bahnhof", 8010, 0) + Row("c2", "Bahnhof Gleis 1", 8020, 50, "c") + Row("d", "Ferne", 40000, 0) + Row("e", "Weit weg", 2500, 2500),
        ["routes.txt"] = "route_id,route_short_name,route_long_name,route_type\n1,501,,3\n2,IC 7,,2\n3,,Nachtbus,700\n",
        ["calendar.txt"] = "service_id,monday,tuesday,wednesday,thursday,friday,saturday,sunday,start_date,end_date\nweek,1,1,1,1,1,0,0,20261001,20261031\n",
        ["calendar_dates.txt"] = "service_id,date,exception_type\nweek,20261014,2\nsun,20261025,1\n",
        ["trips.txt"] = "route_id,service_id,trip_id\n1,week,bus1\n1,week,bus2\n2,week,train\n3,week,night\n3,sun,change\n",
        ["stop_times.txt"] = "trip_id,arrival_time,departure_time,stop_id,stop_sequence,pickup_type,drop_off_type\n"
            + "bus1,14:00:00,14:00:00,a,0,,\nbus1,,,b,1,,\nbus1,14:20:00,14:20:00,c1,2,,\nbus2,15:00:00,15:00:00,a,0,,\nbus2,15:10:00,15:10:00,b,1,,\nbus2,15:20:00,15:20:00,c1,2,,\n"
            + "train,14:30:00,14:31:00,c2,0,,\ntrain,15:30:00,15:30:00,d,1,,\nnight,24:30:00,24:30:00,a,0,,\nnight,25:00:00,25:00:00,b,1,,\nchange,12:00:00,12:00:00,a,0,,\nchange,12:30:00,12:30:00,b,1,,\n"
    };

    private static Timetable Build(Dictionary<string, string> files)
    {
        using var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, true))
            foreach (var (name, text) in files)
                using (var entry = archive.CreateEntry(name).Open()) entry.Write(Encoding.UTF8.GetBytes(text));
        zip.Position = 0;
        var path = Path.GetTempFileName();
        TimetableBuilder.Build(zip, path, At("2026-10-10 12:00"));
        var table = new Timetable(path);
        if (!OperatingSystem.IsWindows()) File.Delete(path);
        return table;
    }

    private static RidesResult Find(Timetable table, string earliest, string now, double farthest = 1500, Terrain? terrain = null) =>
        new RideSearch(table, Zone).Find(new Walk(terrain ?? Maps.Empty, Middle, 0, 1, 5000), At(earliest), At(now), farthest);

    [Fact]
    public void Timetable_is_read_with_quotes_gaps_and_exceptions()
    {
        using var table = Build(Files());
        Assert.Equal((new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31)), (table.FirstDay, table.LastDay));
        Assert.Equal(5, table.TripCount);
        Assert.Equal("Am \"Dorf\", Kirche", Assert.Single(table.Search("dorf kirche", 5)).Name);
        Assert.Equal("Bahnhof", Assert.Single(table.Search("bahnhof", 5)).Name); // the platforms are no stops of their own
        Assert.Empty(table.Search("xx", 5));
    }

    [Fact]
    public void Bus_is_only_possible_if_the_stop_can_be_reached()
    {
        using var table = Build(Files());
        // 600 m need ten minutes, and a bus can be ten minutes late
        var line = Assert.Single(Find(table, "2026-10-12 13:59", "2026-10-12 14:12").Lines);
        Assert.Equal(("501", Vehicle.Bus, "Bahnhof"), (line.Name, line.Vehicle, line.To));
        var ride = Assert.Single(line.Rides);
        Assert.Equal((RideState.Running, "Bahnhof", "14:20"), (ride.State, ride.NextStop, Clock(ride.NextAt!.Value)));
        Assert.Equal((1, 3), (line.Reached, line.Ways[0].Count)); // the time of the market is guessed from the stop before
        Assert.Empty(Find(table, "2026-10-12 14:03", "2026-10-12 14:12").Lines);
        Assert.Equal(["15:00"], Find(table, "2026-10-12 14:03", "2026-10-12 14:40").Lines.Single().Rides.Select(it => Clock(it.Leaves)));
        Assert.Equal(RideState.Next, Find(table, "2026-10-12 14:03", "2026-10-12 14:40").Lines.Single().Rides[0].State);
    }

    [Fact]
    public void Days_without_service_and_stops_too_far_away_have_nothing()
    {
        using var table = Build(Files());
        Assert.Empty(Find(table, "2026-10-14 13:00", "2026-10-14 16:00").Lines); // exception
        Assert.Empty(Find(table, "2026-10-17 13:00", "2026-10-17 16:00").Lines); // Saturday
        var near = Find(table, "2026-10-12 13:00", "2026-10-12 16:00", 500);
        Assert.Empty(near.Lines);
        Assert.Empty(near.Stops);
        // A river in between
        Assert.Empty(Find(table, "2026-10-12 13:00", "2026-10-12 16:00", terrain: Maps.Of((x, _) => x is > 300 and < 450 ? Ground.WideWater : Ground.Land)).Lines);
        Assert.False(Find(table, "2026-11-02 13:00", "2026-11-02 16:00").IsCovered);
    }

    [Fact]
    public void Change_leads_farther_only_if_there_is_time_for_it()
    {
        using var table = Build(Files());
        var change = Assert.Single(Find(table, "2026-10-12 13:30", "2026-10-12 15:00").Changes);
        Assert.Equal(("IC 7", Vehicle.LongDistance, "Ferne", "501"), (change.Name, change.Vehicle, change.To, change.ChangeFrom));
        Assert.Equal((RideState.Running, "14:31"), (change.Rides[0].State, Clock(change.Rides[0].Leaves)));
        Assert.Empty(Find(table, "2026-10-12 14:10", "2026-10-12 15:30").Changes); // only the bus at 15:00 is left
    }

    [Fact]
    public void Night_bus_belongs_to_the_day_before_and_the_clock_change_is_counted()
    {
        using var table = Build(Files());
        // Friday's bus at 24:30 runs on Saturday
        var night = Assert.Single(Find(table, "2026-10-17 00:10", "2026-10-17 00:45").Lines);
        Assert.Equal(("Nachtbus", "00:30"), (night.Name, Clock(night.Rides[0].Leaves)));
        // On this Sunday the day has 25 hours
        Assert.Equal("12:00", Clock(Assert.Single(Find(table, "2026-10-25 11:00", "2026-10-25 12:10").Lines).Rides[0].Leaves));
    }

    [Fact]
    public void Nobody_gets_on_where_it_is_not_allowed()
    {
        var files = Files();
        files["stop_times.txt"] = files["stop_times.txt"].Replace("bus1,14:00:00,14:00:00,a,0,,", "bus1,14:00:00,14:00:00,a,0,1,").Replace("bus2,15:20:00,15:20:00,c1,2,,", "bus2,15:20:00,15:20:00,c1,2,,1").Replace("bus2,15:00:00,15:00:00,a,0,,", "bus2,15:00:00,15:00:00,a,0,2,");
        using var table = Build(files);
        var line = Assert.Single(Find(table, "2026-10-12 13:00", "2026-10-12 16:00").Lines);
        Assert.Equal(["15:00"], line.Rides.Select(ride => Clock(ride.Leaves)));
        Assert.True(line.OnDemand);
    }

    [Theory]
    [InlineData("trips.txt")]
    [InlineData("stop_times.txt")]
    public void Broken_file_is_refused(string missing)
    {
        var files = Files();
        files.Remove(missing);
        Assert.Throws<InvalidDataException>(() => Build(files));
    }

    /// <summary>Stops, lines (name, stops with minutes after 14:00).</summary>
    private static Timetable Network((string Id, double East, double North)[] stops, params (string Name, int Type, (string Stop, int Minute)[] Way)[] lines)
    {
        var files = Files();
        files["stops.txt"] = "stop_id,stop_name,stop_lat,stop_lon,parent_station\n" + string.Concat(stops.Select(stop => Row(stop.Id, stop.Id, stop.East, stop.North)));
        files["routes.txt"] = "route_id,route_short_name,route_long_name,route_type\n" + string.Concat(lines.Select((line, i) => $"r{i},{line.Name},,{line.Type}\n"));
        files["trips.txt"] = "route_id,service_id,trip_id\n" + string.Concat(lines.Select((_, i) => $"r{i},week,t{i}\n"));
        files["stop_times.txt"] = "trip_id,arrival_time,departure_time,stop_id,stop_sequence\n" + string.Concat(lines.SelectMany((line, i) => line.Way.Select((call, k) => $"t{i},{14 + call.Minute / 60}:{call.Minute % 60:D2}:00,{14 + call.Minute / 60}:{call.Minute % 60:D2}:00,{call.Stop},{k}\n")));
        return Build(files);
    }

    /// <summary>The station is within reach on foot, but the bus is there much sooner.</summary>
    [Fact]
    public void Bus_to_a_near_station_reaches_a_train_that_is_missed_on_foot()
    {
        using var table = Network([("home", 0, 100), ("station", 1400, 0), ("far", 50000, 0)], ("1", 3, [("home", 5), ("station", 9)]), ("RE", 2, [("station", 11), ("far", 60)]));
        var train = Assert.Single(Find(table, "2026-10-12 14:02", "2026-10-12 14:20").Changes); // 1400 m need at least 21 minutes
        Assert.Equal(("RE", "1", true), (train.Name, train.ChangeFrom, train.IsRunning));
        // On foot in time: directly, and only once
        var early = Find(table, "2026-10-12 13:30", "2026-10-12 14:20");
        Assert.Contains(early.Lines, line => line.Name == "RE");
        Assert.Empty(early.Changes);
    }

    [Fact]
    public void Both_directions_of_a_ring_are_kept_and_double_entries_are_not()
    {
        (string, double, double)[] stops = [("a", 0, 100), ("n1", 1500, 2000), ("n2", 3000, 2500), ("s1", 1500, -2000), ("s2", 3000, -2500), ("z", 5000, 0)];
        using var table = Network(stops, ("3", 3, [("a", 5), ("n1", 9), ("n2", 12), ("z", 20)]), ("3", 3, [("a", 5), ("s1", 9), ("s2", 12), ("z", 20)]), ("3", 3, [("a", 5), ("n1", 9), ("n2", 12), ("z", 20)]), ("3", 3, [("a", 35), ("n1", 39), ("z", 50)]));
        var lines = Find(table, "2026-10-12 13:55", "2026-10-12 14:50").Lines;
        Assert.Equal(2, lines.Count);
        Assert.Equal(["n", "s"], lines.Select(line => line.Via![..1]).Order());
        var north = lines.Single(line => line.Via![0] == 'n');
        Assert.Equal(["14:05", "14:35"], north.Rides.Select(ride => Clock(ride.Leaves)));
        Assert.Equal([4, 3], north.Rides.Select(ride => north.Ways[ride.Way].Count)); // one that leaves out a stop is the same line, with its own stops
        Assert.Equal(2, lines.Select(line => line.Id).Distinct().Count());
    }

    /// <summary>Stop, distance and line before the change belong to the ride that is shown.</summary>
    [Fact]
    public void Names_belong_to_the_ride_that_is_shown()
    {
        (string, double, double)[] stops = [("near", 0, 200), ("next", 0, 900), ("end", 0, 6000), ("x", 6000, 100), ("last", 20000, 0)];
        using var table = Network(stops, ("1", 3, [("next", 10), ("end", 20)]), ("1", 3, [("near", 40), ("next", 42), ("end", 52)]), ("A", 3, [("near", 20), ("x", 30)]), ("B", 3, [("near", 5), ("end", 15)]), ("RB", 2, [("end", 25), ("last", 90)]), ("RB", 2, [("x", 50), ("last", 90)]));
        var found = Find(table, "2026-10-12 13:50", "2026-10-12 15:00");
        var bus = found.Lines.Single(line => line.Name == "1");
        // Named by the nearest stop, and every ride tells where it is another one
        Assert.Equal("near", bus.From);
        Assert.InRange(bus.Metres, 190, 210);
        Assert.Equal([("next", "14:10"), (null, "14:40")], bus.Rides.Select(ride => (ride.From, Clock(ride.Leaves))));
        var train = found.Changes.Single(line => line.Ways[0][0].Name == "end");
        Assert.Equal(("end", "B"), (train.From, train.ChangeFrom));
        Assert.Equal(found.Changes.Sum(line => line.Rides.Count(ride => ride.State == RideState.Running)), found.RunningChanges);
        // Every line that leaves there, not only the ones that are named from there
        Assert.Equal(["1", "A", "B"], found.Stops.Single(stop => stop.Name == "near").Lines);
        Assert.Equal(["1"], found.Stops.Single(stop => stop.Name == "next").Lines);
    }

    /// <summary>An express comes first, the later bus goes through the villages.</summary>
    [Fact]
    public void Villages_of_a_later_ride_are_not_hidden_behind_the_express()
    {
        (string, double, double)[] stops = [("a", 0, 100), ("v1", 3000, 3000), ("v2", 4000, 3000), ("m", 6000, 0), ("z", 9000, 0)];
        using var table = Network(stops, ("9", 3, [("a", 5), ("m", 10), ("z", 14)]), ("9", 3, [("a", 25), ("v1", 30), ("v2", 33), ("m", 37), ("z", 41)]));
        var line = Assert.Single(Find(table, "2026-10-12 13:55", "2026-10-12 14:34").Lines);
        Assert.Equal(["a", "v1", "v2", "m", "z"], line.Ways[0].Select(stop => stop.Name));
        Assert.Equal(4, line.Reached); // with the express already at the end
        Assert.Equal([RideState.Over, RideState.Running], line.Rides.Select(ride => ride.State));
        Assert.Equal(("m", 3), (line.Rides[1].NextStop, line.Ways[line.Rides[0].Way].Count));
    }

    /// <summary>One train, parted on the way: same name, same departure, same destination.</summary>
    [Fact]
    public void Parted_train_is_shown_with_both_ways()
    {
        (string, double, double)[] stops = [("a", 0, 100), ("h", 50000, 0), ("hagen", 60000, -9000), ("essen", 60000, 9000), ("koeln", 90000, 0)];
        using var table = Network(stops, ("ICE 10", 2, [("a", 5), ("h", 60), ("hagen", 80), ("koeln", 110)]), ("ICE 10", 2, [("a", 5), ("h", 58), ("essen", 85), ("koeln", 130)]));
        var lines = Find(table, "2026-10-12 13:55", "2026-10-12 15:10").Lines;
        Assert.Equal(["essen", "hagen"], lines.Select(line => line.Via).Order());
        Assert.All(lines, line => Assert.Equal(RideState.Running, Assert.Single(line.Rides).State));
    }

    /// <summary>The bus comes past the nearest stop a second time. It is on the way since the first time.</summary>
    [Fact]
    public void Ride_begins_where_the_person_can_get_on_first()
    {
        (string, double, double)[] stops = [("far", 1000, 0), ("near", 0, 100), ("pier", 5000, 0), ("end", 0, -4000)];
        using var table = Network(stops, ("3", 3, [("far", 5), ("pier", 15), ("near", 40), ("end", 50)]));
        foreach (var (now, state, leaves, from) in new[] { ("13:50", RideState.Next, "14:40", (string?)null), ("14:20", RideState.Running, "14:05", null), ("14:45", RideState.Running, "14:40", null), ("15:00", RideState.Over, "14:40", null) })
        {
            var line = Assert.Single(Find(table, "2026-10-12 13:30", $"2026-10-12 {now}").Lines);
            var ride = Assert.Single(line.Rides);
            Assert.Equal((state, from), (ride.State, ride.From));
            Assert.Equal("far", line.Ways[0][0].Name);
            Assert.Equal("14:05", Clock(ride.Start));
            if (state != RideState.Next) Assert.Equal(leaves, Clock(ride.Leaves));
        }
        Assert.Equal("far", Find(table, "2026-10-12 13:30", "2026-10-12 14:20").Lines[0].From); // until then it was only there
    }

    /// <summary>At Stuttgart Hbf the platforms lie 270 m from the underground.</summary>
    [Fact]
    public void Change_to_a_train_can_be_farther_than_to_a_bus()
    {
        (string, double, double)[] stops = [("home", 0, 100), ("underground", 5000, 0), ("platform", 5000, 400), ("busstop", 5400, 0), ("far", 60000, 0), ("village", 9000, 9000)];
        using var table = Network(stops, ("U5", 1, [("home", 5), ("underground", 15)]), ("ICE 4", 2, [("platform", 40), ("far", 90)]), ("77", 3, [("busstop", 40), ("village", 70)]));
        Assert.Equal("ICE 4", Assert.Single(Find(table, "2026-10-12 13:55", "2026-10-12 15:00").Changes).Name);
    }

    /// <summary>The bus back can be boarded in the village, and it calls there where nothing else does.</summary>
    [Fact]
    public void Stop_that_only_the_part_before_reaches_is_not_hidden()
    {
        (string, double, double)[] stops = [("home", 0, 100), ("village", 6000, 0), ("mill", 5000, 1500), ("near", 900, 0), ("end", -3000, 0)];
        using var table = Network(stops, ("170", 3, [("home", 5), ("village", 15)]), ("170", 3, [("village", 25), ("mill", 28), ("near", 35), ("end", 45)]));
        var found = Find(table, "2026-10-12 13:55", "2026-10-12 16:00");
        Assert.Contains(found.Lines.Concat(found.Changes).SelectMany(line => line.Ways).SelectMany(way => way.Skip(1)), stop => stop.Name == "mill");
    }

    [Fact]
    public void Rides_in_the_same_minute_keep_their_own_id_and_demand()
    {
        var files = Files();
        files["stop_times.txt"] = files["stop_times.txt"].Replace("bus2,15:00:00,15:00:00,a,0,,", "bus2,15:00:00,15:00:00,a,0,2,");
        using var table = Build(files);
        var line = Assert.Single(Find(table, "2026-10-12 13:00", "2026-10-12 16:00").Lines);
        Assert.False(line.OnDemand); // only one of them
        Assert.Equal([false, true], line.Rides.Select(ride => ride.OnDemand));
        Assert.Equal(2, line.Rides.Select(ride => ride.Id).Distinct().Count());
    }

    /// <summary>The train comes back past the home of the person, who can have got on far away.</summary>
    [Fact]
    public void Train_that_is_also_direct_is_told_after_a_change_if_it_comes_from_far_away()
    {
        (string, double, double)[] stops = [("home", 0, 100), ("far", 40000, 0), ("next", 3000, 0), ("end", -20000, 0)];
        using var table = Network(stops, ("RE1", 2, [("home", 5), ("next", 8), ("far", 40)]), ("RE2", 2, [("far", 50), ("next", 92), ("home", 95), ("end", 120)]), ("RE3", 2, [("next", 20), ("home", 23), ("end", 45)]));
        var found = Find(table, "2026-10-12 13:55", "2026-10-12 15:10");
        Assert.Equal(["RE1", "RE2", "RE3"], found.Lines.Select(line => line.Name).Order());
        Assert.Equal(("RE2", RideState.Running), (Assert.Single(found.Changes).Name, found.Changes[0].Rides[0].State)); // the person can sit in it. And not RE3, which is only one stop
    }

    [Fact]
    public void Ids_stay_while_time_goes_on()
    {
        (string, double, double)[] stops = [("a", 0, 100), ("n1", 1500, 2000), ("s1", 1500, -2000), ("z", 5000, 0)];
        using var table = Network(stops, ("3", 3, [("a", 5), ("n1", 9), ("z", 20)]), ("3", 3, [("a", 45), ("s1", 49), ("z", 60)]), ("3", 3, [("a", 25), ("n1", 29), ("z", 40)]));
        var before = Find(table, "2026-10-12 13:55", "2026-10-12 14:10").Lines.Select(line => line.Id).ToList();
        var after = Find(table, "2026-10-12 13:55", "2026-10-12 14:50").Lines;
        Assert.All(before, id => Assert.Contains(after, line => line.Id == id));
        Assert.Equal(2, after.Count);
        Assert.DoesNotContain(after, line => line.Via == line.To);
    }

    [Fact]
    public void Night_before_the_first_day_is_not_covered()
    {
        using var table = Build(Files()); // from the 1st to the 31st
        Assert.False(Find(table, "2026-10-01 00:30", "2026-10-01 02:00").IsCovered);
        Assert.False(Find(table, "2026-10-01 06:00", "2026-10-01 14:00").IsCovered); // a night train of the day before can still call at seven
        Assert.True(Find(table, "2026-10-02 06:00", "2026-10-02 08:00").IsCovered);
        Assert.True(Find(table, "2026-10-30 06:00", "2026-11-05 08:00").IsCovered); // only the first day counts
    }

    [Fact]
    public void Quoted_values_count_and_a_timetable_without_trips_is_refused()
    {
        var files = Files();
        files["calendar.txt"] = "service_id,monday,tuesday,wednesday,thursday,friday,saturday,sunday,start_date,end_date\n\"week\",\"1\",\"1\",\"1\",\"1\",\"1\",\"0\",\"0\",\"20261001\",\"20261031\"\n";
        using (var table = Build(files)) Assert.Equal(5, table.TripCount);
        files["trips.txt"] = "route_id,service_id,trip_id\n";
        Assert.Throws<InvalidDataException>(() => Build(files));
    }

    [Fact]
    public void Same_name_in_two_towns_is_found_twice()
    {
        using var table = Network([("Neukirchen", 0, 0), ("x", 0, 5000), ("y", 90000, 0)], ("RE", 2, [("x", 0), ("Neukirchen", 5), ("y", 9)]));
        Assert.Single(table.Search("neukirchen", 5));
        var files = Files();
        files["stops.txt"] += Row("k1", "Neukirchen", 0, 0) + Row("k2", "Neukirchen", 500, 0) + Row("k3", "Neukirchen", 60000, 0);
        using var two = Build(files);
        Assert.Equal(2, two.Search("neukirchen", 5).Count);
        Assert.Equal("Bahnhof", two.StationNear(Middle));
        Assert.Equal("Bahnhof", Assert.Single(two.Search("Hbf", 5)).Name); // everybody calls it differently
    }

    /// <summary>Random network, compared with a search that simply looks at every trip.</summary>
    [Fact]
    public void Finds_the_same_as_a_simple_search()
    {
        var random = new Random(3);
        for (var round = 0; round < 15; round++)
        {
            var files = Files();
            var places = Enumerable.Range(0, 30).Select(_ => (X: random.Next(-3000, 3000), Y: random.Next(-3000, 3000))).ToList();
            files["stops.txt"] = "stop_id,stop_name,stop_lat,stop_lon,parent_station\n" + string.Concat(places.Select((place, i) => Row($"s{i}", $"Stop {i}", place.X, place.Y)));
            files["routes.txt"] = "route_id,route_short_name,route_long_name,route_type\n" + string.Concat(Enumerable.Range(0, 200).Select(i => $"r{i},L{i},,3\n"));
            files["trips.txt"] = "route_id,service_id,trip_id\n" + string.Concat(Enumerable.Range(0, 200).Select(i => $"r{i},week,t{i}\n"));
            var trips = Enumerable.Range(0, 200).Select(_ =>
            {
                var time = random.Next(0, 1700);
                return Enumerable.Range(0, random.Next(2, 9)).Select(_ => (Stop: random.Next(30), Time: time += random.Next(0, 25))).ToList();
            }).ToList();
            files["stop_times.txt"] = "trip_id,arrival_time,departure_time,stop_id,stop_sequence\n" + string.Concat(trips.SelectMany((trip, i) => trip.Select((call, k) => $"t{i},{call.Time / 60}:{call.Time % 60:D2}:00,{call.Time / 60}:{call.Time % 60:D2}:00,s{call.Stop},{k}\n")));
            using var table = Build(files);
            var walk = new Walk(Maps.Empty, Middle, 0, 1, 5000);
            var (earliest, now) = (At("2026-10-13 00:20") + random.Next(0, 60000), 0.0);
            now = earliest + random.Next(600, 20000);
            var found = new RideSearch(table, Zone).Find(walk, earliest, now, 1500);
            var expected = new List<string>();
            foreach (var day in new[] { "2026-10-12", "2026-10-13" })
                for (var i = 0; i < trips.Count; i++)
                    for (var k = 0; k < trips[i].Count - 1; k++)
                    {
                        var place = Middle.Move(places[trips[i][k].Stop].X, places[trips[i][k].Stop].Y);
                        var leaves = At($"{day} 00:00") + trips[i][k].Time * 60;
                        if (place.DistanceTo(Middle) > 1500 || leaves + 600 < earliest + walk.To(place)!.Value || leaves > now + 1800) continue;
                        // The first stop where it is possible, and everything after it
                        var ends = At($"{day} 00:00") + trips[i][^1].Time * 60;
                        expected.Add($"L{i} {leaves} {(leaves > now ? "Next" : ends > now ? "Running" : "Over")} {string.Join(',', trips[i].Skip(k).Select(call => $"{call.Stop}@{At($"{day} 00:00") + call.Time * 60}"))}");
                        break;
                    }
            var got = found.Lines.SelectMany(line => line.Rides.Select(ride => $"{line.Name} {ride.Start} {ride.State} {string.Join(',', line.Ways[ride.Way].Select(stop => $"{stop.Name[5..]}@{ride.Start + stop.Minute * 60}"))}"));
            Assert.Equal(expected.Order(StringComparer.Ordinal), got.Order(StringComparer.Ordinal));
        }
    }
}
