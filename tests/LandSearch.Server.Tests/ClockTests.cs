namespace LandSearch.Server.Tests;

public class ClockTests
{
    private static double System => Clock.Seconds(DateTimeOffset.UtcNow);

    [Fact]
    public void Follows_the_computer_until_a_service_tells_the_time()
    {
        var clock = new Clock();
        Assert.False(clock.IsObserved);
        Assert.Equal(System, clock.Now, 0.1);
        // The computer is ten hours behind, the BSH knows better
        clock.Observe(DateTimeOffset.UtcNow.AddHours(10), TimeSpan.FromMilliseconds(50));
        Assert.True(clock.IsObserved);
        Assert.InRange(clock.Now - System, 35995, 36005);
        // Afterwards it runs on by itself
        var before = clock.Now;
        Thread.Sleep(300);
        Assert.InRange(clock.Now - before, 0.25, 0.6);
    }
}
