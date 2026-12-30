using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using LandSearch.Core;

namespace LandSearch.Server;

/// <summary>Where the timetable comes from.</summary>
public interface ITimetableSource
{
    /// <summary>Is it loaded without a click if there is none?</summary>
    bool IsFree { get; }
    /// <summary>Writes a timetable in the format GTFS (zip) into this file.</summary>
    Task Load(string path, IProgress<double> progress, CancellationToken stop);
}

/// <summary>All buses and trains in Germany from gtfs.de (DELFI e.V., CC BY 4.0). New once a week, for the next 30 days.</summary>
public sealed class GermanTimetable(HttpClient http, IConfiguration configuration, Clock clock) : ITimetableSource
{
    private const int Attempts = 12;
    private readonly string address = configuration["TimetableUrl"] ?? "https://download.gtfs.de/germany/free/latest.zip";

    public bool IsFree => false;

    public async Task Load(string path, IProgress<double> progress, CancellationToken stop)
    {
        EntityTagHeaderValue? version = null;
        File.Delete(path);
        // Over the mobile network it breaks off now and then: it goes on where it was
        for (var attempt = 1; ; attempt++)
        {
            var before = File.Exists(path) ? new FileInfo(path).Length : 0;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, address);
                if (before > 0 && version is not null)
                {
                    request.Headers.Range = new(before, null);
                    request.Headers.IfRange = new(version);
                }
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
                limit.CancelAfter(TimeSpan.FromSeconds(30));
                var watch = Stopwatch.StartNew();
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
                if (response.Headers.Date is { } date) clock.Observe(date, watch.Elapsed);
                if (!response.IsSuccessStatusCode) throw new ServiceException($"Der Fahrplan-Server antwortet mit HTTP {(int)response.StatusCode}", (int)response.StatusCode);
                var isRest = response.StatusCode == HttpStatusCode.PartialContent;
                if (!isRest) before = 0;
                version = response.Headers.ETag is { IsWeak: false } tag ? tag : null;
                var total = response.Content.Headers.ContentLength is { } length ? before + length : (long?)null;
                await using var file = new FileStream(path, isRest ? FileMode.Append : FileMode.Create);
                await using var body = await response.Content.ReadAsStreamAsync(limit.Token);
                var buffer = new byte[1 << 17];
                while (true)
                {
                    limit.CancelAfter(TimeSpan.FromSeconds(30)); // so long nothing may come
                    var count = await body.ReadAsync(buffer, limit.Token);
                    if (count == 0) break;
                    await file.WriteAsync(buffer.AsMemory(0, count), stop);
                    if (total > 0) progress.Report((double)file.Length / total.Value);
                }
                if (total is not null && file.Length != total) throw new HttpIOException(HttpRequestError.ResponseEnded);
                return;
            }
            catch (Exception error) when (error is HttpRequestException or HttpIOException or ServiceException { Status: >= 500 } || error is IOException and not HttpIOException && error.InnerException is System.Net.Sockets.SocketException || error is OperationCanceledException && !stop.IsCancellationRequested)
            {
                if (attempt >= Attempts) throw error as ServiceException ?? new ServiceException("Der Fahrplan-Server antwortet nicht");
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(20, 2 * attempt)), stop);
            }
        }
    }
}

/// <param name="State">none, loading, ready or old.</param>
/// <param name="Progress">Percent while it is loading.</param>
/// <param name="FirstDay">First and last day of the timetable, null without one.</param>
public sealed record TimetableView(string State, string Text, double? Progress, string? FirstDay, string? LastDay, string? Problem);

/// <summary>Holds the timetable and replaces it while the program runs.</summary>
public sealed class TimetableService(ITimetableSource source, DataFolder folder, SettingsStore settings, Clock clock, ILogger<TimetableService> log) : BackgroundService
{
    /// <summary>A new one comes every week, seconds.</summary>
    private const double Every = 7 * 86400;
    private const double Again = 6 * 3600;

    private readonly ReaderWriterLockSlim gate = new();
    private readonly SemaphoreSlim signal = new(0);
    private Timetable? current;
    /// <summary>A new timetable begins with today. Whoever is missing since yesterday still needs the one before.</summary>
    private Timetable? previous;
    private string? currentFile, previousFile;
    private volatile bool isWanted, isLoading;
    private double progress;
    private double triedAt = double.NegativeInfinity; // steady clock
    private volatile string? problem;
    /// <summary>Changes with every new timetable.</summary>
    public int Version { get; private set; }

    /// <summary>As long as this runs, the timetable stays.</summary>
    /// <returns>Default: there is none.</returns>
    public T? Use<T>(Func<Timetable, T> use)
    {
        gate.EnterReadLock();
        try
        {
            return current is null ? default : use(current);
        }
        finally
        {
            gate.ExitReadLock();
        }
    }

    /// <summary>With the timetable that holds this time, otherwise with the newest.</summary>
    public T? Use<T>(double earliest, double now, Func<Timetable, T> use)
    {
        gate.EnterReadLock();
        try
        {
            if (current is null) return default;
            if (previous is null) return use(current);
            // Everything, or at least from the last sighting on: the hours after it matter most
            int Worth(Timetable table) => new RideSearch(table, Clock.Germany) is var search && search.CoversSearch(earliest, now) ? 2 : search.Covers(earliest, Math.Min(now, earliest + RideSearch.Longest)) ? 1 : 0;
            return use(Worth(previous) > Worth(current) ? previous : current);
        }
        finally
        {
            gate.ExitReadLock();
        }
    }

    public TimetableView View
    {
        get
        {
            var (first, last, isOver) = Use(table => ((DateOnly?)table.FirstDay, (DateOnly?)table.LastDay, !new RideSearch(table, Clock.Germany).Covers(clock.Now, clock.Now)));
            var text = last is { } day ? $"Fahrplan bis {day:dd.MM.yyyy}{(isOver ? ", abgelaufen" : "")}." : "Noch kein Fahrplan geladen.";
            return new(isLoading ? "loading" : last is null ? "none" : isOver ? "old" : "ready", text, isLoading ? Math.Round(Volatile.Read(ref progress) * 100) : null, first?.ToString("dd.MM.yyyy"), last?.ToString("dd.MM.yyyy"), problem);
        }
    }

    /// <summary>Somebody has asked for it.</summary>
    public void Load()
    {
        if (isLoading) return;
        (isWanted, problem) = (true, null);
        signal.Release();
    }

    private IEnumerable<string> Files => Directory.EnumerateFiles(folder.Path, "fahrplan-*.bin").OrderDescending(StringComparer.Ordinal);

    public override Task StartAsync(CancellationToken stop)
    {
        // Left over if the power went off
        foreach (var file in Directory.EnumerateFiles(folder.Path, "fahrplan-*.neu").Append(folder.File("fahrplan.zip")).Where(File.Exists).ToList()) Delete(file);
        foreach (var file in Files.ToList())
        {
            if (previous is not null || Open(file) is not { } table) Delete(file);
            else if (current is null) (current, currentFile, Version) = (table, file, 1);
            else if (table.FirstDay < current.FirstDay) (previous, previousFile) = (table, file);
            else
            {
                table.Dispose();
                Delete(file);
            }
        }
        return base.StartAsync(stop);
    }

    private Timetable? Open(string file)
    {
        try
        {
            return new(file);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            log.LogWarning("Fahrplan {File}: {Message}", file, error.Message);
            return null;
        }
    }

    private void Delete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            log.LogWarning("{File}: {Message}", file, error.Message); // it goes with the next start
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        try
        {
            while (true)
            {
                var isOld = Use(table => (bool?)(clock.Now - table.BuiltAt > Every)) ?? true;
                var isDue = isOld && (settings.Current.LoadsTimetable || source.IsFree) && Clock.Steady - triedAt > Again;
                if (isWanted || isDue) await Renew(stop);
                await signal.WaitAsync(TimeSpan.FromSeconds(30), stop);
            }
        }
        catch (OperationCanceledException)
        {
            // The program ends
        }
    }

    private async Task Renew(CancellationToken stop)
    {
        (isWanted, isLoading, problem, triedAt) = (false, true, null, Clock.Steady);
        Volatile.Write(ref progress, 0);
        var download = folder.File("fahrplan.zip");
        try
        {
            await source.Load(download, new Direct(part => Volatile.Write(ref progress, part * 0.7)), stop);
            var now = clock.Now;
            var target = folder.File($"fahrplan-{(long)now:D12}.bin");
            await Task.Run(() =>
            {
                using var file = File.OpenRead(download);
                TimetableBuilder.Build(file, target, now, new Direct(part => Volatile.Write(ref progress, 0.7 + part * 0.3)), stop);
            }, stop);
            var next = Open(target) ?? throw new InvalidDataException("nicht lesbar");
            if (!new RideSearch(next, Clock.Germany).Covers(now + 86400 / 2, now + 86400 / 2) && Use(table => (bool?)new RideSearch(table, Clock.Germany).Covers(now, now)) == true)
            {
                next.Dispose();
                Delete(target);
                throw new ServiceException("Der geladene Fahrplan gilt heute nicht. Der bisherige bleibt");
            }
            gate.EnterWriteLock();
            // The same one loaded again must not push out the one that still holds yesterday
            var isNewer = current is not null && current.FirstDay < next.FirstDay;
            var gone = isNewer ? previous : current;
            if (isNewer) (previous, previousFile) = (current, currentFile);
            (current, currentFile, Version) = (next, target, Version + 1);
            gate.ExitWriteLock();
            gone?.Dispose();
            foreach (var file in Files.Where(file => Path.GetFileName(file) != Path.GetFileName(currentFile) && Path.GetFileName(file) != Path.GetFileName(previousFile)).ToList()) Delete(file);
            log.LogInformation("Fahrplan geladen: {Trips} Fahrten bis {Day}", next.TripCount, next.LastDay.ToString("dd.MM.yyyy"));
            GC.Collect(2, GCCollectionMode.Aggressive); // the build needs much for a moment, on a Pi others need it, too
        }
        catch (Exception error) when (error is not OperationCanceledException || !stop.IsCancellationRequested)
        {
            log.LogWarning(error, "Fahrplan");
            problem = error switch
            {
                ServiceException => $"{error.Message}.",
                InvalidDataException => "Der geladene Fahrplan ist nicht lesbar.",
                IOException => "Der Fahrplan ließ sich nicht speichern. Es müssen etwa 1 GB frei sein.",
                _ => "Der Fahrplan ließ sich nicht laden."
            };
        }
        finally
        {
            isLoading = false;
            Delete(download);
        }
    }

    /// <summary>Unlike Progress it reports at once and in order.</summary>
    private sealed class Direct(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
