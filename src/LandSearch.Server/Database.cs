using System.Text.Json;
using System.Text.Json.Serialization;
using LandSearch.Core;
using Microsoft.Data.Sqlite;

namespace LandSearch.Server;

/// <summary>Where settings and searches are kept. The folder is all that has to be saved and moved to another computer.</summary>
public sealed record DataFolder(string Path)
{
    public string File(string name) => System.IO.Path.Combine(Path, name);
}

public static class Json
{
    public static readonly JsonSerializerOptions Options = Set(new(JsonSerializerDefaults.Web));

    public static JsonSerializerOptions Set(JsonSerializerOptions options)
    {
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        options.Converters.Add(new PlaceConverter());
        options.Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
        return options;
    }

    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T? Read<T>(string? json) => string.IsNullOrEmpty(json) ? default : JsonSerializer.Deserialize<T>(json, Options);
}

/// <summary>A place is written as [latitude, longitude], as the map needs it.</summary>
public sealed class PlaceConverter : JsonConverter<GeoPoint>
{
    public override GeoPoint Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
        JsonSerializer.Deserialize<double[]>(ref reader, options) is [var latitude, var longitude] ? new(latitude, longitude) : throw new JsonException();

    public override void Write(Utf8JsonWriter writer, GeoPoint value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        writer.WriteNumberValue(value.Latitude);
        writer.WriteNumberValue(value.Longitude);
        writer.WriteEndArray();
    }
}

/// <summary>SQLite file. Values are named @0, @1 and so on in the order they are passed.</summary>
public sealed class Database
{
    private readonly string connection;

    public Database(DataFolder folder)
    {
        Directory.CreateDirectory(folder.Path);
        var file = folder.File("landsuche.sqlite");
        connection = new SqliteConnectionStringBuilder { DataSource = file, DefaultTimeout = 10 }.ToString();
        Execute("PRAGMA journal_mode = WAL");
        // It holds the key of UAV-BOS
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        foreach (var statement in Schema) Execute(statement);
    }

    private static readonly string[] Schema =
    [
        "CREATE TABLE IF NOT EXISTS setting (name TEXT PRIMARY KEY, value TEXT NOT NULL)",
        // The search that everybody sees, and the ones before for the debriefing
        "CREATE TABLE IF NOT EXISTS search (id INTEGER PRIMARY KEY AUTOINCREMENT, started_at REAL NOT NULL, ended_at REAL, version INTEGER NOT NULL DEFAULT 1, value TEXT NOT NULL)",
        // Areas drawn into a mission of UAV-BOS, to be able to remove exactly these.  lost = 1 as long as no answer has come
        "CREATE TABLE IF NOT EXISTS drawing (mark TEXT PRIMARY KEY, mission TEXT NOT NULL, drawn_at REAL NOT NULL, area REAL NOT NULL, until REAL NOT NULL, parts INTEGER NOT NULL, lost INTEGER NOT NULL, torn INTEGER NOT NULL, ids TEXT NOT NULL)",
    ];

    private T Run<T>(string sql, object?[] values, Func<SqliteCommand, T> run)
    {
        using var open = new SqliteConnection(connection);
        open.Open();
        using var command = open.CreateCommand();
        command.CommandText = sql;
        for (var i = 0; i < values.Length; i++) command.Parameters.AddWithValue($"@{i}", values[i] ?? DBNull.Value);
        return run(command);
    }

    /// <returns>Number of changed rows.</returns>
    public int Execute(string sql, params object?[] values) => Run(sql, values, command => command.ExecuteNonQuery());

    public List<T> Query<T>(string sql, Func<SqliteDataReader, T> read, params object?[] values) => Run(sql, values, command =>
    {
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read()) rows.Add(read(reader));
        return rows;
    });

    public T? First<T>(string sql, Func<SqliteDataReader, T> read, params object?[] values) => Query(sql, read, values).FirstOrDefault();
}

public static class ReaderExtensions
{
    public static double? Number(this SqliteDataReader reader, int column) => reader.IsDBNull(column) ? null : reader.GetDouble(column);
    public static long? Whole(this SqliteDataReader reader, int column) => reader.IsDBNull(column) ? null : reader.GetInt64(column);
    public static string? Text(this SqliteDataReader reader, int column) => reader.IsDBNull(column) ? null : reader.GetString(column);
}
