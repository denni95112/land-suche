namespace LandSearch.Core;

/// <param name="Rings">Outlines, against the clock. Inner ones are holes and run with the clock.</param>
/// <param name="Size">Square metres without wide water.</param>
/// <param name="Wood">Part that is wood, 0 to 1.</param>
/// <param name="CutOff">Land within the distance that can not be reached in time because of water, square metres.</param>
/// <param name="Water">Wide water within the distance, square metres.</param>
public sealed record Area(IReadOnlyList<IReadOnlyList<GeoPoint>> Rings, double Size, double Wood, double CutOff, double Water)
{
    /// <summary>Corners of the outline may move by this distance, metres.</summary>
    private const double Tolerance = 20;
    /// <summary>Smaller ponds are not cut out, square metres.</summary>
    private const double SmallestHole = 15000;

    /// <summary>All cells within this distance that can be reached in this time.</summary>
    /// <param name="distance">Farthest distance from the middle of the last known place, metres.</param>
    /// <param name="seconds">Since the earliest time at which the person was there.</param>
    public static Area Of(Walk walk, double distance, double seconds)
    {
        var window = walk.Window;
        var most = Math.Min(distance, walk.Limit);
        // Only the part of the window that the circle covers
        var middle = window.Index(walk.Place);
        var (up, side) = ((int)(most / window.CellNorth) + 2, (int)(most / window.CellEast) + 2);
        var (south, west) = (Math.Max(0, middle / window.Columns - up), Math.Max(0, middle % window.Columns - side));
        var (rows, columns) = (Math.Min(window.Rows, middle / window.Columns + up + 1) - south, Math.Min(window.Columns, middle % window.Columns + side + 1) - west);
        var inside = new bool[rows, columns];
        var (count, wood, cutOff, water) = (0, 0, 0, 0);
        for (var row = 0; row < rows; row++)
            for (var column = 0; column < columns; column++)
            {
                var i = (south + row) * window.Columns + west + column;
                var away = window.Middle(i).DistanceTo(walk.Place);
                if (away > most) continue;
                if (window.Cells[i] == Ground.WideWater) water++;
                else if (walk.Seconds[i] <= seconds)
                {
                    inside[row, column] = true;
                    count++;
                    if (window.Cells[i] == Ground.Wood) wood++;
                }
                else if (Math.Max(0, away - walk.Radius) / walk.Speed <= seconds) cutOff++;
            }
        return new(Outlines(window, inside, south, west), count * window.CellArea, count == 0 ? 0 : (double)wood / count, cutOff * window.CellArea, water * window.CellArea);
    }

    private static List<IReadOnlyList<GeoPoint>> Outlines(Window window, bool[,] inside, int south, int west)
    {
        // Every side between inside and outside is an arrow with the inside on its left. Corners are (row, column)
        var next = new Dictionary<(int Row, int Column), List<(int Row, int Column)>>();
        void Side(int row, int column, int toRow, int toColumn)
        {
            if (!next.TryGetValue((row, column), out var list)) next[(row, column)] = list = new(1);
            list.Add((toRow, toColumn));
        }
        var (rows, columns) = (inside.GetLength(0), inside.GetLength(1));
        bool Is(int row, int column) => row >= 0 && row < rows && column >= 0 && column < columns && inside[row, column];
        for (var row = 0; row < rows; row++)
            for (var column = 0; column < columns; column++)
            {
                if (!Is(row, column)) continue;
                if (!Is(row - 1, column)) Side(row, column, row, column + 1);
                if (!Is(row, column + 1)) Side(row, column + 1, row + 1, column + 1);
                if (!Is(row + 1, column)) Side(row + 1, column + 1, row + 1, column);
                if (!Is(row, column - 1)) Side(row + 1, column, row, column);
            }
        var rings = new List<IReadOnlyList<GeoPoint>>();
        foreach (var start in next.Keys.ToList())
            while (next[start].Count > 0)
            {
                var ring = new List<(int Row, int Column)> { start };
                var (before, at) = (start, Take(next[start], 0));
                while (at != start)
                {
                    ring.Add(at);
                    var list = next[at];
                    // Two cells that only touch at a corner stay two outlines: turn left
                    var (dRow, dColumn) = (at.Row - before.Row, at.Column - before.Column);
                    var choice = list.Count == 1 ? 0 : Math.Max(0, list.FindIndex(to => (to.Row - at.Row, to.Column - at.Column) == (dColumn, -dRow)));
                    (before, at) = (at, Take(list, choice));
                }
                var size = 0.0;
                for (var i = 0; i < ring.Count; i++)
                {
                    var (a, b) = (ring[i], ring[(i + 1) % ring.Count]);
                    size += ((double)a.Column * b.Row - (double)b.Column * a.Row) / 2 * window.CellArea;
                }
                if (size < 0 && -size < SmallestHole) continue;
                var line = Simple(window, ring, south, west);
                rings.Add(line.Count >= 3 ? line : [.. ring.Select(corner => window.Corner(south + corner.Row, west + corner.Column))]); // a tiny island
            }
        return rings;
    }

    private static (int Row, int Column) Take(List<(int Row, int Column)> list, int index)
    {
        var item = list[index];
        list.RemoveAt(index);
        return item;
    }

    /// <summary>Fewer corners. The two halves of the ring are simplified on their own (Douglas and Peucker).</summary>
    private static List<GeoPoint> Simple(Window window, List<(int Row, int Column)> ring, int south, int west)
    {
        var points = ring.Select(corner => new Vec(corner.Column * window.CellEast, corner.Row * window.CellNorth)).ToArray();
        var far = 0;
        for (var i = 1; i < points.Length; i++)
            if (Distance(points[i], points[0]) > Distance(points[far], points[0])) far = i;
        var keep = new bool[points.Length];
        keep[0] = keep[far] = true;
        var open = new Stack<(int, int)>([(0, far), (far, points.Length)]);
        while (open.TryPop(out var part))
        {
            var (from, to) = part;
            var (a, b) = (points[from], points[to % points.Length]);
            var (worst, at) = (Tolerance, -1);
            for (var i = from + 1; i < to; i++)
                if (Beside(points[i], a, b) is var beside && beside > worst) (worst, at) = (beside, i);
            if (at < 0) continue;
            keep[at] = true;
            open.Push((from, at));
            open.Push((at, to));
        }
        return [.. ring.Where((_, i) => keep[i]).Select(corner => window.Corner(south + corner.Row, west + corner.Column))];
    }

    private static double Distance(Vec a, Vec b) => new Vec(a.X - b.X, a.Y - b.Y).Length;

    private static double Beside(Vec point, Vec a, Vec b)
    {
        var (dx, dy) = (b.X - a.X, b.Y - a.Y);
        var length = dx * dx + dy * dy;
        var along = length == 0 ? 0 : Math.Clamp(((point.X - a.X) * dx + (point.Y - a.Y) * dy) / length, 0, 1);
        return Distance(point, new(a.X + along * dx, a.Y + along * dy));
    }
}
