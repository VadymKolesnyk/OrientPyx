using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Localization;
using OrientPyx.Plugins.Sdk;

namespace OrientPyx.Presentation.ViewModels.Dialogs;

/// <summary>
/// «Поправка часу станцій» of the day: the start, the finish and every КП, each with a «±г:хв:с» field (blank = 0).
/// Callers await <see cref="Completion"/> for the new offsets, or null on cancel. Opened from the read-out page («Дистанція ▾»).
/// </summary>
public sealed partial class ClockOffsetsViewModel : ObservableObject
{
    private readonly TaskCompletionSource<ClockOffsets?> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public ClockOffsetsViewModel(ILocalizationService localization, ClockOffsets offsets, IReadOnlyList<ControlPoint> points)
    {
        Localization = localization;
        Start = new ClockOffsetRow(string.Empty, offsets.Start, this, isControl: false);
        Finish = new ClockOffsetRow(string.Empty, offsets.Finish, this, isControl: false);
        var codes = points
            .Where(p => p.Type == ControlPointType.Regular && p.Code.Trim().Length > 0)
            .Select(p => p.Code.Trim())
            .Concat(offsets.Controls.Keys)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(c => long.TryParse(c, out var n) ? n : long.MaxValue)
            .ThenBy(c => c, StringComparer.OrdinalIgnoreCase);
        Controls = new ObservableCollection<ClockOffsetRow>(
            codes.Select(c => new ClockOffsetRow(c, offsets.For(c), this, isControl: true)));
        Localization.PropertyChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(Hint));
            Start.Refresh();
            Finish.Refresh();
            foreach (var row in Controls)
                row.Refresh();
        };
    }

    public ILocalizationService Localization { get; }

    public string Title => Localization.Get("ClockOffsets.Title");

    public string Hint => Localization.Get("ClockOffsets.Hint");

    public ClockOffsetRow Start { get; }

    public ClockOffsetRow Finish { get; }

    public ObservableCollection<ClockOffsetRow> Controls { get; }

    public bool HasControls => Controls.Count > 0;

    /// <summary>Completes with the offsets typed, or null on cancel.</summary>
    public Task<ClockOffsets?> Completion => _completion.Task;

    public bool IsValid => Start.IsValid && Finish.IsValid && Controls.All(c => c.IsValid);

    internal void RowChanged()
    {
        OnPropertyChanged(nameof(IsValid));
        ConfirmCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(IsValid))]
    private void Confirm()
    {
        ClockOffsets.TryParseText(Start.Text, out var start);
        ClockOffsets.TryParseText(Finish.Text, out var finish);
        var controls = new Dictionary<string, TimeSpan>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in Controls)
        {
            ClockOffsets.TryParseText(row.Text, out var offset);
            controls[row.Code] = offset;
        }
        _completion.TrySetResult(new ClockOffsets(start, finish, controls));
    }

    [RelayCommand]
    private void Cancel() => _completion.TrySetResult(null);
}

/// <summary>One station of the window: its name and the typed offset.</summary>
public sealed partial class ClockOffsetRow : ObservableObject
{
    private readonly ClockOffsetsViewModel _owner;

    public ClockOffsetRow(string code, TimeSpan offset, ClockOffsetsViewModel owner, bool isControl)
    {
        Code = code;
        IsControl = isControl;
        _owner = owner;
        _text = ClockOffsets.FormatText(offset);
    }

    /// <summary>The control's code; blank for the start and the finish.</summary>
    public string Code { get; }

    public bool IsControl { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsValid), nameof(IsInvalid))]
    private string _text;

    public bool IsValid => ClockOffsets.TryParseText(Text, out _);

    public bool IsInvalid => !IsValid;

    public string InvalidText => _owner.Localization.Get("ClockOffsets.Invalid");

    /// <summary>The field's watermark: the format «±г:хв:с».</summary>
    public string Placeholder => _owner.Localization.Get("ClockOffsets.Placeholder");

    /// <summary>The station's name: «КП 45»; the start and the finish are named by their window rows.</summary>
    public string Label => IsControl ? string.Format(_owner.Localization.Get("ClockOffsets.Control"), Code) : string.Empty;

    internal void Refresh()
    {
        OnPropertyChanged(nameof(Label));
        OnPropertyChanged(nameof(InvalidText));
        OnPropertyChanged(nameof(Placeholder));
    }

    partial void OnTextChanged(string value) => _owner.RowChanged();
}
