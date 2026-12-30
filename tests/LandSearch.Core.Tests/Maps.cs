using System.Buffers.Binary;
using System.IO.Compression;

namespace LandSearch.Core.Tests;

/// <summary>Made-up maps in the format of tools/karte.</summary>
public static class Maps
{
    public static readonly GeoPoint Middle = new(51.0502, 10.0502);

    /// <param name="ground">By metres east and north of the middle.</param>
    public static Terrain Of(Func<double, double, Ground> ground)
    {
        const int rows = 450, columns = 280, east = 100, north = 83;
        using var body = new MemoryStream();
        var index = new byte[east * north * 8];
        var start = 8 + index.Length;
        for (var y = 0; y < north; y++)
            for (var x = 0; x < east; x++)
            {
                var corner = new GeoPoint(47 + y * 0.1, 5.5 + x * 0.1);
                if (Math.Abs(corner.Latitude + 0.05 - Middle.Latitude) > 0.21 || Math.Abs(corner.Longitude + 0.05 - Middle.Longitude) > 0.31) continue;
                var tile = new byte[Terrain.Bytes];
                for (var row = 0; row < rows; row++)
                    for (var column = 0; column < columns; column++)
                    {
                        var at = new GeoPoint(corner.Latitude + (row + 0.5) / 4500, corner.Longitude + (column + 0.5) / 2800).From(Middle);
                        var i = row * columns + column;
                        tile[i >> 2] |= (byte)((int)ground(at.X, at.Y) << (2 * (i & 3)));
                    }
                var from = (int)body.Position;
                using (var packed = new BrotliStream(body, CompressionLevel.Fastest, leaveOpen: true)) packed.Write(tile);
                BinaryPrimitives.WriteInt32LittleEndian(index.AsSpan((y * east + x) * 8), start + from);
                BinaryPrimitives.WriteInt32LittleEndian(index.AsSpan((y * east + x) * 8 + 4), (int)body.Position - from);
            }
        byte[] all = [.. "LAND0001"u8, .. index, .. body.ToArray()];
        return new(() => new MemoryStream(all));
    }

    public static readonly Terrain Empty = Of((_, _) => Ground.Land);
}
