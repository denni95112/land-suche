using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using LandSearch.Core;

namespace LandSearch.Server;

public sealed record Drone(string Id, string Name, string Model);

/// <summary>A sample as UAV-BOS sends it.</summary>
/// <param name="Height">Above the take-off point. Until 2026-12-24 UAV-BOS had mixed it up with the height above the ellipsoid.</param>
public sealed record RawSample(double Time, double? Percent, double? Latitude, double? Longitude, double? Height)
{
    /// <summary>Without GPS a drone reports the position 0, 0.</summary>
    public GeoPoint? Place => Latitude is { } latitude && Longitude is { } longitude && (latitude != 0 || longitude != 0) ? new(latitude, longitude) : null;
}

/// <summary>Running mission.</summary>
public sealed record Mission(string Id, string Name);

public interface IUavBos
{
    bool IsConfigured { get; }
    Task<IReadOnlyList<Drone>> Drones(CancellationToken stop);
    /// <returns>The oldest sample first.</returns>
    Task<IReadOnlyList<RawSample>> History(string device, double from, double to, CancellationToken stop);
    /// <returns>Null: never flown.</returns>
    Task<RawSample?> Latest(string device, CancellationToken stop);
    Task<IReadOnlyList<Mission>> Missions(CancellationToken stop);
    /// <returns>IDs of the new elements on the map of the mission. Fewer than shapes: the others were not taken.</returns>
    /// <param name="description">The same for all of them, it holds a mark by which they are found again.</param>
    Task<IReadOnlyList<string>> Draw(string mission, IReadOnlyList<Shape> shapes, string description, CancellationToken stop);
    /// <returns>IDs of the elements with this text in their description.</returns>
    Task<IReadOnlyList<string>> Find(string mission, string mark, CancellationToken stop);
    Task Remove(string mission, string element, CancellationToken stop);
}

/// <summary>Another service gave no useful answer. The message never contains a key.</summary>
/// <param name="status">HTTP status, 0 without an answer.</param>
/// <param name="wait">Seconds after which the service wants to be asked again, 0: not told.</param>
public sealed class ServiceException(string message, int status = 0, double wait = 0) : Exception(message)
{
    public int Status { get; } = status;
    public double Wait { get; } = wait;
}

/// <summary>Reads from the API of UAV-BOS. Only Draw and Remove write there, and only after a click.</summary>
public sealed class UavBos(HttpClient http, SettingsStore settings, Clock clock) : IUavBos
{
    private const int PageSize = 10000;
    private const string LayerName = "Land-Suche";

    public bool IsConfigured => settings.Current is { UavBosUrl: not "", UavBosKey: not "" };

    private async Task<JsonElement> Send(HttpMethod method, string path, object? content, int seconds, CancellationToken stop)
    {
        var (address, key) = (settings.Current.UavBosUrl, settings.Current.UavBosKey);
        using var request = new HttpRequestMessage(method, $"{address}/v1/{path}");
        request.Headers.TryAddWithoutValidation("X-API-Key", key);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (content is not null) request.Content = new StringContent(Json.Write(content), Encoding.UTF8, "application/json");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(TimeSpan.FromSeconds(seconds));
        var watch = Stopwatch.StartNew();
        try
        {
            using var response = await http.SendAsync(request, limit.Token);
            if (response.Headers.Date is { } date) clock.Observe(date, watch.Elapsed);
            if (!response.IsSuccessStatusCode) throw new ServiceException($"UAV-BOS antwortet mit HTTP {(int)response.StatusCode}", (int)response.StatusCode, Math.Clamp(response.Headers.RetryAfter?.Delta?.TotalSeconds ?? 0, 0, 300));
            if (response.StatusCode == HttpStatusCode.NoContent) return default;
            await using var body = await response.Content.ReadAsStreamAsync(limit.Token);
            using var document = await JsonDocument.ParseAsync(body, cancellationToken: limit.Token);
            return document.RootElement.Clone();
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or IOException or InvalidDataException or UriFormatException or InvalidOperationException
                                          || (error is OperationCanceledException && !stop.IsCancellationRequested))
        {
            throw new ServiceException("UAV-BOS antwortet nicht");
        }
    }

    private async Task<List<JsonElement>> All(string path, int size, int seconds, CancellationToken stop)
    {
        var items = new List<JsonElement>();
        while (true)
        {
            var answer = await Send(HttpMethod.Get, $"{path}{(path.Contains('?') ? '&' : '?')}limit={size}&offset={items.Count}", null, seconds, stop);
            var page = answer.List("data");
            items.AddRange(page);
            if (page.Count == 0 || answer.At("page").At("has_more").ValueKind != JsonValueKind.True) return items;
        }
    }

    public async Task<IReadOnlyList<Drone>> Drones(CancellationToken stop) =>
        (from device in await All("devices", 1000, 15, stop)
         // One in maintenance can fly all the same, and nobody would see it here
         where device.Text("device_type") == "drone" && device.Text("status") is not ("decommissioned" or "retired") && device.Text("id") is not null
         let model = device.At("model").Text("name") ?? ""
         select new Drone(device.Text("id")!, device.Text("display_name") ?? device.Text("name") ?? model, model)).ToList();

    public async Task<IReadOnlyList<RawSample>> History(string device, double from, double to, CancellationToken stop)
    {
        var path = $"devices/{Uri.EscapeDataString(device)}/telemetry/history?start={Iso(from)}&end={Iso(to)}";
        var samples = (await All(path, PageSize, 20, stop)).Select(Read).OfType<RawSample>().ToList();
        samples.Reverse();
        return samples;
    }

    public async Task<RawSample?> Latest(string device, CancellationToken stop)
    {
        try
        {
            return Read((await Send(HttpMethod.Get, $"devices/{Uri.EscapeDataString(device)}/telemetry/latest", null, 6, stop)).At("data"));
        }
        catch (ServiceException error) when (error.Status == 404)
        {
            return null;
        }
    }

    /// <summary>A sample as the API delivers it, null without a time.</summary>
    public static RawSample? Read(JsonElement sample)
    {
        if (sample.Time("recorded_at") is not { } time) return null;
        var (battery, altitude, position) = (sample.At("battery"), sample.At("altitude"), sample.At("position"));
        return new(time, battery.Number("capacity_percent"), position.Number("latitude"), position.Number("longitude"), altitude.Number("height_m"));
    }

    public async Task<IReadOnlyList<Mission>> Missions(CancellationToken stop) =>
        (from mission in await All("missions", 1000, 15, stop)
         where mission.Text("id") is not null && mission.Text("status") is "active" or "paused" && mission.Text("ended_at") is null
         orderby mission.Text("started_at") descending
         let name = mission.Text("keyword") ?? "Mission ohne Stichwort"
         let city = mission.Text("city")
         select new Mission(mission.Text("id")!, city is null ? name : $"{name}, {city}")).ToList();

    /// <summary>The API can only import KML and delete, not change.</summary>
    public async Task<IReadOnlyList<string>> Draw(string mission, IReadOnlyList<Shape> shapes, string description, CancellationToken stop)
    {
        XNamespace kml = "http://www.opengis.net/kml/2.2";
        static string Coordinates(IEnumerable<GeoPoint> line) => string.Join(' ', line.Select(point => string.Create(CultureInfo.InvariantCulture, $"{point.Longitude:F6},{point.Latitude:F6}")));
        var document = new XElement(kml + "kml", new XElement(kml + "Document", shapes.Select(shape => new XElement(kml + "Placemark",
            new XElement(kml + "name", shape.Title), new XElement(kml + "description", description),
            // Colours are written alpha, blue, green, red
            new XElement(kml + "Style", new XElement(kml + "LineStyle", new XElement(kml + "color", shape.IsStrong ? "ffb02a5b" : "b0b02a5b"), new XElement(kml + "width", shape.IsStrong ? 6 : 3)),
                new XElement(kml + "PolyStyle", new XElement(kml + "color", shape.IsStrong ? "38b02a5b" : "12b02a5b"))),
            shape.IsArea
                ? new XElement(kml + "Polygon", new XElement(kml + "outerBoundaryIs", new XElement(kml + "LinearRing", new XElement(kml + "coordinates", Coordinates(shape.Line.Append(shape.Line[0]))))))
                : new XElement(kml + "LineString", new XElement(kml + "tessellate", 1), new XElement(kml + "coordinates", Coordinates(shape.Line)))))));
        var text = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" + document.ToString(SaveOptions.DisableFormatting);
        var path = $"missions/{Uri.EscapeDataString(mission)}/map-elements/import";
        JsonElement answer;
        if (await LayerOf(mission, stop) is not var (layer, map)) answer = await Send(HttpMethod.Post, path, new { kml = text }, 45, stop);
        else
            try
            {
                answer = await Send(HttpMethod.Post, path, map is null ? new { kml = text, layer_id = layer } : new { kml = text, layer_id = layer, map_id = map }, 45, stop);
            }
            catch (ServiceException error) when (error.Status is 400 or 404 or 422)
            {
                // Somebody has deleted the layer. The area is more important than its layer
                layers.Remove(mission);
                answer = await Send(HttpMethod.Post, path, new { kml = text }, 45, stop);
            }
        var created = answer.At("data").List("created").Select(element => element.Text("id")).OfType<string>().ToList();
        return created;
    }

    private readonly Dictionary<string, (string Id, string? Map)> layers = []; // by mission, only used by the one loop that draws

    /// <summary>A layer of its own, so that everybody can switch the search area off. It can not be deleted, so there must be only one.</summary>
    /// <returns>Null: it goes without.</returns>
    private async Task<(string Id, string? Map)?> LayerOf(string mission, CancellationToken stop)
    {
        if (layers.TryGetValue(mission, out var known)) return known;
        var path = $"missions/{Uri.EscapeDataString(mission)}/map-layers";
        try
        {
            var layer = (await Send(HttpMethod.Get, path, null, 8, stop)).List("data").FirstOrDefault(layer => layer.Text("name") == LayerName && layer.At("is_active").ValueKind != JsonValueKind.False);
            if (layer.Text("id") is null) layer = (await Send(HttpMethod.Post, path, new { name = LayerName, description = "Wo eine vermisste Person an Land zuerst gesucht wird. Aus der Land-Suche." }, 8, stop)).At("data");
            return layer.Text("id") is { } id ? layers[mission] = (id, layer.At("map").Text("id")) : null;
        }
        catch (ServiceException)
        {
            return null; // an older UAV-BOS knows no layers, and a missing right is told by the drawing itself
        }
    }

    public async Task<IReadOnlyList<string>> Find(string mission, string mark, CancellationToken stop) =>
        (from element in await All($"missions/{Uri.EscapeDataString(mission)}/map-elements", 1000, 12, stop)
         where element.Text("description")?.Contains(mark) == true && element.Text("id") is not null
         select element.Text("id")!).ToList();

    public async Task Remove(string mission, string element, CancellationToken stop)
    {
        try
        {
            await Send(HttpMethod.Delete, $"missions/{Uri.EscapeDataString(mission)}/map-elements/{Uri.EscapeDataString(element)}", null, 8, stop);
        }
        catch (ServiceException error) when (error.Status == 404)
        {
            // Somebody has deleted it by hand
        }
    }

    private static string Iso(double time) => Clock.Date(time).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
}

/// <summary>Reads answers of other services: whatever is missing or has another type is null.</summary>
public static class JsonElementExtensions
{
    public static JsonElement At(this JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;

    public static List<JsonElement> List(this JsonElement element, string name) =>
        element.At(name) is { ValueKind: JsonValueKind.Array } list ? [.. list.EnumerateArray()] : [];

    public static double? Number(this JsonElement element, string name) =>
        element.At(name) is { ValueKind: JsonValueKind.Number } value ? value.GetDouble() : null;

    /// <summary>Null also for an empty text.</summary>
    public static string? Text(this JsonElement element, string name) =>
        element.At(name) is { ValueKind: JsonValueKind.String } value && value.GetString()!.Trim() is { Length: > 0 } text ? text : null;

    public static double? Time(this JsonElement element, string name) =>
        DateTimeOffset.TryParse(element.Text(name), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time) ? Clock.Seconds(time) : null;
}
