using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LandSearch.Core;
using Microsoft.Extensions.DependencyInjection;

namespace LandSearch.Server.Tests;

public class SearchTests
{
    private static async Task<JsonElement> Rides(HttpClient client)
    {
        for (var i = 0; ; i++)
        {
            var view = await client.Get("/api/rides");
            if (view.GetProperty("result").ValueKind == JsonValueKind.Object || i > 100) return view;
            await Task.Delay(100);
        }
    }

    [Fact]
    public async Task Nothing_is_told_without_the_password()
    {
        await using var station = new Station();
        var client = station.NewClient();
        foreach (var path in new[] { "search", "rides", "places?q=muster", "settings", "options" }) Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync($"/api/{path}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/timetable", new { })).StatusCode);
    }

    [Fact]
    public async Task Search_shows_area_and_connections()
    {
        await using var station = new Station();
        var client = await station.Ready();
        Assert.Equal(JsonValueKind.Undefined, (await client.Get("/api/search")).ValueKind);
        await Station.Save(client, Station.Input());
        var search = await client.Get("/api/search");
        Assert.Equal("land", search.Text("kind"));
        Assert.Contains("absuchen", search.GetProperty("report").Text("title"));
        Assert.Equal(["first", "then", "rest"], search.GetProperty("areas").EnumerateArray().Select(area => area.Text("zone")));
        var rides = await Rides(client);
        var lines = rides.GetProperty("result").GetProperty("lines").EnumerateArray().ToList();
        Assert.Contains(lines, line => line.Text("name") == "901" && line.Text("to") == "Musterstadt, Bahnhof" && line.GetProperty("rides").GetArrayLength() >= 2);
        Assert.Contains(rides.GetProperty("result").GetProperty("changes").EnumerateArray(), line => line.Text("name") == "RE 90" && line.Text("changeFrom") == "901");
        Assert.Contains("Bus 901 nach Musterstadt, Bahnhof", rides.Text("text"));
        Assert.Contains("kein amtliches Suchgebiet", search.Text("handover"));
        await client.DeleteAsync("/api/search");
        Assert.Equal(JsonValueKind.Undefined, (await client.Get("/api/rides")).ValueKind);
    }

    [Fact]
    public async Task Settings_limit_area_and_stops()
    {
        await using var station = new Station();
        var client = await station.Ready();
        await Station.Save(client, Station.Input());
        await Rides(client);
        await client.Put("/api/settings", new { maxDistance = 800, stopDistance = 200 });
        var search = await client.Get("/api/search");
        Assert.Equal(800, search.GetProperty("maxDistance").GetDouble());
        Assert.All(search.GetProperty("areas").EnumerateArray(), area => Assert.True(area.GetProperty("distance").GetDouble() <= 800));
        foreach (var point in search.GetProperty("areas").EnumerateArray().SelectMany(area => area.GetProperty("rings").EnumerateArray()).SelectMany(ring => ring.EnumerateArray()))
            Assert.InRange(new GeoPoint(point[0].GetDouble(), point[1].GetDouble()).DistanceTo(Demo.Home), 0, 800 + 40);
        Assert.Contains("Höchstentfernung", search.GetProperty("report").All());
        Assert.Empty((await client.Get("/api/rides")).GetProperty("result").GetProperty("lines").EnumerateArray());
        Assert.Contains("zwischen 500 und 30.000", await client.PutAsJsonAsync("/api/settings", new { maxDistance = 100 }).Refused());
        Assert.Contains("zwischen 500 und 30.000", await client.PutAsJsonAsync("/api/settings", new { maxDistance = 99999 }).Refused());
        // It is kept
        Assert.Equal(800, (await client.Get("/api/settings")).GetProperty("maxDistance").GetDouble());
    }

    [Fact]
    public async Task Works_everywhere_in_Germany_and_nowhere_else()
    {
        await using var station = new Station();
        var client = await station.Ready();
        foreach (var place in new[] { new[] { 54.79, 9.43 }, [47.55, 10.02], [50.77, 6.08], [51.15, 14.99], [52.52, 13.40], [48.14, 11.56] })
        {
            var input = Station.Input();
            input["place"] = place;
            await Station.Save(client, input);
            Assert.Equal("land", (await client.Get("/api/search")).Text("kind"));
        }
        var abroad = Station.Input();
        abroad["place"] = new[] { 48.85, 2.35 };
        Assert.Contains("in Deutschland", await Assert.ThrowsAsync<Xunit.Sdk.TrueException>(() => Station.Save(client, abroad)) is { } error ? error.Message : "");
    }

    [Fact]
    public async Task Wrong_input_is_told()
    {
        await using var station = new Station();
        var client = await station.Ready();
        async Task<string> Try(string name, object? value)
        {
            var input = Station.Input();
            input[name] = value;
            return await client.PutAsJsonAsync("/api/search", input).Refused();
        }
        Assert.Contains("wer gesucht wird", await Try("what", null));
        Assert.Contains("Zukunft", await Try("latest", Station.Now + 600));
        Assert.Contains("früheste", await Try("earliest", Station.Now - 60));
        Assert.Contains("im Ort", await Try("surroundings", "7"));
        Assert.Contains("unterwegs", await Try("travel", "rocket"));
        Assert.Contains("Genauigkeit", await Try("radius", 90000));
    }

    [Fact]
    public async Task Two_workplaces_do_not_overwrite_each_other()
    {
        await using var station = new Station();
        var client = await station.Ready();
        await Station.Save(client, Station.Input());
        Assert.Contains("schon eine Suche", await client.PutAsJsonAsync("/api/search", Station.Input()).Refused(409));
        var old = await client.Get("/api/search");
        await Station.Save(client, Station.Input(2));
        var input = Station.Input(3);
        (input["id"], input["version"]) = (old.GetProperty("id").GetInt64(), old.GetProperty("version").GetInt64());
        Assert.Contains("inzwischen", await client.PutAsJsonAsync("/api/search", input).Refused(409));
    }

    [Fact]
    public async Task Without_a_timetable_the_area_still_works()
    {
        var world = new World { IsFree = false, TimetableFails = true };
        await using var station = new Station(world);
        var client = await station.Ready();
        await Station.Save(client, Station.Input());
        Assert.Equal("land", (await client.Get("/api/search")).Text("kind"));
        Assert.Contains("Ohne Fahrplan", (await client.Get("/api/rides")).Text("problem"));
        Assert.Contains("nicht geprüft", (await client.Get("/api/rides")).Text("text"));
        await client.Post("/api/timetable", new { });
        async Task<JsonElement> Until(Func<JsonElement, bool> condition)
        {
            for (var i = 0; i < 100; i++)
            {
                if ((await client.Get("/api/rides")) is var view && condition(view)) return view;
                await Task.Delay(100);
            }
            throw new TimeoutException();
        }
        await Until(view => view.GetProperty("timetable").GetProperty("problem").ValueKind == JsonValueKind.String);
        world.TimetableFails = false;
        await client.Post("/api/timetable", new { });
        await Until(view => view.GetProperty("result").ValueKind == JsonValueKind.Object);
        Assert.Equal("Musterhausen, Markt", (await client.Get("/api/places?q=hausen")).GetProperty("list").EnumerateArray().Single().Text("name").Split(" (")[0]);
        // A new one replaces it while others are reading, and only one stays on the disk
        var readers = Enumerable.Range(0, 8).Select(_ => Task.Run(async () => { for (var i = 0; i < 40; i++) await client.Get("/api/places?q=muster"); })).ToList();
        for (var i = 0; i < 3; i++)
        {
            await client.Post("/api/timetable", new { });
            await Task.Delay(1200);
        }
        await Task.WhenAll(readers);
        Assert.Single(Directory.GetFiles(station.Folder, "fahrplan*")); // the same days again: only one is needed
    }

    [Fact]
    public async Task Timetable_is_there_again_after_a_start_and_a_broken_one_does_not_matter()
    {
        var folder = Directory.CreateTempSubdirectory("landsuche-test-").FullName;
        await using (var station = new Station(folder: folder))
        {
            var client = await station.Ready();
            await Station.Save(client, Station.Input());
            await Rides(client);
        }
        File.WriteAllText(Path.Combine(folder, "fahrplan-999999999999.bin"), "broken");
        await using var again = new Station(new World { IsFree = false }, folder);
        Assert.Equal("ready", (await (await again.Ready()).Get("/api/rides")).GetProperty("timetable").Text("state"));
    }

    /// <summary>Whoever only reads the text must not take a missing timetable for "no bus".</summary>
    [Fact]
    public async Task Text_tells_what_the_timetable_does_not_hold()
    {
        await using var station = new Station();
        var client = await station.Ready();
        await Station.Save(client, Station.Input(24 * 20)); // the made-up timetable begins a week ago
        var rides = await Rides(client);
        Assert.False(rides.GetProperty("result").GetProperty("isCovered").GetBoolean());
        Assert.Contains("unbekannt", rides.Text("text"));
        Assert.Contains("reicht nicht für die ganze Zeit", rides.Text("text"));
        Assert.DoesNotContain("fuhr bisher nichts", rides.Text("text"));
        await Station.Save(client, Station.Input(30));
        rides = await Rides(client);
        Assert.Contains("ersten 24 Stunden", rides.Text("text"));
        Assert.Matches(@"ab (gestern|\d\d\.\d\d\.) \d\d:\d\d", rides.Text("text")); // with the day
        Assert.Equal("3 Tage", LandWords.Hours(86400 * 3));
    }

    [Fact]
    public async Task Timetable_of_yesterday_stays_also_if_the_new_one_is_loaded_twice()
    {
        var world = new World();
        await using var station = new Station(world);
        var client = await station.Ready();
        await Station.Save(client, Station.Input(20));
        await Rides(client);
        world.TimetableBegins = 0; // the new one begins today
        for (var i = 0; i < 2; i++)
        {
            await client.Post("/api/timetable", new { });
            await Task.Delay(1500);
            var rides = await Rides(client);
            Assert.True(rides.GetProperty("result").GetProperty("isCovered").GetBoolean());
        }
        Assert.Equal(2, Directory.GetFiles(station.Folder, "fahrplan-*.bin").Length);
    }

    /// <summary>Both begin too late to hold the night before, but only one of them holds the evening itself.</summary>
    [Fact]
    public async Task Older_timetable_is_used_for_its_own_first_day()
    {
        var world = new World { TimetableBegins = 1 };
        await using var station = new Station(world);
        var client = await station.Ready();
        await Station.Save(client, Station.Input(17));
        static int Count(JsonElement view) => view.GetProperty("result").GetProperty("lines").EnumerateArray().Sum(line => line.GetProperty("rides").GetArrayLength());
        var before = Count(await Rides(client));
        world.TimetableBegins = 0;
        await client.Post("/api/timetable", new { });
        await Task.Delay(1500);
        Assert.InRange(Count(await Rides(client)), before - 1, before + 3);
    }

    [Fact]
    public async Task Ended_search_can_be_opened_again_after_a_reload_and_a_time_in_the_future_is_cut()
    {
        await using var station = new Station();
        var client = await station.Ready();
        var input = Station.Input();
        (input["latest"], input["earliest"]) = (Station.Now + 60, Station.Now + 60);
        await Station.Save(client, input);
        var kept = (await client.Get("/api/search")).GetProperty("input");
        Assert.True(kept.GetProperty("earliest").GetDouble() <= kept.GetProperty("latest").GetDouble());
        Assert.False((await client.Get("/api/options")).GetProperty("canReopen").GetBoolean());
        await client.DeleteAsync("/api/search");
        Assert.True((await client.Get("/api/options")).GetProperty("canReopen").GetBoolean());
        await client.Post("/api/search/reopen", new { });
        Assert.Equal("land", (await client.Get("/api/search")).Text("kind"));
    }

    /// <summary>Every time stands behind the stop where it is true, and a change is told also if nothing runs any more.</summary>
    [Fact]
    public async Task Text_names_stops_and_changes()
    {
        await using var station = new Station();
        var client = await station.Ready();
        await Station.Save(client, Station.Input(9));
        var text = (await Rides(client)).Text("text");
        Assert.Matches(@"Mit einmal Umsteigen (ist 1 weitere Linie|sind \d+ weitere Linien) möglich", text);
        Assert.Contains("RE 90 nach Musterburg Hbf, Umstieg aus 901", text);
        Assert.Matches(@"Bus 901 nach Musterstadt, Bahnhof, Musterdorf, Schule, ab ", text);
    }

    private static Line Bus(int number, Vehicle vehicle, RideState state, bool onDemand = false) => new($"{number}", $"L{number}", vehicle, "Ziel", null, "Hier", new(50, 10), number, number, null, false,
        [new(number, 0, 1000, 1000, 9000, state, null, null, null, state == RideState.Running ? "Dort" : null, state == RideState.Running ? 5000 : null, onDemand)], [[new("Hier", new(50, 10), 0), new("Ziel", new(51, 10), 100)]], 0);

    /// <summary>In a town many buses at nearer stops still run. The train with the person in it must not be behind them.</summary>
    [Fact]
    public void Running_train_is_never_left_out_of_the_text()
    {
        List<Line> lines = [.. Enumerable.Range(1, 40).Select(i => Bus(i, Vehicle.Bus, RideState.Running)), .. Enumerable.Range(41, 20).Select(i => Bus(i, Vehicle.LongDistance, RideState.Running)), Bus(70, Vehicle.Train, RideState.Over)];
        var text = Handover.Rides(new([], lines, [Bus(80, Vehicle.Bus, RideState.Next, true) with { ChangeFrom = "L1" }], 0, 0, true), [], 1500, 2000);
        Assert.All(Enumerable.Range(41, 20), i => Assert.Contains($"Zug L{i} nach", text));
        Assert.Contains("und 41 weitere Linien, davon 40 noch unterwegs und 1 mit Zügen", text);
        Assert.Contains("einige fahren erst noch ab", text);
        Assert.Contains("(nur nach Anruf)", text);
    }

    [Fact]
    public async Task Leftovers_of_a_broken_load_are_removed()
    {
        var folder = Directory.CreateTempSubdirectory("landsuche-test-").FullName;
        File.WriteAllText(Path.Combine(folder, "fahrplan-000000000001.bin.neu"), "half");
        await using var station = new Station(folder: folder);
        await station.Ready();
        Assert.Empty(Directory.GetFiles(folder, "*.neu"));
    }

    // ---- Loading ----
    /// <summary>Breaks off after every piece.</summary>
    private sealed class Shaky(byte[] file, bool knowsRanges) : HttpMessageHandler
    {
        public int Requests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            Requests++;
            var from = knowsRanges && request.Headers.Range is { } range ? (int)range.Ranges.Single().From!.Value : 0;
            var isLast = Requests >= 3;
            var answer = new HttpResponseMessage(from > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK) { Content = new StreamContent(new MemoryStream(file, from, isLast ? file.Length - from : (file.Length - from) / 2)) };
            answer.Content.Headers.ContentLength = file.Length - from;
            answer.Headers.ETag = new("\"one\"");
            return Task.FromResult(answer);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Broken_connection_goes_on_where_it_was(bool knowsRanges)
    {
        var file = new byte[500_000];
        new Random(1).NextBytes(file);
        var handler = new Shaky(file, knowsRanges);
        var path = Path.GetTempFileName();
        await new GermanTimetable(new HttpClient(handler), new Microsoft.Extensions.Configuration.ConfigurationManager(), new Clock()).Load(path, new Progress<double>(), default);
        Assert.Equal(file, await File.ReadAllBytesAsync(path));
        Assert.Equal(3, handler.Requests);
    }
}
