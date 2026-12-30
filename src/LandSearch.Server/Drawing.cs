using LandSearch.Core;

namespace LandSearch.Server;

/// <summary>Something on the map of a mission.</summary>
/// <param name="IsArea">Closed outline, otherwise a line.</param>
/// <param name="IsStrong">To be searched first.</param>
public sealed record Shape(string Title, IReadOnlyList<GeoPoint> Line, bool IsArea, bool IsStrong);

/// <param name="Mission">Empty: nothing is chosen, but there is something to say.</param>
/// <param name="Text">What everybody can see in UAV-BOS right now.</param>
/// <param name="Failed">Somebody has to know it.</param>
/// <param name="IsDrawn">The area of the page stands there, all of it.</param>
public sealed record DrawingView(string Mission, string Name, string Text, bool Failed, bool IsDrawn = false);

/// <summary>
/// Draws the search area into a mission of UAV-BOS, for everybody there and on the controllers. Only after a click, and only
/// as long as the search runs. The API can not change an element: a new area is drawn with its time in the name, then the
/// one before goes. Everything that was sent is noted until it is certainly gone, and as long as something old can still
/// stand there, the page says so, also after the end of the search.
/// A click only notes what is wanted. One loop does all the work, and stops after every request to see whether it still is.
/// </summary>
public sealed class Drawer(SearchService search, IUavBos uavBos, Database database, Clock clock, IConfiguration configuration, ILogger<Drawer> log) : BackgroundService
{
    private readonly double retry = configuration.GetValue("DrawAgain", 20.0); // seconds
    /// <summary>So long an area without an answer can still appear.</summary>
    private readonly double lostFor = configuration.GetValue("DrawLost", 300.0);
    /// <summary>So long an import that was seen half done can go on.</summary>
    private const double StillImporting = 60;
    /// <summary>An area that is over is better than none for a while, its time stands in the name.</summary>
    private const double Outdated = 900;
    /// <summary>Until then it is only a renewal, after that somebody has to know it.</summary>
    private const double Late = 30;
    private const int MostShapes = 25; // each is a request of its own when it is removed

    /// <summary>What the crew has chosen.</summary>
    private sealed record Choice(long Search, string Mission, string Name);

    /// <param name="Mark">Written into the descriptions, to find the elements again if the answer was lost.</param>
    /// <param name="Area">Time of the calculation.</param>
    /// <param name="Parts">So many elements belong to it.</param>
    /// <param name="IsLost">No answer has come: there can be more of it than what is known.</param>
    /// <param name="IsTorn">The removal has begun. An answer to it can be lost, so nobody knows any more whether all of it stands.</param>
    /// <param name="Ids">What is known to stand there.</param>
    private sealed record Drawn(string Mark, string Mission, double Time, double Area, double Until, int Parts, bool IsLost, bool IsTorn, IReadOnlyList<string> Ids)
    {
        public bool IsComplete => !IsTorn && Ids.Count >= Parts;
    }

    private readonly SemaphoreSlim signal = new(0);
    private readonly Dictionary<string, double> notBefore = []; // steady clock, by mark
    private readonly HashSet<string> answered = []; // lost ones for which UAV-BOS has answered since
    private double nextDraw, pause; // steady clock
    private double? behind; // steady clock: since then the area of the page does not stand there
    private double refused; // calculation that UAV-BOS did not take completely
    private int revision; // counts the clicks
    private string? current; // mark of the last area that was confirmed completely
    private string confirmed = ""; // text for it
    private string? problem, note;
    private (Choice Choice, double Area, bool IsWanted)? now; // what the page shows
    private volatile DrawingView? view;
    private volatile int toldFor; // state of the search
    private double roundAt = Clock.Steady; // the loop has done everything
    /// <summary>All requests of a round together can take so long, more is a fault.</summary>
    private const double Stuck = 120;

    /// <summary>What the loop has told, and what has changed since then: it can be waiting for an answer.</summary>
    public DrawingView? View
    {
        get
        {
            if (view is not { } told) return null;
            // Changed input makes the drawn area old at once
            if (told.IsDrawn && search.Changes != toldFor) told = told with { Text = "Wird erneuert. Dort steht noch das Gebiet von vorher.", IsDrawn = false };
            if (behind is { } since && !told.IsDrawn && Clock.Steady - since > Late) told = told with { Failed = true };
            if (Clock.Steady - Volatile.Read(ref roundAt) > Stuck) told = told with { Failed = true, IsDrawn = false, Text = $"{told.Text} Das Programm kommt mit dem Zeichnen gerade nicht voran, prüft das Gebiet in UAV-BOS selbst." };
            return told;
        }
    }

    private Choice? Chosen => Json.Read<Choice>(database.First("SELECT value FROM setting WHERE name = 'drawing'", row => row.GetString(0)));
    private void Forget(Choice choice) => database.Execute("DELETE FROM setting WHERE name = 'drawing' AND value = @0", Json.Write(choice));

    private List<Drawn> All() => database.Query("SELECT mark, mission, drawn_at, area, until, parts, lost, torn, ids FROM drawing ORDER BY drawn_at",
        row => new Drawn(row.GetString(0), row.GetString(1), row.GetDouble(2), row.GetDouble(3), row.GetDouble(4), row.GetInt32(5), row.GetInt32(6) != 0, row.GetInt32(7) != 0, Json.Read<List<string>>(row.GetString(8)) ?? []));

    public async Task Start(string mission, CancellationToken stop)
    {
        var name = (await uavBos.Missions(stop)).FirstOrDefault(item => item.Id == mission)?.Name ?? throw new InputException("Diese Mission läuft nicht mehr.");
        var running = await search.View() ?? throw new InputException("Es läuft keine Suche.");
        database.Execute("INSERT OR REPLACE INTO setting (name, value) VALUES ('drawing', @0)", Json.Write(new Choice(running.Id, mission, name)));
        view = new(mission, name, "Wird gezeichnet…", false);
        Click();
    }

    public void Stop()
    {
        database.Execute("DELETE FROM setting WHERE name = 'drawing'");
        // Also if nothing is noted: a drawing can just be on its way
        view = new("", "", "Das Suchgebiet wird gerade aus UAV-BOS entfernt.", false);
        Click();
    }

    private void Click()
    {
        Interlocked.Increment(ref revision);
        signal.Release();
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var seen = 0;
        try
        {
            while (true)
            {
                try
                {
                    var clicks = Volatile.Read(ref revision);
                    if (seen != clicks) (seen, problem, note, nextDraw, refused, behind) = (clicks, null, null, 0, 0, null); // a click counts at once
                    await Work(clicks, stop);
                    if (Volatile.Read(ref revision) == clicks) Tell();
                    roundAt = Clock.Steady;
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    // Nothing may end this loop: nobody would renew or remove the area any more
                    log.LogError(error, "Suchgebiet in UAV-BOS");
                }
                await signal.WaitAsync(TimeSpan.FromSeconds(3), stop);
            }
        }
        catch (OperationCanceledException)
        {
            // The program ends
        }
        // Nobody would update it any more. What is left is removed after the next start
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        try
        {
            foreach (var row in All()) await Remove(row, () => false, limit.Token);
        }
        catch (OperationCanceledException)
        {
            // It stays noted
        }
    }

    private async Task Work(int clicks, CancellationToken stop)
    {
        var changes = search.Changes;
        var chosen = Chosen;
        var running = chosen is null ? null : await search.View();
        // Another search has begun. After the end alone it stays noted: the search can be opened again
        if (chosen is not null && running is not null && running.Id != chosen.Search) Forget(chosen);
        var choice = running?.Id == chosen?.Search ? chosen : null;
        var (shapes, missing) = choice is null ? ([], "") : Shapes(running!);
        var isWanted = shapes.Count > 0;
        now = choice is null ? null : (choice, running!.CalculatedAt, isWanted);
        if (!isWanted) behind = null;
        else if (behind is null && !All().Any(row => row.Mark == current && row.IsComplete && row.Mission == choice!.Mission && row.Area == running!.CalculatedAt)) behind = Clock.Steady;
        toldFor = changes;
        // Something else counts by now: first that
        bool IsObsolete() => Volatile.Read(ref revision) != clicks || search.Changes != changes || running is not null && clock.Now >= running.NextAt;
        bool IsCurrent(Drawn row) => isWanted && row.Mark == current && row.IsComplete && row.Mission == choice!.Mission && row.Area == running!.CalculatedAt;
        Tell();

        if (pause > Clock.Steady)
        {
            if (isWanted && !All().Any(IsCurrent)) problem = "UAV-BOS nimmt gerade keine weiteren Anfragen an.";
            return;
        }
        if (isWanted && !All().Any(IsCurrent) && nextDraw <= Clock.Steady && refused != running!.CalculatedAt)
        {
            try
            {
                // An answer was lost: perhaps it stands there already
                foreach (var row in All().Where(row => row.IsLost && row.Mission == choice!.Mission)) await LookFor(row, stop);
                if (IsObsolete()) return;
                var same = All().Where(row => row.Mission == choice!.Mission && row.Area == running.CalculatedAt).ToList();
                if (same.LastOrDefault(row => row.IsComplete) is { } found) Confirm(found.Mark, running, missing);
                else if (same.Any(row => row is { IsLost: true, Ids.Count: > 0 } && Math.Abs(clock.Now - row.Time) < StillImporting)) nextDraw = Clock.Steady + Math.Min(retry, 5); // it is just coming
                else if ((await uavBos.Missions(stop)).All(mission => mission.Id != choice!.Mission))
                {
                    if (IsObsolete()) return;
                    Forget(choice!);
                    note = $"{choice!.Name}: Diese Mission läuft nicht mehr. Dort wird nichts mehr gezeichnet.";
                    (now, choice, isWanted) = (null, null, false);
                }
                else if (IsObsolete()) return; // the question took a while
                else await Draw(choice!, running, shapes, missing, stop);
            }
            catch (ServiceException error)
            {
                Failed(error);
            }
            Tell();
        }

        // The one before goes when the new one stands, so that the map is never empty in between
        var isUpToDate = !isWanted || All().Any(IsCurrent);
        foreach (var row in All().Where(row => !IsCurrent(row) && (isUpToDate || row.Mission != choice!.Mission || row.Area == refused || clock.Now > row.Until + Outdated)))
        {
            if (pause > Clock.Steady || IsObsolete()) break;
            if (notBefore.GetValueOrDefault(row.Mark) <= Clock.Steady) await Remove(row, IsObsolete, stop);
        }
    }

    private void Confirm(string mark, SearchView running, string missing)
    {
        (current, problem, behind) = (mark, null, null);
        confirmed = $"Gezeichnet, Stand {Clock.TimeOfDay(running.CalculatedAt)} Uhr. Wird um {Clock.TimeOfDay(running.NextAt)} Uhr erneuert.{missing}";
    }

    private void Failed(ServiceException error)
    {
        log.LogWarning("Suchgebiet: {Message}", error.Message);
        nextDraw = Clock.Steady + retry;
        if (error.Status == 429) pause = Clock.Steady + Math.Max(retry, error.Wait);
        problem = error.Status switch
        {
            403 => "Dem Key fehlt das Recht map_elements:write, oder die Mission gehört einer anderen Einheit.",
            404 => "Diese Mission gibt es nicht mehr.",
            429 => "UAV-BOS nimmt gerade keine weiteren Anfragen an.",
            _ => "UAV-BOS hat das neue Gebiet nicht bestätigt."
        };
    }

    private async Task Draw(Choice choice, SearchView running, IReadOnlyList<Shape> shapes, string missing, CancellationToken stop)
    {
        var mark = Guid.NewGuid().ToString("N")[..12];
        // Noted before the request: without an answer it can still have been drawn
        database.Execute("INSERT INTO drawing (mark, mission, drawn_at, area, until, parts, lost, torn, ids) VALUES (@0, @1, @2, @3, @4, @5, 1, 0, '[]')", mark, choice.Mission, clock.Now, running.CalculatedAt, running.Until, shapes.Count);
        IReadOnlyList<string> ids;
        try
        {
            ids = await uavBos.Draw(choice.Mission, shapes, $"{running.Report.Title}. {running.Report.Value}.{missing} Erste Einschätzung, kein amtliches Suchgebiet. Das Gebiet der Einsatzleitung gilt immer vor diesem. [{mark}]", stop);
        }
        catch (ServiceException error) when (error.Status is >= 400 and < 500)
        {
            Delete(mark); // refused, certainly nothing was drawn
            throw;
        }
        Note(mark, ids, false);
        if (ids.Count >= shapes.Count)
        {
            Confirm(mark, running, missing);
            return;
        }
        // Nobody may take a part of it for all of it
        refused = running.CalculatedAt;
        problem = $"UAV-BOS hat {shapes.Count - ids.Count} von {shapes.Count} Teilen nicht angenommen. Darum ist das neue Gebiet nicht gezeichnet.";
    }

    private void Note(string mark, IReadOnlyList<string> ids, bool isLost) => database.Execute("UPDATE drawing SET ids = @0, lost = @1 WHERE mark = @2", Json.Write(ids), isLost ? 1 : 0, mark);

    private void Delete(string mark)
    {
        database.Execute("DELETE FROM drawing WHERE mark = @0", mark);
        notBefore.Remove(mark);
        answered.Remove(mark);
    }

    /// <summary>Its answer was lost. Only UAV-BOS itself can say what stands there, and more of it can still come for a while.</summary>
    private async Task LookFor(Drawn row, CancellationToken stop)
    {
        IReadOnlyList<string> ids;
        try
        {
            ids = await uavBos.Find(row.Mission, row.Mark, stop);
        }
        catch (ServiceException error) when (error.Status == 404)
        {
            Delete(row.Mark); // the mission is gone, and everything in it
            return;
        }
        answered.Add(row.Mark);
        var isOver = Math.Abs(clock.Now - row.Time) > lostFor;
        if (ids.Count == 0 && isOver)
        {
            Delete(row.Mark);
            return;
        }
        Note(row.Mark, ids, !isOver && ids.Count < row.Parts);
        notBefore.Remove(row.Mark);
        if (ids.Count == 0) notBefore[row.Mark] = Clock.Steady + retry;
    }

    private async Task Remove(Drawn row, Func<bool> isObsolete, CancellationToken stop)
    {
        try
        {
            if (row.IsLost)
            {
                await LookFor(row, stop);
                if (All().FirstOrDefault(item => item.Mark == row.Mark) is not { } found) return;
                row = found;
            }
            var left = row.Ids.ToList();
            while (left.Count > 0)
            {
                if (isObsolete()) return;
                if (!row.IsTorn) database.Execute("UPDATE drawing SET torn = 1 WHERE mark = @0", row.Mark); // before the request, its answer can be lost
                await uavBos.Remove(row.Mission, left[^1], stop);
                // One by one, so that the next try goes on where this one ends
                left.RemoveAt(left.Count - 1);
                database.Execute("UPDATE drawing SET ids = @0 WHERE mark = @1", Json.Write(left), row.Mark);
            }
            if (!row.IsLost) Delete(row.Mark);
            else notBefore[row.Mark] = Clock.Steady + retry; // the rest of it can still come
        }
        catch (ServiceException error)
        {
            log.LogWarning("Altes Suchgebiet: {Message}", error.Message);
            answered.Remove(row.Mark);
            notBefore[row.Mark] = Clock.Steady + retry;
            if (error.Status == 429) pause = Clock.Steady + Math.Max(retry, error.Wait);
        }
    }

    /// <summary>What the page shows.</summary>
    private void Tell()
    {
        var rows = All();
        var stands = now is { IsWanted: true } wanted ? rows.FirstOrDefault(row => row.Mark == current && row.IsComplete && row.Mission == wanted.Choice.Mission && row.Area == wanted.Area) : null;
        var old = rows.Where(row => row != stands).ToList();
        var sure = old.Where(row => row.Ids.Count > 0).ToList();
        var isStuck = sure.Count > 0 && (pause > Clock.Steady || sure.Any(row => notBefore.ContainsKey(row.Mark) && !answered.Contains(row.Mark)));
        // UAV-BOS says that nothing has arrived: nearly certain, no reason for an alarm
        var isUnknown = old.Any(row => row.Ids.Count == 0 && !answered.Contains(row.Mark));
        const string looking = "Eine Anfrage blieb ohne Antwort. Das Programm sieht noch eine Weile nach, ob ein zweites Gebiet erscheint.";
        if (now is not { } it)
        {
            var left = sure.Count > 0 ? isStuck ? "Ein altes Suchgebiet steht noch in UAV-BOS. Es gilt nicht mehr und wird entfernt, sobald es geht. Sagt es den anderen in der Mission." : "Das Suchgebiet wird gerade aus UAV-BOS entfernt."
                : isUnknown ? "Vielleicht steht noch ein altes Suchgebiet in UAV-BOS. Das Programm sieht nach, sobald es eine Antwort bekommt." : old.Count > 0 ? looking : "";
            view = left == "" && note is null ? null : new("", "", $"{note}{(note is not null && left != "" ? " " : "")}{left}", note is not null || isStuck || sure.Count == 0 && isUnknown);
            return;
        }
        var here = sure.LastOrDefault(row => row.Mission == it.Choice.Mission);
        var there = (here is not null ? $" Dort steht noch {(here.IsComplete ? "das Gebiet" : "ein Teil des Gebiets")} von {Clock.TimeOfDay(here.Area)} Uhr." : isUnknown ? " Vielleicht steht dort noch ein altes." : old.Any(row => row.IsLost) ? " Vielleicht erscheint es noch." : " Dort steht jetzt keins.")
            + (sure.Any(row => row.Mission != it.Choice.Mission) ? " In der vorigen Mission steht noch ein altes Gebiet." : "");
        if (stands is not null)
            view = new(it.Choice.Mission, it.Choice.Name, confirmed + (sure.Count > 0 ? isStuck ? " Ein altes Gebiet ließ sich noch nicht entfernen, achtet auf die Uhrzeit im Namen." : " Das alte wird gerade entfernt." : old.Count > 0 ? $" {looking}" : ""),
                isStuck || isUnknown, true);
        else if (!it.IsWanted) view = new(it.Choice.Mission, it.Choice.Name, $"Zurzeit gibt es kein Gebiet, darum wird nichts gezeichnet.{(sure.Count > 0 || old.Count > 0 ? there : "")}", isStuck || isUnknown);
        else
        {
            view = new(it.Choice.Mission, it.Choice.Name, (problem ?? (here is null ? "Wird gezeichnet…" : "Wird erneuert.")) + (problem is not null || here is not null ? there : ""), problem is not null);
        }
    }

    // ---- What is drawn ----
    /// <returns>Missing: what is not drawn, for the page and for everybody in the mission.</returns>
    private static (IReadOnlyList<Shape> Shapes, string Missing) Shapes(SearchView view)
    {
        var shapes = new List<Shape>();
        // The widest zone stays out: it would cover the map of the mission
        foreach (var area in view.Areas.Where(area => area.Zone != "rest"))
            foreach (var ring in area.Rings.Where(ring => Area(ring) > 0)) // holes run the other way round
                shapes.Add(new($"{(area.Zone == "first" ? "Zuerst absuchen" : "Danach absuchen")}, Stand {Clock.TimeOfDay(view.CalculatedAt)} Uhr", [.. ring.Select(point => new GeoPoint(point[0], point[1]))], true, area.Zone == "first"));
        // Nobody may take a part of the area for all of it
        var all = shapes.OrderByDescending(shape => shape.IsStrong).ThenByDescending(shape => Area([.. shape.Line.Select(place => new[] { place.Latitude, place.Longitude })])).ToList();
        var left = all.Count - MostShapes;
        // An element there can not have a hole
        var hasLake = view.Areas.Any(area => area.Zone != "rest" && area.Rings.Any(ring => Area(ring) < 0));
        return ([.. all.Take(MostShapes)], (left > 0 ? $" Es fehlen {left} kleine Teilflächen. Sie stehen nur in der Land-Suche." : "") + (hasLake ? " Seen und Flüsse im Gebiet sind hier mit eingezeichnet." : "") + (shapes.Count > 0 ? " Die Person kann auch außerhalb sein, zum Beispiel mit Bus oder Bahn." : ""));
    }

    /// <summary>Positive if the ring runs against the clock.</summary>
    private static double Area(IReadOnlyList<double[]> ring) => Enumerable.Range(0, ring.Count).Sum(i => ring[i][1] * ring[(i + 1) % ring.Count][0] - ring[(i + 1) % ring.Count][1] * ring[i][0]);
}
