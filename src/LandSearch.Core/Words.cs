using System.Globalization;

namespace LandSearch.Core;

/// <summary>What the page says about the area.</summary>
public sealed record Report(string Title, string Value, IReadOnlyList<string> Details, IReadOnlyList<string> Hints, IReadOnlyList<string> Basis, IReadOnlyList<string> Warnings);

/// <param name="Percent">So many of a hundred were found within this distance.</param>
/// <param name="Distance">Metres from the middle of the last known place, after the limit of the unit. How exactly the place is known is part of it.</param>
/// <param name="Found">Distance of the statistics, metres.</param>
public sealed record Zone(string Id, double Percent, double Distance, double Found, Area Area);

public sealed record LastSeen(GeoPoint Place, double Radius, double Earliest, PersonType What, Surroundings Surroundings, Travel Travel)
{
    /// <summary>Latest time at which the person was there.</summary>
    public double Latest { get; init; } = Earliest;
    public double Speed => Travel.Speed > 0 ? Travel.Speed : What.Speed;
    /// <summary>There are no numbers for persons on a bicycle: an assumption.</summary>
    public double Factor => Travel.Id == "bike" ? 3 : 1;
}

/// <summary>The search area in three zones, one inside the other.</summary>
public static class Zones
{
    private static readonly (string Id, double Percent)[] Steps = [("first", 30), ("then", 50), ("rest", 80)];

    /// <param name="until">The area counts until this time.</param>
    /// <param name="most">Farthest distance that the unit has set, metres.</param>
    public static IReadOnlyList<Zone> Find(LastSeen seen, Walk walk, double until, double most)
    {
        var zones = new List<Zone>();
        foreach (var (id, percent) in Steps)
        {
            var found = Math.Max(SmallestDistance, seen.What.Distance(percent, seen.Surroundings) * seen.Factor);
            var distance = Math.Min(found + seen.Radius, most);
            // Cut off by the setting: a second zone of the same size says nothing
            if (zones.Count > 0 && distance <= zones[^1].Distance) break;
            zones.Add(new(id, percent, distance, found, Area.Of(walk, distance, until - seen.Earliest)));
        }
        return zones;
    }

    /// <summary>Distance of the widest zone without the limit of the unit, metres.</summary>
    public static double Widest(LastSeen seen) => seen.What.Distance(Steps[^1].Percent, seen.Surroundings) * seen.Factor + seen.Radius;

    /// <summary>Many are found where they were last seen. Less than this is no area for a drone, metres.</summary>
    private const double SmallestDistance = 200;
}

public static class LandWords
{
    private static readonly NumberFormatInfo German = new() { NumberDecimalSeparator = ",", NumberGroupSeparator = "." }; // a small server may not have the language data

    /// <summary>Square metres that a M30T sees with the thermal camera in 50 m height at 8 m/s in 20 minutes over the area.</summary>
    public const double PerBattery = 340_000;

    public static string Number(double value, int digits = 0) => value.ToString($"N{digits}", German);

    public static string Length(double metres) => metres < 995 ? $"{Number(Math.Round(metres / 10) * 10)} m" : $"{Number(metres / 1000, 1)} km";

    public static string Size(double squareMetres) => squareMetres < 95_000 ? $"{Number(Math.Max(1, squareMetres / 10_000))} ha" : $"{Number(squareMetres / 1e6, squareMetres < 9.95e6 ? 1 : 0)} km²";

    public static string Hours(double seconds) => seconds < 5400 ? $"{Number(seconds / 60)} min" : seconds < 172800 ? $"{Number(seconds / 3600, 1)} Stunden" : $"{Number(seconds / 86400)} Tage";

    /// <summary>The North Sea with its flats, roughly. The map knows only high water.</summary>
    private static bool IsAtNorthSea(GeoPoint place) => place is { Latitude: > 53.2, Longitude: < 9.2 };

    public static Report Nothing(GeoPoint place, bool isInWater) => isInWater
        ? new("Die Stelle liegt im Wasser", "Dieses Programm sucht nur an Land.", ["Tippe die Stelle am Ufer an, an der die Person zuletzt war.", "Ist sie vielleicht im Wasser: sofort Leitstelle und Wasserrettung, in Ostfriesland dazu die Gewässer-Drift.", .. IsAtNorthSea(place) ? new[] { "Das Watt zählt hier als Wasser. Ist die Person bei Niedrigwasser ins Watt gegangen: sofort Leitstelle und Seenotleitung (MRCC Bremen)." } : []], [], [], [])
        : new("Außerhalb von Deutschland", "Dafür hat das Programm keine Karte.", ["Tippe einen Ort in Deutschland an."], [], [], []);

    public static Report Describe(LastSeen seen, Walk walk, IReadOnlyList<Zone> zones, double now, double until, double most)
    {
        var first = zones[0];
        var elapsed = Math.Max(0, now - seen.Earliest);
        // The area is drawn for the end of its time
        var reach = Math.Max(0, until - seen.Earliest) * seen.Speed + seen.Radius;
        var details = new List<string>();
        var warnings = new List<string>();
        var isGrowing = reach < zones[^1].Distance;
        if (reach < first.Distance) details.Add($"Seit der letzten Sichtung kann die Person erst bis etwa {Length(reach)} gekommen sein. Das Gebiet wächst noch.");
        if (zones.Count > 1 && zones[1].Area.Size > first.Area.Size * 1.02) details.Add($"Danach bis {Length(Math.Min(zones[1].Distance, reach))}, zusammen {Size(zones[1].Area.Size)}.");
        var source = seen.Factor > 1 ? "Annahme" : "Statistik";
        details.Add($"{source}: {string.Join(", ", zones.Select(zone => $"{Number(zone.Percent / 10)} von 10 bis {Length(zone.Found)}"))} gefunden{(seen.Radius >= 150 ? $", dazu {Length(seen.Radius)}, weil die Stelle nicht genauer bekannt ist" : "")}.");
        if (first.Area.Wood >= 0.05) details.Add($"{Number(first.Area.Wood * 100)} % davon sind Wald. Dort sieht die Kamera kaum etwas: Trupps und Hunde einplanen.");

        var widest = zones[^1].Area;
        if (widest.CutOff > 0.02 * widest.Size) details.Add($"{Size(widest.CutOff)} am anderen Ufer sind nicht dabei: Zu Fuß war dafür bisher keine Zeit, oder es gibt keine Brücke in der Nähe. Mit Bus, Auto oder Boot kann die Person trotzdem dort sein.");
        if (IsAtNorthSea(seen.Place) && widest.Water > 0.1 * widest.Size) details.Add("Das Watt ist nicht dabei. Bei Niedrigwasser kann die Person hinausgegangen sein: sofort Leitstelle und Seenotleitung (MRCC Bremen) fragen.");
        if (widest.Rings.SelectMany(ring => ring).Any(place => !Terrain.Contains(place, 0))) details.Add("Das Gebiet reicht über die Grenze. Dort fehlen in der Karte Wasser und Wald.");

        var hints = new List<string> { "Haus, Keller, Garten, Schuppen und Auto noch einmal gründlich prüfen, auch wenn dort schon gesucht wurde." };
        hints.AddRange(seen.What.HintsFor(seen.Surroundings));

        var found = Zones.Widest(seen) - seen.Radius;
        if (found > most && Length(found) != Length(most)) warnings.Add($"Das Gebiet endet an eurer Höchstentfernung von {Length(most)}. 8 von 10 wurden erst innerhalb von {Length(found)} gefunden.");
        else if (Zones.Widest(seen) > most * 1.05) warnings.Add($"Das Gebiet endet an eurer Höchstentfernung von {Length(most)}. Weil die Stelle nur ungefähr bekannt ist, müsste es bis {Length(Zones.Widest(seen))} reichen.");
        if (seen.Factor > 1) warnings.Add("Für Personen mit Fahrrad gibt es keine brauchbare Statistik. Die Entfernungen sind mit dem Dreifachen zu Fuß angenommen.");
        // The drone is often only called after the police have searched on their own for hours
        if (elapsed > 5400) hints.Insert(0, "Fragt die Polizei, was wann und womit schon abgesucht wurde. Im Dunkeln oder ohne Wärmebild Gesuchtes noch einmal überfliegen, die Person kann auch zurückgekommen sein.");
        if (elapsed > 86400 && seen.Factor == 1) hints.Add($"Seit der letzten Sichtung sind {(seen.Latest - seen.Earliest >= 1800 ? "bis zu " : "")}{Hours(elapsed)} vergangen. Die Entfernungen gelten trotzdem: Die meisten bleiben in der Nähe.");
        if (walk.IsInWater) warnings.Add("Die Stelle liegt laut Karte im Wasser. Gerechnet ist vom nächsten Ufer.");

        var basis = new List<string>
        {
            seen.Factor > 1 ? $"Entfernungen: {seen.What.Name}, dreifach. Quelle wie zu Fuß: UK Missing Person Behaviour Study 2011." : $"Entfernungen: {Number(seen.What.Cases)} Suchen nach „{seen.What.Name}“ in Großbritannien, UK Missing Person Behaviour Study 2011. Für Deutschland gibt es keine solchen Zahlen.",
            $"Tempo höchstens {Number(seen.Speed * 3.6, 1)} km/h Luftlinie, absichtlich schnell gerechnet.",
            "Breites Wasser ist eine Grenze. Brücken, Tunnel und Fähren bis 3 km zählen. Wege, Steigungen und Zäune sind nicht berücksichtigt.",
            $"Akkus: rund {Number(PerBattery / 1e6, 2)} km² je Ladung, M30T mit Wärmebild in 50 m Höhe. Andere Drohnen und Wind ändern das."
        };
        if (seen.What.Country is not null && seen.Surroundings == Surroundings.Unknown) basis.Add("Im Ort und auf dem Land sind die Entfernungen verschieden. Ohne Angabe gilt die größere.");
        if (isGrowing) basis.Add("Das Gebiet wächst mit der Zeit, bis die Entfernungen der Statistik erreicht sind.");
        return new($"Zuerst {Size(first.Area.Size)} absuchen", $"Bis {Length(Math.Min(first.Distance, reach))} um die letzte Stelle, etwa {Number(Math.Ceiling(first.Area.Size / PerBattery))} Akkuladung{(first.Area.Size > PerBattery ? "en" : "")}", details, hints, basis, warnings);
    }
}
