using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Disciplines.Plugins;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Services;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Core;

/// <summary>Plugin API 6 in the adapter: a discipline awarding «Очки» itself and sharing another's settings.</summary>
[Collection(AppCollection.Name)]
public sealed class PluginApi6Tests
{
    private static IServiceProvider Sp => TestEnvironment.Instance.Services;

    private sealed class Owner : Discipline
    {
        public override string Id => "t6.owner";
        public override string Name => "Owner";
        public override IEnumerable<SettingDef> Settings =>
            [Setting.Decimal("first", "first", 100m, scope: SettingScope.Competition)];
        public override bool AwardsPoints => true;
        public override decimal? Points(PointsContext ctx) =>
            ctx.Row.Place is { } place ? ctx.Setting<decimal>("first") - (place - 1) : null;
    }

    private sealed class Sharer : Discipline
    {
        public override string Id => "t6.sharer";
        public override string Name => "Sharer";
        public override BuiltinDiscipline BasedOn => BuiltinDiscipline.ScoreByCount;
        public override IEnumerable<SettingDef> Settings => [Setting.Int("own", "own", 1)];
        public override string? SharesSettingsWith => "t6.owner";
        public override bool AwardsPoints => true;
    }

    private sealed class Stray : Discipline
    {
        public override string Id => "t6.stray";
        public override string Name => "Stray";
        public override IEnumerable<SettingDef> Settings => [Setting.Int("own", "own", 1)];
        public override string? SharesSettingsWith => "other.owner";   // another plugin's discipline
    }

    private sealed class Throws : Discipline
    {
        public override string Id => "t6.throws";
        public override string Name => "Throws";
        public override bool AwardsPoints => true;
        public override decimal? Points(PointsContext ctx) => throw new InvalidOperationException("boom");
    }

    private sealed class RelayPoints : Discipline
    {
        public override string Id => "t6.relay";
        public override string Name => "Relay";
        public override BuiltinDiscipline BasedOn => BuiltinDiscipline.Relay;
        public override bool AwardsPoints => true;
    }

    private sealed class RogainePoints : Discipline
    {
        public override string Id => "t6.rogaine";
        public override string Name => "Rogaine";
        public override BuiltinDiscipline BasedOn => BuiltinDiscipline.Rogaine;
        public override bool AwardsPoints => true;
    }

    private sealed class OtherOwner : Discipline
    {
        public override string Id => "other.owner";
        public override string Name => "Other";
        public override IEnumerable<SettingDef> Settings => [Setting.Int("x", "x", 1)];
    }

    private sealed class Catalog(params LoadedPlugin[] plugins) : IPluginCatalog
    {
        public IReadOnlyList<LoadedPlugin> Plugins { get; } = plugins;
        public IReadOnlyList<PluginLoadError> Errors => [];
        public string UserFolder => string.Empty;
        public IReadOnlyList<string> Folders => [];
        public bool IsEnabled(string pluginId) => true;
        public Task SetEnabledAsync(string pluginId, bool enabled, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
        public event EventHandler? EnabledChanged { add { } remove { } }
    }

    private static LoadedPlugin Plugin(string id, params Discipline[] disciplines) =>
        new(new PluginInfo(id, id, "1.0", MinApiVersion: 6), string.Empty, disciplines, [],
            new Dictionary<string, IReadOnlyDictionary<string, string>>());

    private static IDisciplineStrategyProvider Provider() => new DisciplineStrategyProvider(
        Sp.GetServices<IDisciplineStrategy>(),
        Sp.GetRequiredService<ICourseDistanceCalculator>(),
        new Catalog(
            Plugin("t6", new Owner(), new Sharer(), new Stray(), new Throws(), new RelayPoints(), new RogainePoints()),
            Plugin("other", new OtherOwner())),
        Sp.GetRequiredService<PluginRuntimeErrors>(),
        log: null);

    private static PointsContext At(int place) => new() { Row = new ResultRow { Place = place } };

    [Fact]
    public void Builtins_KeepTheirOwnSettingsAndNoOwnPoints()
    {
        var setCourse = Provider().For(DisciplineId.SetCourse);
        Assert.False(setCourse.AwardsOwnPoints);
        Assert.Null(setCourse.OwnPoints(At(1)));
        Assert.Equal(setCourse.Id, setCourse.SettingsOwnerId);
    }

    [Fact]
    public void Sharer_UsesTheOwnersSettingsAndSavedValues()
    {
        var provider = Provider();
        var owner = provider.For(new DisciplineId("t6.owner"));
        var sharer = provider.For(new DisciplineId("t6.sharer"));
        Assert.Equal(owner.Id, sharer.SettingsOwnerId);
        Assert.Equal(["first"], sharer.Settings.Select(s => s.Key));

        var day = Guid.NewGuid();
        PluginSettingsRow[] rows = [new() { EventDayId = null, DisciplineId = owner.Id, Json = """{"first":50}""" }];
        Assert.Equal(50m, DisciplineSettings.Resolve(sharer, rows, day).Get<decimal>("first"));
        Assert.Equal(50m, DisciplineSettings.Resolve(owner, rows, day).Get<decimal>("first"));
    }

    [Fact]
    public void SharingAnotherPluginsDiscipline_KeepsOwnSettings()
    {
        var stray = Provider().For(new DisciplineId("t6.stray"));
        Assert.Equal(stray.Id, stray.SettingsOwnerId);
        Assert.Equal(["own"], stray.Settings.Select(s => s.Key));
    }

    [Fact]
    public void OwnPoints_ComeFromTheDiscipline()
    {
        var owner = Provider().For(new DisciplineId("t6.owner"));
        Assert.True(owner.AwardsOwnPoints);
        var settings = new SettingValues(new Dictionary<string, object?> { ["first"] = 100m }, owner.Settings);
        Assert.Equal(97m, owner.OwnPoints(new PointsContext { Row = new ResultRow { Place = 4 }, Settings = settings }));
    }

    [Fact]
    public void OwnPoints_ThatThrow_GiveNoPoints()
    {
        var throws = Provider().For(new DisciplineId("t6.throws"));
        Assert.True(throws.AwardsOwnPoints);
        Assert.Null(throws.OwnPoints(At(1)));
    }

    [Fact]
    public void OwnPoints_AreForIndividualFormatsAndRelays()
    {
        Assert.True(Provider().For(new DisciplineId("t6.relay")).AwardsOwnPoints);      // API 8
        Assert.False(Provider().For(new DisciplineId("t6.rogaine")).AwardsOwnPoints);
    }
}
