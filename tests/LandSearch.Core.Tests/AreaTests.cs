namespace LandSearch.Core.Tests;

public class AreaTests
{
    private static readonly GeoPoint Middle = Maps.Middle;
    private static Walk Walk(Terrain terrain, double limit = 3000, double speed = 1, double radius = 0) => new(terrain, Middle, radius, speed, limit);

    [Fact]
    public void Way_over_open_land_is_never_too_slow_and_nearly_right()
    {
        var walk = Walk(Maps.Empty);
        for (var angle = 0; angle < 360; angle += 7)
            foreach (var metres in new[] { 300.0, 1500, 2800 })
            {
                var place = Middle.Move(metres * Math.Sin(angle * Math.PI / 180), metres * Math.Cos(angle * Math.PI / 180));
                Assert.InRange(walk.To(place)!.Value, metres * 0.90 - 50, metres * 1.003 + 1);
            }
        Assert.Null(walk.To(Middle.Move(3100, 0)));
    }

    [Fact]
    public void Wide_river_is_only_crossed_over_the_bridge()
    {
        static Ground River(double x, double y) => x is > 500 and < 700 ? y is > 1500 and < 1550 ? Ground.Land : Ground.WideWater : Ground.Land;
        var walk = Walk(Maps.Of(River));
        var over = walk.To(Middle.Move(900, 0))!.Value;
        Assert.InRange(over, 2900, 3500); // up to the bridge and back
        Assert.InRange(walk.To(Middle.Move(400, 0))!.Value, 340, 401);
        Assert.Null(Walk(Maps.Of((x, _) => x is > 500 and < 700 ? Ground.WideWater : Ground.Land)).To(Middle.Move(900, 0)));
    }

    /// <summary>A canal that runs across the cells at an angle, only one cell wide.</summary>
    [Fact]
    public void Narrow_water_costs_time_but_does_not_cut_off()
    {
        var walk = Walk(Maps.Of((x, y) => Math.Abs(x + 0.8 * y - 600) < 25 ? Ground.NarrowWater : Ground.Land));
        Assert.InRange(walk.To(Middle.Move(1000, 300))!.Value, 1044 + 200, 1044 + 1200);
    }

    [Fact]
    public void Area_is_a_circle_or_what_can_be_reached_until_now()
    {
        var walk = Walk(Maps.Empty);
        var circle = Area.Of(walk, 1000, 1e6);
        Assert.Single(circle.Rings);
        Assert.InRange(circle.Size, 0.98e6 * Math.PI, 1.02e6 * Math.PI);
        Assert.InRange(Size(circle.Rings[0]), 0.96e6 * Math.PI, 1.04e6 * Math.PI);
        var early = Area.Of(walk, 1000, 300);
        Assert.InRange(early.Size, 0.09e6 * Math.PI, 0.12e6 * Math.PI);
        // The place is not known exactly: around all of it
        Assert.InRange(Area.Of(Walk(Maps.Empty, radius: 500), 1500, 1e6).Size, 2.2e6 * Math.PI, 2.3e6 * Math.PI);
    }

    [Fact]
    public void Lake_is_a_hole_and_wood_is_counted()
    {
        var area = Area.Of(Walk(Maps.Of((x, y) => Math.Sqrt((x - 500) * (x - 500) + y * y) < 200 ? Ground.WideWater : x < 0 ? Ground.Wood : Ground.Land)), 1000, 1e6);
        Assert.Equal(2, area.Rings.Count);
        Assert.Single(area.Rings, ring => Size(ring) > 0);
        Assert.InRange(area.Rings.Sum(Size), 0.94 * area.Size, 1.06 * area.Size);
        Assert.InRange(area.Wood, 0.49, 0.55);
    }

    [Fact]
    public void Place_on_a_jetty_starts_from_the_bank_and_one_in_the_sea_nowhere()
    {
        var bank = Walk(Maps.Of((x, _) => x > -100 ? Ground.WideWater : Ground.Land));
        Assert.True(bank.IsInWater);
        Assert.NotNull(bank.To(Middle.Move(-800, 0)));
        Assert.Empty(Area.Of(Walk(Maps.Of((_, _) => Ground.WideWater)), 1000, 1e6).Rings);
    }

    /// <summary>Every place inside the outline is reached and every place outside is not, except close to the edge.</summary>
    [Fact]
    public void Outline_agrees_with_the_cells_on_random_maps()
    {
        var random = new Random(5);
        for (var round = 0; round < 6; round++)
        {
            var lakes = Enumerable.Range(0, 25).Select(_ => (X: random.NextDouble() * 4000 - 2000, Y: random.NextDouble() * 4000 - 2000, R: 40 + random.NextDouble() * 350)).ToList();
            var walk = Walk(Maps.Of((x, y) => lakes.Any(lake => Math.Sqrt((x - lake.X) * (x - lake.X) + (y - lake.Y) * (y - lake.Y)) < lake.R) ? Ground.WideWater : Ground.Land), 2000);
            var area = Area.Of(walk, 1500, 1400);
            var wrong = 0;
            const int count = 4000;
            for (var i = 0; i < count; i++)
            {
                var place = Middle.Move(random.NextDouble() * 3600 - 1800, random.NextDouble() * 3600 - 1800);
                var cell = walk.Window.Index(place);
                var isReached = walk.Seconds[cell] <= 1400 && walk.Window.Middle(cell).DistanceTo(Middle) <= 1500;
                var inside = area.Rings.Sum(ring => Winding(ring, place)) != 0;
                if (inside != isReached) wrong++;
            }
            Assert.InRange(wrong, 0, count * 0.03);
        }
    }

    private static double Size(IReadOnlyList<GeoPoint> ring)
    {
        var points = ring.Select(place => place.From(Middle)).ToList();
        return points.Select((a, i) => (a, b: points[(i + 1) % points.Count])).Sum(side => side.a.X * side.b.Y - side.b.X * side.a.Y) / 2;
    }

    private static int Winding(IReadOnlyList<GeoPoint> ring, GeoPoint place)
    {
        var count = 0;
        for (var i = 0; i < ring.Count; i++)
        {
            var (a, b) = (ring[i], ring[(i + 1) % ring.Count]);
            if (a.Latitude <= place.Latitude == b.Latitude <= place.Latitude) continue;
            var x = a.Longitude + (place.Latitude - a.Latitude) / (b.Latitude - a.Latitude) * (b.Longitude - a.Longitude);
            if (x > place.Longitude) count += b.Latitude > a.Latitude ? 1 : -1;
        }
        return count;
    }

    // ---- Persons and zones ----
    [Fact]
    public void Distances_are_those_of_the_study()
    {
        var dementia = PersonType.ById("dementia")!;
        Assert.Equal(500, dementia.Distance(30, Surroundings.Town));
        Assert.Equal(1200, dementia.Distance(50, Surroundings.Country));
        Assert.Equal(1700, dementia.Distance(50, Surroundings.Unknown)); // the larger one
        Assert.Equal(600, PersonType.ById("child")!.Distance(50, Surroundings.Country), 3); // between 0.5 at 40 % and 0.7 at 60 %
        foreach (var type in PersonType.All)
            foreach (var around in Enum.GetValues<Surroundings>())
                Assert.True(type.Distance(30, around) <= type.Distance(50, around) && type.Distance(50, around) <= type.Distance(80, around), type.Id);
    }

    [Fact]
    public void Limit_of_the_unit_cuts_the_area_and_is_told()
    {
        var seen = new LastSeen(Middle, 0, 0, PersonType.ById("dementia")!, Surroundings.Town, Travel.ById("foot")!);
        var walk = new Walk(Maps.Empty, Middle, 0, seen.Speed, 1000);
        var zones = Zones.Find(seen, walk, 1e5, 1000);
        Assert.Equal([500, 1000], zones.Select(zone => zone.Distance));
        var report = LandWords.Describe(seen, walk, zones, 1e5, 1e5, 1000);
        Assert.Contains(report.Warnings, line => line.Contains("Höchstentfernung von 1,0 km") && line.Contains("8 von 10") && line.Contains("5,0 km"));
        Assert.Equal("Zuerst 0,8 km² absuchen", report.Title);
        walk = new(Maps.Empty, Middle, 0, seen.Speed, 10000);
        Assert.Empty(LandWords.Describe(seen, walk, Zones.Find(seen, walk, 1e5, 10000), 1e5, 1e5, 10000).Warnings);
    }

    [Fact]
    public void Shortly_after_the_last_sight_the_area_is_smaller()
    {
        var seen = new LastSeen(Middle, 0, 0, PersonType.ById("walker")!, Surroundings.Unknown, Travel.ById("foot")!);
        var walk = new Walk(Maps.Empty, Middle, 0, seen.Speed, 10000);
        var report = LandWords.Describe(seen, walk, Zones.Find(seen, walk, 600, 10000), 300, 600, 10000);
        Assert.Contains("Bis 1,0 km", report.Value); // what is drawn until the end of its time, not what counts at this moment
        Assert.Contains(report.Details, line => line.Contains("wächst noch"));
    }

    /// <summary>Exactly at a step of the statistics the next zone is gone, too.</summary>
    [Theory]
    [InlineData(500, 1)]
    [InlineData(1000, 2)]
    [InlineData(5300, 3)]
    public void Cut_is_told_also_exactly_at_a_step(double most, int zones)
    {
        var seen = new LastSeen(Middle, 0, 0, PersonType.ById("despondent")!, Surroundings.Unknown, Travel.ById("foot")!);
        var walk = new Walk(Maps.Empty, Middle, 0, seen.Speed, most);
        var found = Zones.Find(seen, walk, 1e5, most);
        Assert.Equal(zones, found.Count);
        Assert.Contains(LandWords.Describe(seen, walk, found, 1e5, 1e5, most).Warnings, line => line.Contains("Höchstentfernung"));
    }

    [Fact]
    public void Nothing_is_drawn_beyond_the_limit_and_the_text_agrees_with_the_area()
    {
        foreach (var (radius, until) in new[] { (1500.0, 1e5), (50, 1e5), (1500, 300), (0, 300) })
        {
            var seen = new LastSeen(Middle, radius, 0, PersonType.ById("dementia")!, Surroundings.Town, Travel.ById("foot")!);
            var walk = new Walk(Maps.Empty, Middle, radius, seen.Speed, 2000 + radius);
            var zones = Zones.Find(seen, walk, until, 2000);
            Assert.All(zones.SelectMany(zone => zone.Area.Rings).SelectMany(ring => ring), place => Assert.InRange(place.DistanceTo(Middle), 0, 2040));
            var drawn = zones[0].Area.Rings[0].Max(place => place.DistanceTo(Middle));
            var told = System.Text.RegularExpressions.Regex.Match(LandWords.Describe(seen, walk, zones, 0, until, 2000).Value, @"Bis ([\d,]+) (k?)m");
            Assert.InRange(double.Parse(told.Groups[1].Value.Replace(',', '.'), System.Globalization.CultureInfo.InvariantCulture) * (told.Groups[2].Value == "k" ? 1000 : 1), drawn * 0.92 - 60, drawn * 1.02 + 60);
        }
    }

    [Fact]
    public void Tiny_island_keeps_its_area()
    {
        var walk = Walk(Maps.Of((x, y) => Math.Abs(x) < 14 && Math.Abs(y) < 14 ? Ground.Land : Ground.WideWater));
        Assert.All(Area.Of(walk, 1000, 1e6).Rings, ring => Assert.True(ring.Count >= 3));
        Assert.NotEmpty(Area.Of(walk, 1000, 1e6).Rings);
    }

    /// <summary>The other bank is near, its bridge is not.</summary>
    [Fact]
    public void Other_bank_counts_if_the_bridge_is_far_away()
    {
        var map = Maps.Of((x, y) => x is > 200 and < 500 ? y is > 6000 and < 6060 ? Ground.Land : Ground.WideWater : Ground.Land);
        var other = Middle.Move(700, 0);
        Assert.Null(new Walk(map, Middle, 0, 1, 2000).To(other));
        var walk = new Walk(map, Middle, 0, 1, 2000, 9000);
        Assert.InRange(walk.To(other)!.Value, 11000, 13000);
        Assert.Null(walk.To(Middle.Move(0, 3000))); // the limit still holds
        Assert.Equal(0, Area.Of(walk, 2000, 1e6).CutOff);
        var early = Area.Of(walk, 2000, 5000);
        Assert.InRange(early.CutOff, 2e6, 6e6);
        Assert.True(early.Water > 1e6);
        var seen = new LastSeen(Middle, 0, 0, PersonType.ById("dementia")!, Surroundings.Town, Travel.ById("foot")!);
        Assert.Contains(LandWords.Describe(seen, walk, Zones.Find(seen, walk, 5000, 2000), 4700, 5000, 2000).Details, line => line.Contains("am anderen Ufer"));
    }

    [Fact]
    public void Texts_do_not_contradict_themselves()
    {
        string All(string what, double radius, double most, double hours, string travel = "foot", double span = 0)
        {
            var seen = new LastSeen(Middle, radius, 0, PersonType.ById(what)!, Surroundings.Unknown, Travel.ById(travel)!) { Latest = span };
            var walk = new Walk(Maps.Empty, Middle, radius, seen.Speed, most + radius);
            var report = LandWords.Describe(seen, walk, Zones.Find(seen, walk, hours * 3600 + 300, most), hours * 3600, hours * 3600 + 300, most);
            return string.Join('\n', [report.Title, report.Value, .. report.Warnings, .. report.Details, .. report.Hints]);
        }
        Assert.DoesNotContain("Höchstentfernung", All("developmental", 50, 10000, 8)); // 10.0 km and 50 m more
        Assert.Contains("müsste es bis", All("dementia", 1500, 5500, 8));
        Assert.DoesNotContain("Danach", All("dementia", 50, 10000, 0.1, "slow"));
        Assert.Contains("bis zu 30,0 Stunden", All("child", 50, 10000, 30, span: 22 * 3600));
    }

    /// <summary>The real map of Germany at places that everybody can check.</summary>
    [Fact]
    public void Map_of_Germany_agrees_with_known_places()
    {
        static double? Way((double, double) from, (double, double) to) => new Walk(Terrain.Germany, new(from.Item1, from.Item2), 0, 1, 12000, 30000).To(new(to.Item1, to.Item2));
        Assert.InRange(Way((53.547, 9.968), (53.540, 9.964))!.Value, 700, 2500); // through the old Elbe tunnel in Hamburg
        Assert.InRange(Way((53.1690, 8.6200), (53.1650, 8.6170))!.Value, 400, 4000); // ferry Vegesack - Lemwerder
        Assert.InRange(Way((50.9413, 6.9583), (50.9410, 6.9700))!.Value, 700, 2500); // bridge at the cathedral of Cologne
        Assert.Null(Way((53.6260, 7.1600), (53.7000, 7.1500))); // Norddeich - Norderney
        foreach (var (latitude, longitude, isWater) in new[] { (54.52, 12.50, true), (54.6, 6.8, true), (47.62, 9.38, true), (53.6370, 7.1550, true), (54.62, 8.95, false), (53.40, 7.10, false), (53.05, 8.90, false), (52.52, 13.40, false) })
            Assert.True(isWater == new Walk(Terrain.Germany, new(latitude, longitude), 0, 1, 1000).IsInWater, $"water {latitude} {longitude}");
        foreach (var (latitude, longitude, isGermany) in new[] { (50.08, 14.43, false), (48.85, 2.35, false), (47.37, 8.54, false), (53.37, 7.2, true), (54.9, 8.33, true), (47.55, 10.02, true), (51.15, 14.99, true), (50.77, 6.08, true), (53.55, 6.75, true) })
            Assert.True(isGermany == Terrain.Contains(new(latitude, longitude)), $"Germany {latitude} {longitude}");
    }
}
