namespace LandSearch.Core;

/// <summary>Where was the person last seen? The distances differ.</summary>
public enum Surroundings { Unknown, Town, Country }

/// <summary>How the person gets on.</summary>
/// <param name="Speed">Metres per second as the crow flies. Rather too fast than too slow: whoever is slower stays inside the area.</param>
public sealed record Travel(string Id, string Name, double Speed)
{
    public static readonly IReadOnlyList<Travel> All =
    [
        new("foot", "zu Fuß", 0), // the speed comes from the kind of person
        new("slow", "zu Fuß, nur langsam (Rollator, Gehstock)", 0.8),
        new("bike", "mit dem Fahrrad", 5)
    ];
    public static Travel? ById(string? id) => All.FirstOrDefault(travel => travel.Id == id);
}

/// <summary>
/// Kind of missing person with the distances at which such persons were found, as the crow flies from the last known place.
/// Source: The U.K. Missing Person Behaviour Study, Centre for Search Research, August 2011.
/// </summary>
/// <param name="Speed">On foot, metres per second as the crow flies.</param>
/// <param name="Cases">Searches in the study, all surroundings.</param>
/// <param name="Town">Percent found and distance in km.</param>
/// <param name="Country">Null: the study makes no difference.</param>
/// <param name="Hints">Where such persons were found.</param>
public sealed record PersonType(string Id, string Name, double Speed, int Cases, (double Percent, double Km)[] Town, (double Percent, double Km)[]? Country, string[] Hints)
{
    private static (double, double)[] Tens(params double[] km) => [.. km.Select((value, i) => ((i + 1) * 10.0, value))];
    private static (double, double)[] Twenties(params double[] km) => [.. km.Select((value, i) => ((i + 1) * 20.0, value))];

    public static readonly IReadOnlyList<PersonType> All =
    [
        new("dementia", "Person mit Demenz", 1.4, 194, Tens(0.16, 0.30, 0.50, 1.0, 1.7, 2.7, 4.0, 5.0, 8.7), Tens(0.40, 0.50, 0.70, 1.0, 1.2, 2.0, 3.0, 5.2, 8.8),
        [
            "Demenz: im Ort etwa jede dritte Person auf Straßen und Wegen, fast jede dritte in Gebäuden, jede sechste an Zäunen, Mauern oder Gräben.",
            "Demenz: auf dem Land die meisten an Straßen und Wegen, an Gräben und Zäunen oder in Gebäuden und Schuppen. Auch in dichtem Gebüsch nachsehen."
        ]),
        new("child", "Kind oder Jugendliche bis 16", 1.4, 113, Tens(0.0, 0.50, 0.58, 1.0, 1.1, 2.0, 2.2, 5.0, 9.2), Twenties(0.10, 0.50, 0.70, 2.0),
        ["Kinder: im Ort sieben von zehn in Gebäuden, auf dem Land jedes zweite. Haus, Garten, Schuppen und Freunde zuerst prüfen."]),
        new("despondent", "Person in seelischer Not, Suizidgefahr", 1.7, 457, Tens(0.10, 0.22, 0.50, 0.70, 1.0, 1.5, 2.5, 5.4, 15), null,
        ["Suizidgefahr: oft in Gebäuden, im Wald oder am Wasser, besonders an vertrauten oder schönen Orten. Angehörige danach fragen."]),
        new("psychological", "Person mit psychischer Erkrankung", 1.7, 63, Tens(0.10, 0.38, 0.50, 0.78, 1.0, 2.2, 3.7, 7.8, 12), null,
        ["Psychische Erkrankung: im Ort meist in Gebäuden, sonst am häufigsten auf Straßen und Wegen."]),
        new("developmental", "Person mit geistiger Behinderung oder Autismus", 1.5, 37, Twenties(0.24, 0.76, 2.6, 10), null,
        ["Geistige Behinderung: im Ort meist in Gebäuden, sonst in Gebäuden oder zwischen Bäumen."]),
        new("vulnerable", "Andere verwirrte Person", 1.4, 83, Twenties(0.0, 0.48, 1.0, 9.4), Twenties(0.46, 1.4, 2.0, 3.6),
        ["Verwirrte Personen: im Ort oft in Gebäuden, auf dem Land auf Straßen, in Gebäuden und im offenen Gelände."]),
        new("walker", "Wandernde oder spazierende Person", 1.7, 132, Tens(0.2, 0.7, 1.5, 2.4, 3.0, 4.1, 5.0, 6.1, 9.5), null, []),
        new("other", "Unbekannt oder etwas anderes", 1.7, 29, Twenties(0.36, 1.7, 3.1, 9.9), null, [])
    ];

    public static PersonType? ById(string? id) => All.FirstOrDefault(type => type.Id == id);

    /// <summary>The first one belongs to a town, the second one to the country, if there are two.</summary>
    public IEnumerable<string> HintsFor(Surroundings surroundings) => Hints.Length < 2 || surroundings == Surroundings.Unknown ? Hints : [Hints[surroundings == Surroundings.Town ? 0 : 1]];

    private static double At((double Percent, double Km)[] table, double percent)
    {
        var before = (Percent: 0.0, Km: 0.0);
        foreach (var next in table)
        {
            if (percent <= next.Percent) return before.Km + (next.Km - before.Km) * (percent - before.Percent) / (next.Percent - before.Percent);
            before = next;
        }
        return before.Km;
    }

    /// <summary>Within this distance so many were found, metres. Unknown surroundings: the larger one counts.</summary>
    public double Distance(double percent, Surroundings surroundings) => 1000 * (Country is null || surroundings == Surroundings.Town ? At(Town, percent)
        : surroundings == Surroundings.Country ? At(Country, percent) : Math.Max(At(Town, percent), At(Country, percent)));
}
