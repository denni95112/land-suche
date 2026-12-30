using Microsoft.Extensions.Configuration;

namespace LandSearch.Server.Tests;

public class UpdateTests
{
    private readonly string folder = Directory.CreateTempSubdirectory("landsuche-update-").FullName;
    private string StatusFile => Path.Combine(folder, "status.json");
    private string Wish => Path.Combine(folder, "update-wunsch");
    private Updates Of(bool isDemo = false) => new(new(folder), new(isDemo), new ConfigurationManager { ["UpdateStatus"] = StatusFile });
    private void Status(string state, string? available, string message = "", string url = "https://github.com/denni95112/x/releases/tag/1") =>
        File.WriteAllText(StatusFile, $$"""{"installed":"0.0.1","state":"{{state}}","message":"{{message}}","channel":"beta","changedAt":1798600000.5,"available":{{(available is null ? "null" : $"\"{available}\"")}},"notes":"Neues","url":"{{url}}"}""");

    [Theory]
    [InlineData("0.3.0-beta.2", "0.3.0-beta.1", true)]
    [InlineData("0.3.0-beta.10", "0.3.0-beta.9", true)]
    [InlineData("0.3.0", "0.3.0-beta.9", true)]
    [InlineData("0.3.0-beta.1", "0.3.0", false)]
    [InlineData("0.3.0", "0.3.0", false)]
    [InlineData("0.10.0", "0.9.9", true)]
    [InlineData("0.2.9", "0.3.0-beta.1", false)]
    [InlineData("neu", "0.3.0", false)]
    public void Versions_are_compared_as_people_mean_it(string version, string than, bool isNewer) => Assert.Equal(isNewer, Updates.IsNewer(version, than));

    [Fact]
    public void Without_the_installer_nothing_is_offered()
    {
        Assert.Equal("unmanaged", Of().View!.State);
        Assert.Contains("nicht mit", Assert.Throws<InputException>(() => Of().Ask("aktualisieren", null)).Message);
        Assert.Null(Of(isDemo: true).View);
        File.WriteAllText(StatusFile, "{ broken");
        Assert.Equal("unmanaged", Of().View!.State);
    }

    [Fact]
    public void New_version_is_offered_and_only_a_click_starts_it()
    {
        Status("ready", "99.0.0");
        var updates = Of();
        Assert.Equal(("ready", "99.0.0", true), (updates.View!.State, updates.View.Available, updates.HasNew));
        Assert.False(File.Exists(Wish));
        Assert.Equal("Es läuft etwas.", Assert.Throws<InputException>(() => updates.Ask("aktualisieren", "Es läuft etwas.")).Message);
        Assert.Throws<InputException>(() => updates.Ask("; rm -rf /", null));
        Assert.False(File.Exists(Wish));
        updates.Ask("aktualisieren", null);
        Assert.Equal("aktualisieren", File.ReadAllText(Wish));
        Assert.Equal("running", updates.View!.State);
        Assert.Contains("schon", Assert.Throws<InputException>(() => updates.Ask("aktualisieren", null)).Message);
        // Nobody listens
        File.SetLastWriteTimeUtc(Wish, DateTime.UtcNow.AddMinutes(-10));
        Assert.Equal("failed", updates.View!.State);
    }

    [Fact]
    public void Old_status_offers_nothing_old_and_no_foreign_link()
    {
        Status("done", "0.0.1", "Version 0.0.1 ist installiert.", "javascript:alert(1)");
        var view = Of().View!;
        Assert.Null(view.Available);
        Assert.Null(view.Url);
        Assert.Contains("keine neuere", Assert.Throws<InputException>(() => Of().Ask("aktualisieren", null)).Message);
        Of().Ask("suchen", "eine Suche stört dabei nicht");
        Assert.Equal("suchen", File.ReadAllText(Wish));
    }
}
