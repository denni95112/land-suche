using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using LandSearch.Server;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.ResponseCompression;

if (OperatingSystem.IsWindows() && Environment.UserInteractive) Console.OutputEncoding = System.Text.Encoding.UTF8;

// The files lie next to the program, wherever it is started from. "--demo" alone would take the next option as its value
var options = args.Select(argument => argument == "--demo" ? "--demo=true" : argument).ToArray();
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = options, ContentRootPath = AppContext.BaseDirectory });
builder.Host.UseWindowsService(service => service.ServiceName = "Land-Suche").UseSystemd();

// As a service the program may not create its own source in the event log of Windows. This one always exists
#pragma warning disable CA1416 // only on Windows, checked in the line itself
if (OperatingSystem.IsWindows()) builder.Services.Configure<Microsoft.Extensions.Logging.EventLog.EventLogSettings>(log => log.SourceName = ".NET Runtime");
#pragma warning restore CA1416

// Demo: made-up drones and their own database
var mode = new Mode(builder.Configuration.GetValue<bool>("Demo"));
var data = Path.GetFullPath(builder.Configuration["Data"] ?? "daten", AppContext.BaseDirectory);
var folder = new DataFolder(mode.IsDemo ? Path.Combine(data, "vorfuehrung") : data);

var services = builder.Services;
services.AddSingleton(mode).AddSingleton(folder).AddSingleton<Clock>().AddSingleton<Database>().AddSingleton<SettingsStore>().AddSingleton<Login>().AddSingleton<Updates>();
if (mode.IsDemo)
{
    services.AddSingleton<Demo>().AddSingleton<IUavBos>(provider => provider.GetRequiredService<Demo>()).AddSingleton<ITimetableSource>(provider => provider.GetRequiredService<Demo>());
}
else
{
    services.AddHttpClient(nameof(UavBos)).ConfigurePrimaryHttpMessageHandler(NewHandler);
    services.AddHttpClient(nameof(GermanTimetable)).ConfigurePrimaryHttpMessageHandler(NewHandler);
    services.AddSingleton<IUavBos>(provider => new UavBos(Client(provider, nameof(UavBos)), provider.GetRequiredService<SettingsStore>(), provider.GetRequiredService<Clock>()));
    services.AddSingleton<ITimetableSource>(provider => new GermanTimetable(Client(provider, nameof(GermanTimetable)), provider.GetRequiredService<IConfiguration>(), provider.GetRequiredService<Clock>()));
}
services.AddSingleton<TimetableService>().AddHostedService(provider => provider.GetRequiredService<TimetableService>());
services.AddSingleton<SearchService>().AddSingleton<RideService>();
services.AddSingleton<Drawer>().AddHostedService(provider => provider.GetRequiredService<Drawer>());
services.AddSingleton<DroneService>().AddHostedService(provider => provider.GetRequiredService<DroneService>());

// Timetable and drones are helpers: if one of them fails, the search goes on
services.Configure<HostOptions>(host => host.BackgroundServiceExceptionBehavior = BackgroundServiceExceptionBehavior.Ignore);
services.Configure<RouteHandlerOptions>(handlers => handlers.ThrowOnBadRequest = true);
services.ConfigureHttpJsonOptions(json => Json.Set(json.SerializerOptions));
services.AddResponseCompression(compression => compression.MimeTypes = ResponseCompressionDefaults.MimeTypes);
services.AddDataProtection().SetApplicationName("Landsuche").PersistKeysToFileSystem(new(folder.File("schluessel")));
services.AddAuthorization().AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(cookie =>
{
    cookie.Cookie.Name = mode.IsDemo ? "landsuche_vorfuehrung" : "landsuche";
    cookie.Cookie.SameSite = SameSiteMode.Strict;
    cookie.ExpireTimeSpan = TimeSpan.FromDays(30);
    cookie.SlidingExpiration = true;
    // The pages ask with fetch, there is nothing to redirect
    cookie.Events.OnRedirectToLogin = context => Answer(context.HttpContext, 401, "Bitte melde dich an.");
    cookie.Events.OnValidatePrincipal = context =>
    {
        if (!context.HttpContext.RequestServices.GetRequiredService<Login>().IsValid(context.Principal)) context.RejectPrincipal();
        return Task.CompletedTask;
    };
});

var app = builder.Build();
app.UseResponseCompression();
app.UseExceptionHandler(handler => handler.Run(context =>
{
    var error = context.Features.Get<IExceptionHandlerFeature>()?.Error;
    return error is ConflictException ? Answer(context, 409, error.Message)
        : error is InputException ? Answer(context, 422, error.Message)
        : error is BadHttpRequestException ? Answer(context, 400, "Die Eingabe ist unvollständig.")
        : Answer(context, 500, "Der Server meldet einen Fehler. Einzelheiten stehen im Protokoll des Programms.");
}));
app.Use((context, next) =>
{
    var headers = context.Response.Headers;
    headers.ContentSecurityPolicy = "default-src 'self'; img-src 'self' data: https://tile.openstreetmap.org; style-src 'self' 'unsafe-inline'; object-src 'none'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'";
    headers["Referrer-Policy"] = "strict-origin"; // the map tiles need the origin
    headers.XContentTypeOptions = "nosniff";
    if (context.Request.Path.StartsWithSegments("/api"))
    {
        headers.CacheControl = "no-store";
        // Other pages can not send this header
        if (!HttpMethods.IsGet(context.Request.Method) && !context.Request.Headers.ContainsKey("X-Requested-With")) return Answer(context, 403, "Die Abfrage kommt nicht von dieser Seite.");
    }
    return next(context);
});
if (mode.IsDemo) app.Use((context, next) =>
{
    // Nothing in the demo is worth protecting
    context.User = new(new System.Security.Claims.ClaimsIdentity("demo"));
    return next(context);
});
else app.UseAuthentication();
app.UseAuthorization();
app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    // The names of the files under assets change with their content
    OnPrepareResponse = context => context.Context.Response.Headers.CacheControl = context.Context.Request.Path.StartsWithSegments("/assets") ? "public, max-age=31536000, immutable" : "no-cache"
});
Api.Map(app);
app.MapFallbackToFile("index.html", new StaticFileOptions { OnPrepareResponse = context => context.Context.Response.Headers.CacheControl = "no-cache" });

app.Lifetime.ApplicationStarted.Register(() =>
{
    var port = app.Urls.Select(url => new Uri(url.Replace("*", "localhost").Replace("+", "localhost").Replace("[::]", "localhost").Replace("0.0.0.0", "localhost")).Port).FirstOrDefault();
    var addresses = NetworkInterface.GetAllNetworkInterfaces().Where(network => network.OperationalStatus == OperationalStatus.Up).SelectMany(network => network.GetIPProperties().UnicastAddresses)
        .Select(address => address.Address).Where(address => address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(address)).Select(address => $"http://{address}:{port}");
    app.Logger.LogInformation("Land-Suche {Version}{Demo} läuft.\n  Auf diesem Rechner: http://localhost:{Port}\n  Im Netzwerk: {Addresses}\n  Daten: {Folder}",
        Api.Version, mode.IsDemo ? " (Vorführung)" : "", port, string.Join(", ", addresses), folder.Path);
});
app.Run();
return;

static HttpMessageHandler NewHandler() => new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(5), PooledConnectionLifetime = TimeSpan.FromMinutes(5), AutomaticDecompression = DecompressionMethods.All, AllowAutoRedirect = false };

static HttpClient Client(IServiceProvider provider, string name)
{
    var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(name);
    client.Timeout = Timeout.InfiniteTimeSpan; // every request has its own limit
    return client;
}

static Task Answer(HttpContext context, int status, string error)
{
    context.Response.StatusCode = status;
    return context.Response.WriteAsJsonAsync(new { error });
}

/// <summary>Visible for the tests.</summary>
public partial class Program;
