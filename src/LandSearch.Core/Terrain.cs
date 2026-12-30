using System.IO.Compression;
using System.Buffers.Binary;

namespace LandSearch.Core;

/// <summary>What lies on a cell. Bridges count as land.</summary>
public enum Ground : byte { Land, Wood, NarrowWater, WideWater }

/// <summary>
/// Water and woods of Germany in cells of about 25 m, from OpenStreetMap. A file with tiles of 0.1 degrees, made by tools/karte.
/// Rows go north, columns go east.
/// </summary>
public sealed class Terrain
{
    public const double West = 5.5, South = 47, East = 15.5, North = 55.3;
    public const int RowsPerDegree = 4500, ColumnsPerDegree = 2800;
    private const int TileRows = RowsPerDegree / 10, TileColumns = ColumnsPerDegree / 10;
    private const int TilesEast = 100, TilesNorth = 83;
    public const int Bytes = TileRows * TileColumns / 4;
    private static readonly byte[] Magic = "LAND0001"u8.ToArray();

    private readonly Func<Stream> open;

    public Terrain(Func<Stream> open)
    {
        this.open = open;
        using var stream = open();
        var magic = new byte[Magic.Length];
        stream.ReadExactly(magic);
        if (!magic.AsSpan().SequenceEqual(Magic)) throw new InvalidDataException("Karte");
    }

    private static readonly Lazy<Terrain> germany = new(() => new(() => typeof(Terrain).Assembly.GetManifestResourceStream("deutschland.bin")!));
    public static Terrain Germany => germany.Value;

    private static readonly Lazy<GeoPoint[][]> border = new(() =>
    {
        using var stream = typeof(Terrain).Assembly.GetManifestResourceStream("grenze.json")!;
        return [.. System.Text.Json.JsonSerializer.Deserialize<double[][][]>(stream)!.Select(ring => ring.Select(point => new GeoPoint(point[0], point[1])).ToArray())];
    });
    /// <summary>The outline is only right to about a kilometre.</summary>
    private const double Tolerance = 2000;

    /// <summary>In Germany, with its part of the sea. Beyond the border water and woods are missing.</summary>
    /// <param name="tolerance">So far outside still counts, metres.</param>
    public static bool Contains(GeoPoint place, double tolerance = Tolerance)
    {
        if (place is not { Latitude: >= 47.2 and <= 55.2, Longitude: >= 5.8 and <= 15.1 }) return false;
        foreach (var ring in border.Value)
        {
            var inside = false;
            for (var i = 0; i < ring.Length; i++)
            {
                var (a, b) = (ring[i], ring[(i + 1) % ring.Length]);
                if (a.Latitude > place.Latitude != b.Latitude > place.Latitude && place.Longitude < a.Longitude + (place.Latitude - a.Latitude) / (b.Latitude - a.Latitude) * (b.Longitude - a.Longitude)) inside = !inside;
                if (tolerance <= 0) continue;
                var (from, step) = (a.From(place), b.From(place));
                var (dx, dy) = (step.X - from.X, step.Y - from.Y);
                var part = dx * dx + dy * dy is > 0 and var length ? Math.Clamp(-(from.X * dx + from.Y * dy) / length, 0, 1) : 0;
                if (new Vec(from.X + part * dx, from.Y + part * dy).Length < tolerance) return true;
            }
            if (inside) return true;
        }
        return false;
    }

    public static int Row(double latitude) => (int)Math.Floor((latitude - South) * RowsPerDegree);
    public static int Column(double longitude) => (int)Math.Floor((longitude - West) * ColumnsPerDegree);

    /// <summary>A part of the map around a place.</summary>
    public Window Around(GeoPoint place, double metres)
    {
        var cellNorth = 1.0 / RowsPerDegree * 111195;
        var cellEast = 1.0 / ColumnsPerDegree * 111195 * Math.Cos(place.Latitude * Math.PI / 180);
        var (up, side) = ((int)Math.Ceiling(metres / cellNorth) + 2, (int)Math.Ceiling(metres / cellEast) + 2);
        var (row, column) = (Row(place.Latitude) - up, Column(place.Longitude) - side);
        var window = new Window(row, column, 2 * up + 1, 2 * side + 1, cellNorth, cellEast);
        using var stream = open();
        for (var y = Math.Max(0, FloorDiv(row, TileRows)); y <= Math.Min(TilesNorth - 1, FloorDiv(row + window.Rows - 1, TileRows)); y++)
            for (var x = Math.Max(0, FloorDiv(column, TileColumns)); x <= Math.Min(TilesEast - 1, FloorDiv(column + window.Columns - 1, TileColumns)); x++)
                if (Tile(stream, y * TilesEast + x) is { } tile) window.Fill(tile, y * TileRows, x * TileColumns, TileRows, TileColumns);
        return window;
    }

    private static int FloorDiv(int a, int b) => (int)Math.Floor((double)a / b);

    /// <returns>Null: only land, or unknown.</returns>
    private static byte[]? Tile(Stream stream, int index)
    {
        Span<byte> entry = stackalloc byte[8];
        stream.Position = Magic.Length + index * 8L;
        stream.ReadExactly(entry);
        var (offset, length) = (BinaryPrimitives.ReadUInt32LittleEndian(entry), BinaryPrimitives.ReadInt32LittleEndian(entry[4..]));
        if (length == 0) return null;
        stream.Position = offset;
        using var unpacked = new BrotliStream(stream, CompressionMode.Decompress, leaveOpen: true);
        var tile = new byte[Bytes];
        unpacked.ReadExactly(tile);
        return tile;
    }
}

/// <summary>Cells around a place. The first row is the southernmost.</summary>
/// <param name="CellNorth">Height of a cell in metres.</param>
/// <param name="CellEast">Width of a cell in metres.</param>
public sealed record Window(int Row, int Column, int Rows, int Columns, double CellNorth, double CellEast)
{
    public Ground[] Cells { get; } = new Ground[Rows * Columns];
    public double CellArea => CellNorth * CellEast;

    internal void Fill(byte[] tile, int tileRow, int tileColumn, int tileRows, int tileColumns)
    {
        for (var row = Math.Max(Row, tileRow); row < Math.Min(Row + Rows, tileRow + tileRows); row++)
            for (var column = Math.Max(Column, tileColumn); column < Math.Min(Column + Columns, tileColumn + tileColumns); column++)
            {
                var i = (row - tileRow) * tileColumns + column - tileColumn;
                Cells[(row - Row) * Columns + column - Column] = (Ground)(tile[i >> 2] >> (2 * (i & 3)) & 3);
            }
    }

    /// <returns>-1: outside.</returns>
    public int Index(GeoPoint place)
    {
        var (row, column) = (Terrain.Row(place.Latitude) - Row, Terrain.Column(place.Longitude) - Column);
        return row >= 0 && row < Rows && column >= 0 && column < Columns ? row * Columns + column : -1;
    }

    public GeoPoint Middle(int index) => Corner(index / Columns + 0.5, index % Columns + 0.5);

    /// <summary>Lower left corner of a cell.</summary>
    public GeoPoint Corner(double row, double column) => new(Terrain.South + (Row + row) / Terrain.RowsPerDegree, Terrain.West + (Column + column) / Terrain.ColumnsPerDegree);
}
