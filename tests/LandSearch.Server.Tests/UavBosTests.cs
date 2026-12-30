using System.Net;
using System.Text;
using System.Text.Json;
using LandSearch.Core;

namespace LandSearch.Server.Tests;

public class UavBosTests
{
    /// <summary>The API as openapi.json describes it, as far as drawing needs it.</summary>
    private sealed class Api : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];
        public List<string> Layers { get; } = [];
        public bool KnowsLayers { get; set; } = true;
        /// <summary>The layer was deleted on the web page.</summary>
        public bool IsLayerGone { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            var body = request.Content is null ? default : JsonDocument.Parse(await request.Content.ReadAsStringAsync(stop)).RootElement;
            var path = request.RequestUri!.AbsolutePath;
            var layer = JsonElementExtensions.Text(body, "layer_id");
            Requests.Add($"{request.Method} {path.Split('/')[^1]}{(layer is null ? "" : $" on {layer} of {JsonElementExtensions.Text(body, "map_id")}")}");
            static HttpResponseMessage Json(HttpStatusCode status, object value) => new(status) { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
            if (path.EndsWith("map-layers"))
            {
                if (!KnowsLayers) return Json(HttpStatusCode.NotFound, new { });
                if (request.Method == HttpMethod.Post) Layers.Add(body.Text("name")!);
                object Layer(string name) => new { id = $"layer {name}", name, is_active = true, map = new { id = "map" } };
                return request.Method == HttpMethod.Post ? Json(HttpStatusCode.Created, new { data = Layer(Layers[^1]) }) : Json(HttpStatusCode.OK, new { data = Layers.Select(Layer) });
            }
            if (layer is not null && IsLayerGone) return Json(HttpStatusCode.UnprocessableEntity, new { });
            return Json(HttpStatusCode.Created, new { data = new { created = new[] { new { id = "element" } } } });
        }
    }

    private static UavBos Client(Api api)
    {
        var settings = new SettingsStore(new(new(Directory.CreateTempSubdirectory("landsuche-test-").FullName)));
        settings.Update(current => current with { UavBosUrl = "http://uav-bos.test", UavBosKey = "key" });
        return new(new(api), settings, new());
    }

    private static readonly Shape Line = new("Zuerst absuchen", [new(53.4, 7.3), new(53.41, 7.31)], false, true);

    [Fact]
    public async Task Area_lies_on_one_layer_of_its_own()
    {
        var api = new Api();
        var client = Client(api);
        Assert.Equal(["element"], await client.Draw("m", [Line], "text", default));
        await client.Draw("m", [Line], "text", default);
        Assert.Equal(["GET map-layers", "POST map-layers", "POST import on layer Land-Suche of map", "POST import on layer Land-Suche of map"], api.Requests);
        // Another start of the program finds it again
        await Client(api).Draw("m", [Line], "text", default);
        Assert.Single(api.Layers);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task Without_a_layer_it_is_drawn_all_the_same(bool knowsLayers, bool isLayerGone)
    {
        var api = new Api { KnowsLayers = knowsLayers, IsLayerGone = isLayerGone };
        Assert.Equal(["element"], await Client(api).Draw("m", [Line], "text", default));
        Assert.Equal("POST import", api.Requests[^1]);
    }
}
