using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace LandSearch.Server.Tests;

public class DrawingTests
{
    private static async Task Until(Func<bool> condition, string what)
    {
        for (var i = 0; i < 150; i++)
        {
            if (condition()) return;
            await Task.Delay(100);
        }
        throw new TimeoutException(what);
    }

    /// <summary>The click itself returns at once.</summary>
    private static async Task Draw(HttpClient client, string mission = World.Mission)
    {
        await client.Put("/api/drawing", new { mission });
        await Until(() => !Told(client).Result.StartsWith("Wird gezeichnet"), "drawn or told why not");
    }

    [Fact]
    public async Task Nothing_is_drawn_without_a_click_and_nothing_stays_after_the_end()
    {
        await using var station = new Station();
        var client = await station.Ready();
        Assert.Contains("keine Suche", await client.PutAsJsonAsync("/api/drawing", new { mission = World.Mission }).Refused());
        await Station.Save(client, Station.Input());
        await client.Get("/api/search");
        await Task.Delay(3500);
        Assert.Empty(station.World.Map);
        Assert.Contains("läuft nicht mehr", await client.PutAsJsonAsync("/api/drawing", new { mission = "other" }).Refused());
        await Draw(client);
        Assert.NotEmpty(station.World.Map);
        Assert.All(station.World.Map.Values, item => Assert.Matches(@"^(Zuerst|Danach) absuchen, Stand \d\d:\d\d Uhr$", item.Title));
        Assert.All(station.World.Map.Values, item => Assert.Contains("kein amtliches Suchgebiet", item.Description));
        var drawing = (await client.Get("/api/search")).GetProperty("drawing");
        Assert.Contains("Gezeichnet, Stand", drawing.Text("text"));
        await client.DeleteAsync("/api/search");
        await Until(() => station.World.Map.IsEmpty, "removed with the search");
        Assert.Equal(JsonValueKind.Undefined, (await client.Get("/api/search")).ValueKind);
    }

    [Fact]
    public async Task New_area_replaces_the_old_one_also_when_no_page_is_open()
    {
        await using var station = new Station(updateEvery: 5);
        var client = await station.Ready();
        await Station.Save(client, Station.Input());
        await Draw(client);
        var first = station.World.Map.Keys.ToHashSet();
        var count = first.Count;
        await Until(() => !station.World.Map.IsEmpty && station.World.Map.Keys.All(id => !first.Contains(id)), "drawn again");
        Assert.InRange(station.World.Map.Count, 1, count + 5); // and not both of them
        await client.DeleteAsync("/api/drawing");
        await Until(() => station.World.Map.IsEmpty, "removed");
    }

    private static async Task<string> Told(HttpClient client) => await client.Get("/api/drawing") is { ValueKind: JsonValueKind.Object } view ? view.Text("text")! : "";
    private static async Task<bool> IsFailed(HttpClient client) => (await client.Get("/api/drawing")).GetProperty("failed").GetBoolean();
    /// <summary>Everything on the map belongs to one drawing.</summary>
    private static bool IsOne(World world) => world.Map.Values.Select(item => item.Description).Distinct().Count() == 1;

    [Fact]
    public async Task Lost_answer_is_looked_up_and_not_drawn_again()
    {
        var world = new World { DrawingFails = 0 };
        await using var station = new Station(world);
        var client = await station.Ready();
        await Station.Save(client, Station.Input());
        await Draw(client); // it is drawn, but the answer gets lost
        Assert.NotEmpty(world.Map);
        Assert.True(await IsFailed(client));
        Assert.Contains("nicht bestätigt", await Told(client));
        await Until(() => Told(client).Result.StartsWith("Gezeichnet"), "found by its mark");
        Assert.True(IsOne(world));
        await client.DeleteAsync("/api/drawing");
        await Until(() => world.Map.IsEmpty, "removed");
        await Until(() => Told(client).Result == "", "nothing to say any more");
    }

    /// <summary>The power went off during a drawing, and the first question after the start gets no answer.</summary>
    [Fact]
    public async Task Unknown_drawing_stays_noted_until_UAV_BOS_has_answered()
    {
        var world = new World { DrawingFails = 0 };
        string folder;
        await using (var station = new Station(world))
        {
            folder = station.Folder;
            var client = await station.Ready();
            await Station.Save(client, Station.Input());
            world.FindingFails = true;
            await Draw(client);
        }
        Assert.NotEmpty(world.Map);
        // Ten minutes ago
        new Database(new(folder)).Execute("UPDATE drawing SET drawn_at = drawn_at - 600, area = area - 600, until = until - 600");
        var before = world.Map.Keys.ToHashSet();
        world.DrawingFails = null;
        await using var again = new Station(world, folder);
        var next = await again.Ready();
        await Task.Delay(4000);
        world.FindingFails = false;
        await Until(() => !world.Map.IsEmpty && world.Map.Keys.All(id => !before.Contains(id)), "the old one is gone");
        await Until(() => Told(next).Result.StartsWith("Gezeichnet"), "drawn");
        Assert.True(IsOne(world));
    }

    [Fact]
    public async Task Area_that_can_not_be_removed_is_told_after_the_end_of_the_search()
    {
        var world = new World();
        await using var station = new Station(world);
        var client = await station.Ready();
        await Station.Save(client, Station.Input());
        await Draw(client);
        world.RemovingFails = true;
        await client.DeleteAsync("/api/search");
        await Until(() => Told(client).Result.Contains("steht noch in UAV-BOS"), "told without a search");
        Assert.True(await IsFailed(client));
        world.RemovingFails = false;
        await Until(() => world.Map.IsEmpty && Told(client).Result == "", "removed as soon as possible");
    }

    [Fact]
    public async Task Removing_goes_on_where_it_was_stopped()
    {
        var world = new World();
        await using var station = new Station(world, updateEvery: 5);
        var client = await station.Ready();
        await Station.Save(client, Station.Input());
        await Draw(client);
        var (first, count) = (world.Map.Keys.ToHashSet(), world.Map.Count);
        Assert.True(count >= 2);
        // UAV-BOS lets one through at a time
        world.MostRemoved = 1;
        await Until(() => first.Count(world.Map.ContainsKey) == count - 1, "one is gone");
        Assert.True(world.Map.Count >= count); // the new one stands already
        world.MostRemoved = 1;
        await Until(() => first.Count(world.Map.ContainsKey) == count - 2, "the next one, not the same again");
        world.MostRemoved = int.MaxValue;
        await Until(() => !world.Map.IsEmpty && IsOne(world), "only one area is left");
    }

    [Fact]
    public async Task Part_of_an_area_is_not_told_as_all_of_it()
    {
        var world = new World();
        await using var station = new Station(world, updateEvery: 8);
        var client = await station.Ready();
        await Station.Save(client, Station.Input());
        await Draw(client);
        var before = world.Map.Keys.ToHashSet();
        world.NotTaken = 1; // "Zuerst"
        await Until(() => Told(client).Result.Contains("1 von"), "told");
        Assert.True(await IsFailed(client));
        await Until(() => world.Map.Keys.All(before.Contains), "the part is taken away again");
        Assert.Contains(world.Map.Values, item => item.Title.StartsWith("Zuerst")); // the whole one before still stands
        Assert.Contains("Dort steht noch das Gebiet von", await Told(client));
        world.NotTaken = 0;
        await Until(() => Told(client).Result.StartsWith("Gezeichnet"), "drawn with the next calculation");
    }

    [Fact]
    public async Task Click_during_a_slow_drawing_counts()
    {
        var world = new World { DrawingTakes = TimeSpan.FromSeconds(2) };
        await using var station = new Station(world);
        var client = await station.Ready();
        await Station.Save(client, Station.Input());
        await client.Put("/api/drawing", new { mission = World.Mission });
        await Task.Delay(500);
        await client.Put("/api/drawing", new { mission = World.OtherMission });
        await Until(() => !world.Map.IsEmpty && world.Map.Keys.All(id => id.StartsWith(World.OtherMission)), "only in the other mission");
        await Until(() => client.Get("/api/drawing").Result.Text("name") == "Andere" && Told(client).Result.StartsWith("Gezeichnet"), "and told like that");
        // Once more, and away with it before it stands
        await client.Put("/api/drawing", new { mission = World.Mission });
        await Task.Delay(500);
        await client.DeleteAsync("/api/drawing");
        await Until(() => world.Map.IsEmpty && Told(client).Result == "", "nothing left and nothing told");
    }

    private static async Task<bool> IsDrawn(HttpClient client) => await client.Get("/api/drawing") is { ValueKind: JsonValueKind.Object } view && view.GetProperty("isDrawn").GetBoolean();

    /// <summary>Stopped in the middle of the removal, and chosen again for the same area.</summary>
    [Fact]
    public async Task Half_removed_area_is_not_told_as_drawn()
    {
        var world = new World();
        await using var station = new Station(world);
        var client = await station.Ready();
        await Station.Save(client, Station.Input());
        await Draw(client);
        var count = world.Map.Count;
        world.MostRemoved = 1;
        await client.DeleteAsync("/api/drawing");
        await Until(() => world.Map.Count == count - 1, "one is gone");
        world.MostRemoved = int.MaxValue;
        await client.Put("/api/drawing", new { mission = World.Mission });
        await Until(() => IsDrawn(client).Result, "drawn again");
        Assert.Contains(world.Map.Values.GroupBy(item => item.Description), group => group.Count() == count);
        await Until(() => world.Map.Count == count && IsOne(world), "all of it and nothing else");
    }

    [Fact]
    public async Task Click_during_the_pause_does_not_hide_the_old_area()
    {
        var world = new World { RetryAfter = 6 };
        await using var station = new Station(world);
        var client = await station.Ready();
        await Station.Save(client, Station.Input());
        await Draw(client);
        world.MostRemoved = 0;
        await client.DeleteAsync("/api/drawing");
        await Task.Delay(1000);
        // The other mission: nothing is there, and the old area stands in the first one
        await client.Put("/api/drawing", new { mission = World.OtherMission });
        for (var i = 0; i < 20; i++)
        {
            Assert.False(await IsDrawn(client));
            await Task.Delay(100);
        }
        Assert.Contains("keine weiteren Anfragen", await Told(client));
        Assert.Contains("In der vorigen Mission steht noch", await Told(client));
        Assert.True(await IsFailed(client));
        world.MostRemoved = int.MaxValue;
        await Until(() => IsDrawn(client).Result && world.Map.Keys.All(id => id.StartsWith(World.OtherMission)), "after the pause");
    }

    [Fact]
    public async Task Slow_removal_does_not_stand_in_the_way()
    {
        var world = new World();
        await using var station = new Station(world);
        var client = await station.Ready();
        await Station.Save(client, Station.Input());
        await Draw(client);
        var first = world.Map.Keys.ToHashSet();
        world.RemovingTakes = TimeSpan.FromSeconds(3);
        // Another place: the new area stands before all of the old one is gone, and until then the page does not say that it is drawn
        var other = Station.Input();
        other["radius"] = 500;
        await Station.Save(client, other);
        Assert.False(await IsDrawn(client));
        await Until(() => IsDrawn(client).Result, "drawn");
        Assert.Contains(world.Map.Keys, first.Contains);
        // A click is answered at once
        var watch = System.Diagnostics.Stopwatch.StartNew();
        await client.DeleteAsync("/api/drawing");
        Assert.True(watch.Elapsed.TotalSeconds < 1, $"{watch.Elapsed}");
        Assert.Contains("gerade aus UAV-BOS entfernt", await Told(client));
        // A new search has nothing drawn
        await client.DeleteAsync("/api/search");
        await Station.Save(client, Station.Input(2));
        Assert.False(await IsDrawn(client));
        world.RemovingTakes = TimeSpan.Zero;
        await Until(() => world.Map.IsEmpty && Told(client).Result == "", "all gone");
    }

    /// <summary>UAV-BOS is still drawing while the program looks whether it has.</summary>
    [Fact]
    public async Task Import_that_goes_on_is_not_forgotten()
    {
        var world = new World { AppearsSlowly = TimeSpan.FromSeconds(1) };
        await using var station = new Station(world);
        var client = await station.Ready();
        await Station.Save(client, Station.Input());
        await client.Put("/api/drawing", new { mission = World.Mission });
        await Until(() => world.Map.Count == 2, "half of it");
        world.AppearsSlowly = null;
        await Until(() => IsDrawn(client).Result, "complete in the end");
        Assert.Equal(1, world.Drawings);
        // Once more, and stopped in between: what comes later is removed, too
        await client.DeleteAsync("/api/drawing");
        await Until(() => world.Map.IsEmpty, "empty");
        world.AppearsSlowly = TimeSpan.FromSeconds(1.5);
        await client.Put("/api/drawing", new { mission = World.Mission });
        await Until(() => world.Map.Count == 1, "the first one");
        await client.DeleteAsync("/api/drawing");
        await Task.Delay(8000);
        await Until(() => world.Map.IsEmpty && Told(client).Result == "", "nothing is left");
        await Task.Delay(1000);
        Assert.Empty(world.Map);
    }

    [Fact]
    public async Task Lost_request_is_no_false_alarm()
    {
        var world = new World { DrawingIsLost = true };
        await using var station = new Station(world);
        var client = await station.Ready();
        await Station.Save(client, Station.Input());
        await Draw(client);
        Assert.True(await IsFailed(client)); // nothing stands there
        world.DrawingIsLost = false;
        await Until(() => IsDrawn(client).Result, "drawn");
        Assert.False(await IsFailed(client));
        await Until(() => !Told(client).Result.Contains("blieb ohne Antwort"), "nothing has come after a while");
        Assert.True(IsOne(world));
    }

    [Fact]
    public async Task Reopened_search_is_drawn_again()
    {
        var world = new World();
        await using var station = new Station(world);
        var client = await station.Ready();
        await Station.Save(client, Station.Input());
        await Draw(client);
        await client.DeleteAsync("/api/search");
        await Until(() => world.Map.IsEmpty, "removed");
        await client.Post("/api/search/reopen", new { });
        await Until(() => IsDrawn(client).Result && !world.Map.IsEmpty, "drawn again");
        // But not a new one
        await client.DeleteAsync("/api/search");
        await Until(() => world.Map.IsEmpty, "removed again");
        await Station.Save(client, Station.Input(2));
        await Task.Delay(4000);
        Assert.Empty(world.Map);
    }

    /// <summary>The place is corrected to the middle of Lake Constance while nobody knows whether the first area was drawn.</summary>
    [Fact]
    public async Task Unknown_drawing_is_told_also_without_an_area()
    {
        var world = new World { DrawingFails = 0 };
        await using var station = new Station(world);
        var client = await station.Ready();
        await Station.Save(client, Station.Input());
        world.FindingFails = true;
        await Draw(client);
        var lake = Station.Input();
        lake["place"] = new[] { 47.62, 9.38 };
        await Station.Save(client, lake);
        await Until(() => Told(client).Result.Contains("gibt es kein Gebiet"), "no area");
        Assert.Contains("Vielleicht steht dort noch", await Told(client));
        Assert.True(await IsFailed(client));
        world.FindingFails = false;
        await Until(() => world.Map.IsEmpty && !IsFailed(client).Result, "found and removed");
    }

    [Fact]
    public async Task Lost_answer_to_a_removal_leaves_no_whole_area()
    {
        var world = new World();
        await using var station = new Station(world);
        var client = await station.Ready();
        await Station.Save(client, Station.Input());
        await Draw(client);
        var count = world.Map.Count;
        world.RemovalAnswerIsLost = true;
        await client.DeleteAsync("/api/drawing");
        await Until(() => world.Map.Count == count - 1, "one is gone, and nobody knows");
        await client.Put("/api/drawing", new { mission = World.Mission });
        await Until(() => IsDrawn(client).Result, "drawn");
        Assert.Contains(world.Map.Values.GroupBy(item => item.Description), group => group.Count() == count);
        await Until(() => world.Map.Count == count && IsOne(world), "and only this one");
    }

    [Fact]
    public async Task Nothing_is_sent_any_more_after_a_stop()
    {
        var world = new World();
        await using var station = new Station(world);
        var client = await station.Ready();
        await Station.Save(client, Station.Input());
        // The click asks for the missions, and the loop once more before it draws
        var click = client.Put("/api/drawing", new { mission = World.Mission });
        await click;
        world.MissionsTake = TimeSpan.FromSeconds(3);
        await Until(() => IsDrawn(client).Result, "drawn");
        var other = Station.Input(1.5);
        await Station.Save(client, other);
        await Task.Delay(1500);
        await client.DeleteAsync("/api/drawing");
        Assert.NotEqual("", await Told(client)); // it is on its way
        var drawings = world.Drawings;
        await Until(() => world.Map.IsEmpty && Told(client).Result == "", "removed");
        await Task.Delay(3000);
        Assert.Equal(drawings, world.Drawings);
        Assert.Empty(world.Map);
    }

    [Fact]
    public async Task Failing_database_does_not_end_the_drawing()
    {
        var world = new World();
        await using var station = new Station(world, updateEvery: 6);
        var client = await station.Ready();
        await Station.Save(client, Station.Input());
        await Draw(client);
        var first = world.Map.Keys.ToHashSet();
        var database = new Database(new(station.Folder));
        database.Execute("ALTER TABLE drawing RENAME TO gone");
        await Task.Delay(4000);
        // The start of a second one would create an empty table, so it is put back by hand
        database.Execute("DROP TABLE IF EXISTS drawing");
        database.Execute("ALTER TABLE gone RENAME TO drawing");
        await Until(() => !world.Map.IsEmpty && world.Map.Keys.All(id => !first.Contains(id)), "renewed");
        await client.DeleteAsync("/api/search");
        await Until(() => world.Map.IsEmpty, "removed at the end");
    }

    [Fact]
    public async Task Closed_mission_is_told()
    {
        var world = new World();
        await using var station = new Station(world, updateEvery: 5);
        var client = await station.Ready();
        await Station.Save(client, Station.Input());
        await Draw(client);
        world.Running.Remove(World.Mission);
        await Until(() => Told(client).Result.Contains("Übung: Diese Mission läuft nicht mehr"), "told");
        await Until(() => world.Map.IsEmpty, "removed there");
        Assert.True(await IsFailed(client));
    }

    [Fact]
    public async Task Problems_are_told()
    {
        var world = new World { DrawingFails = 403 };
        await using var station = new Station(world);
        var client = await station.Ready();
        await Station.Save(client, Station.Input());
        await Draw(client);
        Assert.Contains("map_elements:write", (await client.Get("/api/search")).GetProperty("drawing").Text("text"));
        Assert.Contains("steht jetzt keins", await Told(client));
    }

    /// <summary>What really goes to UAV-BOS.</summary>
    [Fact]
    public async Task Request_to_UAV_BOS_is_a_correct_import()
    {
        var folder = Directory.CreateTempSubdirectory("landsuche-kml-").FullName;
        var settings = new SettingsStore(new Database(new(folder)));
        settings.Update(current => current with { UavBosUrl = "https://uavbos.test", UavBosKey = "key" });
        var handler = new Capture();
        var uavBos = new UavBos(new HttpClient(handler), settings, new Clock());
        var ids = await uavBos.Draw("mission-1", [new("Zuerst <1>", [new(53.1, 7.1), new(53.2, 7.1), new(53.2, 7.3)], true, true), new("Linie", [new(53.1, 7.1), new(53.2, 7.2)], false, false)], "Text & mehr", CancellationToken.None);
        Assert.Equal(["a", "b"], ids);
        Assert.Equal("https://uavbos.test/v1/missions/mission-1/map-elements/import", handler.Address);
        var kml = System.Xml.Linq.XDocument.Parse(JsonDocument.Parse(handler.Body!).RootElement.GetProperty("kml").GetString()!);
        System.Xml.Linq.XNamespace name = "http://www.opengis.net/kml/2.2";
        Assert.Equal(["Zuerst <1>", "Linie"], kml.Descendants(name + "name").Select(item => item.Value));
        var rings = kml.Descendants(name + "LinearRing").Select(ring => ring.Value.Split(' ')).Single();
        Assert.Equal(4, rings.Length);
        Assert.Equal(rings[0], rings[^1]); // closed
        Assert.Equal("7.100000,53.100000", rings[0]); // longitude first
        Assert.Single(kml.Descendants(name + "LineString"));
    }

    private sealed class Capture : HttpMessageHandler
    {
        public string? Address, Body;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            (Address, Body) = (request.RequestUri!.ToString(), request.Content is null ? null : await request.Content.ReadAsStringAsync(stop));
            return new(HttpStatusCode.Created) { Content = JsonContent.Create(new { data = new { created = new[] { new { id = "a" }, new { id = "b" } } } }) };
        }
    }
}
