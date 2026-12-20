using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using OrientPyx.Localization;

namespace OrientPyx.Presentation.ViewModels.Pages;

/// <summary>A combo choice whose caption is a localization key (re-read on a language switch).</summary>
public class LabeledOption : ObservableObject
{
    private readonly ILocalizationService _localization;
    private readonly string _key;

    protected LabeledOption(string key, ILocalizationService localization)
    {
        _key = key;
        _localization = localization;
        _localization.PropertyChanged += OnLocalizationChanged;
    }

    public string Label => _localization.Get(_key);

    private void OnLocalizationChanged(object? sender, PropertyChangedEventArgs e) => OnPropertyChanged(nameof(Label));
}

/// <summary>A <see cref="LabeledOption"/> carrying a value.</summary>
public sealed class LabeledOption<T> : LabeledOption
{
    public LabeledOption(T value, string key, ILocalizationService localization) : base(key, localization)
    {
        Value = value;
    }

    public T Value { get; }
}

/// <summary>A combo choice with a fixed caption (a participant field's label).</summary>
public sealed record FieldChoice(string Key, string Label);

/// <summary>One earlier day's checkbox in the seeding / handicap strip.</summary>
public sealed partial class DrawDayCheck : ObservableObject
{
    public DrawDayCheck(Guid dayId, int number, string label)
    {
        DayId = dayId;
        Number = number;
        Label = label;
    }

    public Guid DayId { get; }
    public int Number { get; }
    public string Label { get; }

    [ObservableProperty]
    private bool _isChecked;
}
