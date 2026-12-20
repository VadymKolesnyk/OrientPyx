using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Localization;
using OrientPyx.Presentation.Services;

namespace OrientPyx.Presentation.ViewModels.Pages;

/// <summary>
/// The seeding and handicap controls shared by the two draw pages (the <c>DrawSeedingPanel</c> binds to it): the
/// earlier days (checkboxes), «За: часом / очками», the seeding source / field / count and the handicap rules. The page
/// owns it, fills it on load (<see cref="Load"/>), persists <see cref="ToSeedingSettings"/> / <see cref="ToPursuitSettings"/>
/// and is told of every edit through <see cref="Changed"/>.
/// </summary>
public sealed partial class DrawSeedingViewModel : ObservableObject
{
    private bool _loading;

    public DrawSeedingViewModel(ILocalizationService localization)
    {
        Localization = localization;
        SourceOptions =
        [
            new(SeedSource.PreviousDayPlace, "Seeding.Source.PreviousDayPlace", localization),
            new(SeedSource.DaysPlace, "Seeding.Source.DaysPlace", localization),
            new(SeedSource.PointsSum, "Seeding.Source.PointsSum", localization),
            new(SeedSource.Field, "Seeding.Source.Field", localization),
        ];
        BasisOptions =
        [
            new(DrawBasis.Time, "Seeding.Basis.Time", localization),
            new(DrawBasis.Points, "Seeding.Basis.Points", localization),
        ];
        RestOptions =
        [
            new(PursuitRestMode.MinuteBySum, "Pursuit.Rest.MinuteBySum", localization),
            new(PursuitRestMode.Mass, "Pursuit.Rest.Mass", localization),
            new(PursuitRestMode.DrawWithInterval, "Pursuit.Rest.DrawWithInterval", localization),
        ];
        _selectedSource = SourceOptions[0];
        _selectedBasis = BasisOptions[0];
        _selectedRest = RestOptions[0];
    }

    public ILocalizationService Localization { get; }

    /// <summary>Raised after the user edits any value (the page persists and refreshes).</summary>
    public event Action? Changed;

    public ObservableCollection<LabeledOption<SeedSource>> SourceOptions { get; }
    public ObservableCollection<LabeledOption<DrawBasis>> BasisOptions { get; }
    public ObservableCollection<LabeledOption<PursuitRestMode>> RestOptions { get; }
    public ObservableCollection<DrawDayCheck> Days { get; } = [];
    public ObservableCollection<FieldChoice> Fields { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowFieldPick))]
    private LabeledOption<SeedSource> _selectedSource;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPointSeconds))]
    private LabeledOption<DrawBasis> _selectedBasis;

    [ObservableProperty]
    private FieldChoice? _selectedField;

    [ObservableProperty]
    private bool _higherIsStronger = true;

    /// <summary>"Сіяти N" as typed; blank = everyone rated.</summary>
    [ObservableProperty]
    private string _countText = string.Empty;

    [ObservableProperty]
    private string _pointSeconds = "1";

    [ObservableProperty]
    private string _maxGap = "00:30:00";

    [ObservableProperty]
    private string _restartAfter = "00:31:00";

    [ObservableProperty]
    private LabeledOption<PursuitRestMode> _selectedRest;

    /// <summary>The seeding fields are on the panel (a group of the page seeds, or the lane page's switch).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowFieldPick))]
    private bool _showSeeding;

    /// <summary>The handicap fields are on the panel (some group's method is «Гандикап»).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPointSeconds))]
    private bool _showPursuit;

    /// <summary>A warning under the strip (handicap rules that cannot work); blank when fine.</summary>
    [ObservableProperty]
    private string _warning = string.Empty;

    public bool HasDays => Days.Count > 0;
    public bool ShowFieldPick => ShowSeeding && SelectedSource.Value == SeedSource.Field;
    public bool ShowPointSeconds => ShowPursuit && SelectedBasis.Value == DrawBasis.Points;

    public IReadOnlyList<Guid> CheckedDayIds => Days.Where(d => d.IsChecked).Select(d => d.DayId).ToList();

    public string? FieldKey => SelectedSource.Value == SeedSource.Field ? SelectedField?.Key : null;

    /// <summary>Fills the controls from a stored state; <paramref name="earlierDays"/> are the days below the drawn one.</summary>
    public void Load(
        SeedingSettings seeding, PursuitSettings pursuit, IEnumerable<EventDay> earlierDays,
        IEnumerable<CustomField> numberFields)
    {
        _loading = true;
        try
        {
            foreach (var d in Days)
                d.PropertyChanged -= OnDayChanged;
            Days.Clear();
            foreach (var day in earlierDays.OrderBy(d => d.Number))
            {
                var item = new DrawDayCheck(day.Id, day.Number,
                    string.Format(CultureInfo.CurrentCulture, Localization.Get("Seeding.Day"), day.Number))
                {
                    IsChecked = seeding.DayIds.Contains(day.Id),
                };
                item.PropertyChanged += OnDayChanged;
                Days.Add(item);
            }
            OnPropertyChanged(nameof(HasDays));

            Fields.Clear();
            foreach (var f in numberFields)
                Fields.Add(new FieldChoice(f.Key, f.Label));

            SelectedSource = SourceOptions.First(o => o.Value == seeding.Source);
            SelectedBasis = BasisOptions.First(o => o.Value == seeding.Basis);
            SelectedField = Fields.FirstOrDefault(f => f.Key == seeding.FieldKey);
            HigherIsStronger = seeding.HigherIsStronger;
            CountText = seeding.Count?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

            PointSeconds = pursuit.PointSeconds.ToString("0.##", CultureInfo.InvariantCulture);
            MaxGap = pursuit.MaxGap;
            RestartAfter = pursuit.RestartAfter;
            SelectedRest = RestOptions.First(o => o.Value == pursuit.Rest);
        }
        finally
        {
            _loading = false;
        }
    }

    public SeedingSettings ToSeedingSettings() => new()
    {
        Source = SelectedSource.Value,
        DayIds = CheckedDayIds.ToList(),
        Basis = SelectedBasis.Value,
        FieldKey = SelectedField?.Key ?? string.Empty,
        HigherIsStronger = HigherIsStronger,
        Count = Count,
    };

    public PursuitSettings ToPursuitSettings() => new()
    {
        PointSeconds = TryPointSeconds(out var p) ? p : 1m,
        MaxGap = MaxGap,
        RestartAfter = RestartAfter,
        Rest = SelectedRest.Value,
    };

    /// <summary>"Сіяти N": null for blank or not a positive whole number.</summary>
    public int? Count =>
        int.TryParse(CountText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : null;

    /// <summary>The handicap rules as the algorithm takes them; null when a value is unreadable.</summary>
    public PursuitOptions? TryPursuitOptions()
    {
        if (!StartTimeFormat.TryParse(MaxGap, out var max) || max is not { } maxGap
            || !StartTimeFormat.TryParse(RestartAfter, out var restart) || restart is not { } restartAfter
            || !TryPointSeconds(out var seconds))
            return null;
        return new PursuitOptions(SelectedBasis.Value, seconds, maxGap, restartAfter, SelectedRest.Value);
    }

    private bool TryPointSeconds(out decimal value) =>
        decimal.TryParse(PointSeconds.Trim().Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out value)
        && value > 0;

    /// <summary>Re-checks the handicap rules and sets <see cref="Warning"/>.</summary>
    public void Validate()
    {
        if (!ShowPursuit)
        {
            Warning = string.Empty;
            return;
        }
        if (!Days.Any(d => d.IsChecked))
            Warning = Localization.Get("Pursuit.Warn.NoDays");
        else if (TryPursuitOptions() is { } o && o.RestartAfter < o.MaxGap)
            Warning = Localization.Get("Pursuit.Warn.Restart");
        else
            Warning = string.Empty;
    }

    private void OnDayChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => Raise();

    private void Raise()
    {
        if (_loading)
            return;
        Validate();
        Changed?.Invoke();
    }

    partial void OnSelectedSourceChanged(LabeledOption<SeedSource> value) => Raise();
    partial void OnSelectedBasisChanged(LabeledOption<DrawBasis> value) => Raise();
    partial void OnSelectedFieldChanged(FieldChoice? value) => Raise();
    partial void OnHigherIsStrongerChanged(bool value) => Raise();
    partial void OnCountTextChanged(string value) => Raise();
    partial void OnPointSecondsChanged(string value) => Raise();
    partial void OnMaxGapChanged(string value) => Raise();
    partial void OnRestartAfterChanged(string value) => Raise();
    partial void OnSelectedRestChanged(LabeledOption<PursuitRestMode> value) => Raise();
    partial void OnShowPursuitChanged(bool value) => Validate();
}
