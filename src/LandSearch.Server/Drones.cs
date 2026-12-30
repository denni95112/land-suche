using System.Collections.Concurrent;

namespace LandSearch.Server;

/// <param name="Age">Seconds, null without any data.</param>
public sealed record DroneView(string Id, string Name, double[]? Place, double? Battery, double? Height, double? Age);

/// <summary>Where are the drones? Asks UAV-BOS only while a page wants to know it.</summary>
public sealed class DroneService(IUavBos uavBos, Clock clock, ILogger<DroneService> log) : BackgroundService
{
    private const double ListEvery = 300;
    private const double AskedFor = 20; // so long after the last question of a page

    private readonly ConcurrentDictionary<string, RawSample> latest = new();
    private IReadOnlyList<Drone> list = [];
    private double listAt = double.NegativeInfinity;
    private double askedAt = double.NegativeInfinity;
    private readonly Dictionary<string, double> next = []; // steady clock, by drone
    private double pause; // steady clock
    /// <summary>UAV-BOS answers about 60 times a minute, and the drawing needs some of them.</summary>
    private const double MostInAMinute = 30, Idle = 60;
    public string? Problem { get; private set; }

    public IReadOnlyList<DroneView> Views()
    {
        askedAt = Clock.Steady;
        var now = clock.Now;
        return list.Select(drone =>
        {
            var sample = latest.GetValueOrDefault(drone.Id);
            return new DroneView(drone.Id, drone.Name, sample?.Place is { } place ? [place.Latitude, place.Longitude] : null, sample?.Percent, sample?.Height, sample is null ? null : Math.Max(0, now - sample.Time));
        }).ToList();
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        try
        {
            while (await timer.WaitForNextTickAsync(stop))
            {
                if (!uavBos.IsConfigured || Clock.Steady - askedAt > AskedFor || pause > Clock.Steady) continue;
                try
                {
                    await Read(stop);
                    Problem = null;
                }
                catch (ServiceException error)
                {
                    if (Problem != error.Message) log.LogWarning("Drohnen: {Message}", error.Message);
                    Problem = error.Message;
                    if (error.Status == 429) pause = Clock.Steady + Math.Max(20, error.Wait);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    // The drones are only an extra, they must never take the search away from everybody
                    log.LogError(error, "Drohnen");
                    Problem = "Die Antwort von UAV-BOS ist nicht lesbar";
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The program ends
        }
    }

    private async Task Read(CancellationToken stop)
    {
        if (list.Count == 0 || Clock.Steady - listAt > ListEvery)
        {
            list = await uavBos.Drones(stop);
            listAt = Clock.Steady;
        }
        // One that does not fly is only asked now and then
        bool Flies(Drone drone) => latest.TryGetValue(drone.Id, out var sample) && clock.Now - sample.Time < 600;
        var every = Math.Max(5, list.Count(Flies) * 60 / MostInAMinute);
        foreach (var drone in list)
        {
            if (next.GetValueOrDefault(drone.Id) > Clock.Steady) continue;
            if (await uavBos.Latest(drone.Id, stop) is { } sample) latest[drone.Id] = sample;
            next[drone.Id] = Clock.Steady + (Flies(drone) ? every : Idle);
        }
    }
}
