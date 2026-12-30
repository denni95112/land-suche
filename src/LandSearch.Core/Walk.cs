namespace LandSearch.Core;

/// <summary>
/// How long does somebody need at least from the last known place to every cell around it? As the crow flies with a brisk speed, but
/// around wide water and over its bridges. Paths and slopes are not taken into account, both would only make it take longer.
/// </summary>
public sealed class Walk
{
    /// <summary>A canal or river without a known bridge: a missing bridge in the map must not cut off the other side. Metres per second.</summary>
    private const double AcrossWater = 0.1;
    /// <summary>Eight directions make a way up to 8 % longer than it is, so all of it is made shorter: never too slow.</summary>
    private const double Shorter = 0.924;
    /// <summary>So far the place may lie in the water, for example on a bridge or a jetty, metres.</summary>
    private const double Snap = 400;

    public Window Window { get; }
    /// <summary>Seconds, infinity: not reached.</summary>
    public float[] Seconds { get; }
    public GeoPoint Place { get; }
    public double Radius { get; }
    public double Limit { get; }
    /// <summary>Metres per second.</summary>
    public double Speed { get; }
    /// <summary>The place lies in wide water.</summary>
    public bool IsInWater { get; }

    /// <param name="radius">The place is only known so exactly, metres.</param>
    /// <param name="speed">Metres per second.</param>
    /// <param name="limit">Farthest distance from the place that is of interest, metres.</param>
    /// <param name="around">So far the ways are followed: the bridge to the other bank can lie much farther away than the bank itself.</param>
    public Walk(Terrain terrain, GeoPoint place, double radius, double speed, double limit, double around = 0)
    {
        (Place, Radius, Limit, Speed) = (place, radius, limit, speed);
        var window = Window = terrain.Around(place, Math.Max(limit, around));
        var (rows, columns, cells) = (window.Rows, window.Columns, window.Cells);
        var seconds = Seconds = new float[cells.Length];
        Array.Fill(seconds, float.PositiveInfinity);

        var (east, north) = (window.CellEast * Shorter, window.CellNorth * Shorter);
        (int Row, int Column, double Metres)[] steps = [(0, 1, east), (0, -1, east), (1, 0, north), (-1, 0, north),
            .. new[] { (1, 1), (1, -1), (-1, 1), (-1, -1) }.Select(step => (step.Item1, step.Item2, Math.Sqrt(east * east + north * north)))];
        // Buckets no wider than the shortest step: whatever lies in one can not become shorter through another cell of it
        var width = Math.Min(east, north) / speed;
        var buckets = new List<int>[(int)Math.Ceiling(steps[^1].Metres / Math.Min(speed, AcrossWater) / width) + 2];
        for (var i = 0; i < buckets.Length; i++) buckets[i] = [];
        var waiting = 0;
        void Reach(int cell, float time)
        {
            if (time >= seconds[cell]) return;
            seconds[cell] = time;
            buckets[(int)(time / width) % buckets.Length].Add(cell);
            waiting++;
        }

        var middle = window.Index(place);
        IsInWater = cells[middle] == Ground.WideWater;
        // The exact place always counts, also beside the middle of its cell
        var from = Near(radius).Where(cell => cells[cell] != Ground.WideWater).ToList();
        if (from.Count == 0) from = [.. Near(Snap).Where(cell => cells[cell] != Ground.WideWater).OrderBy(cell => window.Middle(cell).DistanceTo(place)).Take(1)];
        foreach (var cell in from) Reach(cell, 0);

        for (var bucket = 0; waiting > 0; bucket++)
        {
            var list = buckets[bucket % buckets.Length];
            for (var k = 0; k < list.Count; k++) // grows while it runs
            {
                var cell = list[k];
                waiting--;
                var time = seconds[cell];
                if ((int)(time / width) != bucket) continue; // reached faster in the meantime
                var (row, column) = (cell / columns, cell % columns);
                foreach (var step in steps)
                {
                    var (nextRow, nextColumn) = (row + step.Row, column + step.Column);
                    if (nextRow < 0 || nextRow >= rows || nextColumn < 0 || nextColumn >= columns) continue;
                    var next = nextRow * columns + nextColumn;
                    var ground = cells[next];
                    if (ground == Ground.WideWater) continue;
                    // Not through the gap between two cells of water that touch at their corners
                    if (step.Row != 0 && step.Column != 0 && cells[row * columns + nextColumn] >= Ground.NarrowWater && cells[nextRow * columns + column] >= Ground.NarrowWater && ground < Ground.NarrowWater) continue;
                    Reach(next, time + (float)(step.Metres / (ground == Ground.NarrowWater ? Math.Min(speed, AcrossWater) : speed)));
                }
            }
            list.Clear();
        }
    }

    private IEnumerable<int> Near(double metres)
    {
        yield return Window.Index(Place);
        var (up, side) = ((int)(metres / Window.CellNorth) + 1, (int)(metres / Window.CellEast) + 1);
        var middle = Window.Index(Place);
        for (var row = middle / Window.Columns - up; row <= middle / Window.Columns + up; row++)
            for (var column = middle % Window.Columns - side; column <= middle % Window.Columns + side; column++)
            {
                if (row < 0 || row >= Window.Rows || column < 0 || column >= Window.Columns) continue;
                var cell = row * Window.Columns + column;
                if (Window.Middle(cell).DistanceTo(Place) <= metres) yield return cell;
            }
    }

    /// <summary>Seconds to this place. Null: not within the limit, or not on foot.</summary>
    public double? To(GeoPoint place)
    {
        if (place.DistanceTo(Place) > Limit) return null;
        var index = Window.Index(place);
        if (index < 0) return null;
        // A stop on a bridge or a quay can lie on a cell of water
        var best = float.PositiveInfinity;
        for (var row = -1; row <= 1; row++)
            for (var column = -1; column <= 1; column++)
            {
                var (r, c) = (index / Window.Columns + row, index % Window.Columns + column);
                if (r >= 0 && r < Window.Rows && c >= 0 && c < Window.Columns) best = Math.Min(best, Seconds[r * Window.Columns + c]);
            }
        return float.IsFinite(best) ? best : null;
    }
}
