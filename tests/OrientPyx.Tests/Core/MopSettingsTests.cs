using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Models.Mop;
using OrientPyx.Presentation.ViewModels.Pages;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Core;

/// <summary>
/// The MOP output's settings: this computer's part (server, options, interval) in app.db, the competition's part (id,
/// password, organisation) in its own event.db — so another competition never sends into the same id — and the
/// plain-language reason of every failure the run can meet.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class MopSettingsTests
{
    private static IServiceProvider Sp => TestEnvironment.Instance.Services;
    private static ICompetitionEditorService Editor => Sp.GetRequiredService<ICompetitionEditorService>();
    private static IAppSettingsService AppSettings => Sp.GetRequiredService<IAppSettingsService>();
    private static IEventStore Store => Sp.GetRequiredService<IEventStore>();

    [Fact]
    public void Connection_PresetsDefaultsAndNormalisation()
    {
        Assert.Equal("https://api.oresults.eu/meos", MopConnectionSettings.UrlOf(MopServer.OResults, "http://ignored"));
        Assert.Equal("https://www.melin.nu/online/emma/emmaupdate.php", MopConnectionSettings.UrlOf(MopServer.LiveResultat, ""));
        Assert.Equal("http://127.0.0.1:8080/mop", MopConnectionSettings.UrlOf(MopServer.Custom, " http://127.0.0.1:8080/mop "));
        Assert.True(MopConnectionSettings.IsValidUrl("https://api.oresults.eu/meos"));
        Assert.False(MopConnectionSettings.IsValidUrl("ftp://example.org/mop"));
        Assert.False(MopConnectionSettings.IsValidUrl("api.oresults.eu/meos"));

        var defaults = new MopConnectionSettings();
        Assert.Equal((MopServer.Custom, true, true, false, 15, true),
            (defaults.Server, defaults.Compress, defaults.SplitsAfterReadout, defaults.PreviousDays, defaults.IntervalSeconds, defaults.OnChange));
        Assert.Equal(MopConnectionSettings.MinIntervalSeconds, new MopConnectionSettings { IntervalSeconds = 1 }.Normalized().IntervalSeconds);
        Assert.Equal(MopConnectionSettings.MaxIntervalSeconds, new MopConnectionSettings { IntervalSeconds = 99999 }.Normalized().IntervalSeconds);
        Assert.Equal(MopServer.Custom, new MopConnectionSettings { Server = (MopServer)42 }.Normalized().Server);
    }

    [Fact]
    public async Task Connection_RoundTripsThroughAppDb()
    {
        var before = await AppSettings.GetMopConnectionSettingsAsync();
        try
        {
            await AppSettings.SaveMopConnectionSettingsAsync(new MopConnectionSettings
            {
                Server = MopServer.Custom,
                CustomUrl = "  http://127.0.0.1:9/mop  ",
                Compress = false,
                SplitsAfterReadout = false,
                PreviousDays = true,
                IntervalSeconds = 2,
                OnChange = false,
            });
            var read = await AppSettings.GetMopConnectionSettingsAsync();
            Assert.Equal((MopServer.Custom, "http://127.0.0.1:9/mop", false, false, true, MopConnectionSettings.MinIntervalSeconds, false),
                (read.Server, read.CustomUrl, read.Compress, read.SplitsAfterReadout, read.PreviousDays, read.IntervalSeconds, read.OnChange));
            Assert.Equal("http://127.0.0.1:9/mop", read.Url);
        }
        finally
        {
            await AppSettings.SaveMopConnectionSettingsAsync(before);
        }
    }

    [Fact]
    public async Task Competition_RoundTripsThroughItsOwnEventDb()
    {
        var a = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("mopset_a"));
        var b = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("mopset_b"));

        await a.SelectAsync();
        var empty = await Editor.GetMopCompetitionSettingsAsync();
        Assert.Equal((string.Empty, string.Empty, (IofOrganisationSource?)null), (empty.CompetitionId, empty.Password, empty.Organisation));
        await Editor.SaveMopCompetitionSettingsAsync(new MopCompetitionSettings
        {
            CompetitionId = " 4711 ",
            Password = " s3cret ",
            Organisation = IofOrganisationSource.Region,
        });
        var read = await Editor.GetMopCompetitionSettingsAsync();
        Assert.Equal(("4711", "s3cret", (IofOrganisationSource?)IofOrganisationSource.Region), (read.CompetitionId, read.Password, read.Organisation));

        // In the competition's event.db — so the password travels with its .opyx archive (the help says so).
        using (var stored = JsonDocument.Parse(Assert.IsType<string>(await Store.GetMopJsonAsync(a.Folder))))
            Assert.Equal("s3cret", stored.RootElement.GetProperty("Password").GetString());

        // Another competition has its own (none yet), and a broken row reads as the defaults.
        await b.SelectAsync();
        Assert.Equal(string.Empty, (await Editor.GetMopCompetitionSettingsAsync()).CompetitionId);
        await Store.SaveMopJsonAsync(b.Folder, "{not json");
        Assert.Equal(string.Empty, (await Editor.GetMopCompetitionSettingsAsync()).CompetitionId);

        await a.SelectAsync();
        Assert.Equal("4711", (await Editor.GetMopCompetitionSettingsAsync()).CompetitionId);
    }

    [Fact]
    public void Failures_AreNamedInPlainLanguage()
    {
        var uk = Strings("uk-UA");
        string KeyOf(Exception ex)
        {
            var (key, _) = MopViewModel.FailureOf(ex);
            Assert.True(uk.ContainsKey(key), $"no text for {key}");
            return key;
        }

        Assert.Equal("Mop.Log.Error.BadPassword", KeyOf(new MopServerException(MopServerStatus.BadPassword, "BADPWD")));
        Assert.Equal("Mop.Log.Error.BadCompetition", KeyOf(new MopServerException(MopServerStatus.BadCompetition, "BADCMP")));
        Assert.Equal("Mop.Log.Error.ServerError", KeyOf(new MopServerException(MopServerStatus.Error, "ERROR")));
        Assert.Equal("Mop.Log.Error.NotMop", KeyOf(new MopServerException(MopServerStatus.NotMop, "<html>")));
        Assert.Equal("Mop.Log.Error.NotMop", KeyOf(new MopServerException(MopServerStatus.Unknown, "WHAT")));
        foreach (var kind in Enum.GetValues<PublishFailureKind>())
            Assert.Equal($"Mop.Log.Error.{kind}", KeyOf(new PublishException(kind, "detail")));
        Assert.Equal("Mop.Log.Error.Unknown", KeyOf(new InvalidOperationException("boom")));
        Assert.Equal("BADPWD", MopViewModel.FailureOf(new MopServerException(MopServerStatus.BadPassword, "BADPWD")).Detail);
    }

    private static Dictionary<string, string> Strings(string culture)
    {
        var path = Path.Combine(TestEnvironment.RepoRoot, "src", "OrientPyx.Localization", "Resources", $"{culture}.json");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path))!;
    }
}
