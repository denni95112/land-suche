using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LandSearch.Server;

/// <summary>
/// Seconds since 1970. The clock of a small server in a vehicle can be days off after the start. The answers of UAV-BOS and
/// of the server with the timetable carry the time and correct this one. As long as none has come, it follows the clock of the computer,
/// also when that one is set later.
/// </summary>
/// <param name="system">Clock of the computer, anybody can set it.</param>
public sealed partial class Clock(Func<DateTimeOffset>? system = null)
{
    private readonly Func<DateTimeOffset> system = system ?? (() => DateTimeOffset.UtcNow);
    private readonly Lock gate = new();
    private double time;
    private double steadyThen;
    private bool isObserved;

    /// <summary>
    /// Seconds of a clock that nobody can set and that goes on while the computer sleeps. For all intervals: with the other one
    /// a correction by hours would stop everything for hours.
    /// </summary>
    public static double Steady
    {
        get
        {
            // The usual steady clock of Linux stops during sleep, on Windows it does not
            if (OperatingSystem.IsLinux() && GetTime(BootTime, out var now) == 0) return now.Seconds + now.Nanoseconds / 1e9;
            return Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
        }
    }

    private const int BootTime = 7;

    [StructLayout(LayoutKind.Sequential)]
    private struct TimeSpec
    {
        public nint Seconds;
        public nint Nanoseconds;
    }

    [LibraryImport("libc", EntryPoint = "clock_gettime")]
    private static partial int GetTime(int clock, out TimeSpec time);

    private double Read() => isObserved ? time + Steady - steadyThen : Seconds(system());

    /// <summary>The time was compared with that of a service.</summary>
    public bool IsObserved
    {
        get { lock (gate) return isObserved; }
    }

    public double Now
    {
        get { lock (gate) return Read(); }
    }

    private void Set(double now)
    {
        time = now;
        steadyThen = Steady;
    }

    /// <param name="date">Header of an answer that just arrived, whole seconds.</param>
    /// <param name="duration">How long the request took.</param>
    public void Observe(DateTimeOffset date, TimeSpan duration)
    {
        lock (gate)
        {
            var earliest = Seconds(date);
            var latest = earliest + 1 + duration.TotalSeconds;
            Set(Math.Clamp(Read(), earliest, latest));
            isObserved = true;
        }
    }

    public static double Seconds(DateTimeOffset time) => time.ToUnixTimeMilliseconds() / 1000.0;

    public static DateTimeOffset Date(double seconds) => DateTimeOffset.FromUnixTimeMilliseconds((long)(seconds * 1000));

    public static readonly TimeZoneInfo Germany = FindZone();

    private static TimeZoneInfo FindZone()
    {
        foreach (var id in new[] { "Europe/Berlin", "W. Europe Standard Time" })
            if (TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone)) return zone;
        return TimeZoneInfo.Local;
    }

    public static string TimeOfDay(double seconds) => TimeZoneInfo.ConvertTime(Date(seconds), Germany).ToString("HH:mm");

    public static string Day(double seconds) => TimeZoneInfo.ConvertTime(Date(seconds), Germany).ToString("dd.MM.yyyy");
}
