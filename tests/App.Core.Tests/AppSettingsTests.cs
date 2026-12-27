using Irc.Storage;

namespace App.Core.Tests;

public class AppSettingsTests
{
    [Fact]
    public void OldSettings_KeepRunningAfterClosing()
    {
        // So speicherte es 0.2.4, auch wenn niemand die Option je angefasst hatte.
        using var database = new ChatDatabase(":memory:");
        database.SetSetting("app", new { Theme = "nord", CloseToTray = false });
        var settings = database.GetSetting<AppSettings>("app")!;
        Assert.Equal(("nord", true), (settings.Theme, settings.KeepRunning));

        database.SetSetting("app", settings with { KeepRunning = false });
        Assert.False(database.GetSetting<AppSettings>("app")!.KeepRunning);
    }
}
