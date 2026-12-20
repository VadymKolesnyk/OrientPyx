using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Enums;
using OrientPyx.Localization;

namespace OrientPyx.Presentation.ViewModels.Pages;

/// <summary>
/// One editable row in the control-points grid. Wraps a single <see cref="ControlPoint"/>.
/// Edits do not save the row directly — each change invokes the page-supplied
/// <c>requestSave</c> callback, which debounces and persists in the background.
/// </summary>
public sealed partial class ControlPointRowViewModel : ObservableObject
{
    private readonly Guid _id;
    private Guid _eventDayId;
    private int _order;
    private DateTimeOffset _createdAt;
    private readonly Action<ControlPointRowViewModel, string> _requestSave;

    // Paper-map position (mm) + scale captured at import; used to render the read-only "by map"
    // ground-metre columns. Not edited here, so kept as plain fields and round-tripped via ToEntity.
    private double? _mapX;
    private double? _mapY;
    private int? _mapScale;

    private bool _initialized;

    [ObservableProperty]
    private string _code;

    [ObservableProperty]
    private string _latitudeText;

    [ObservableProperty]
    private string _longitudeText;

    [ObservableProperty]
    private ControlPointTypeOption _selectedType;

    [ObservableProperty]
    private string _pointsText;

    /// <summary>
    /// «Проблемний КП»: when checked, the control is dropped from the required/allowed course so a runner
    /// who missed it is not penalised and a scored control no longer counts (the same flag the read-out
    /// page's «Проблемні КП» modal sets). Edited inline via the grid's checkbox column.
    /// </summary>
    [ObservableProperty]
    private bool _isDisabled;

    /// <summary>
    /// «Поправка часу» of the station, typed «±г:хв:с» (blank = none). Not part of the control point: the page writes it to the
    /// day's clock offsets (a start / finish row edits the day's start / finish offset). Set by <see cref="SetClockOffset"/>.
    /// </summary>
    [ObservableProperty]
    private string _clockOffsetText = string.Empty;

    private bool _clockOffsetEdited;

    /// <summary>Shows the station's stored offset without raising a save.</summary>
    public void SetClockOffset(string text)
    {
        var was = _initialized;
        _initialized = false;
        ClockOffsetText = text;
        _clockOffsetEdited = false;
        _initialized = was;
    }

    /// <summary>The typed offset when the user edited it since the last save (and clears the flag); null otherwise.</summary>
    public string? TakeClockOffsetEdit()
    {
        if (!_clockOffsetEdited)
            return null;
        _clockOffsetEdited = false;
        return ClockOffsetText ?? string.Empty;
    }

    public ControlPointRowViewModel(
        ControlPoint point,
        ILocalizationService localization,
        Action<ControlPointRowViewModel, string> requestSave)
    {
        _id = point.Id;
        _eventDayId = point.EventDayId;
        _order = point.Order;
        _createdAt = point.CreatedAt;
        _requestSave = requestSave;
        _mapX = point.MapX;
        _mapY = point.MapY;
        _mapScale = point.MapScale;
        Localization = localization;

        TypeOptions = Enum.GetValues<ControlPointType>()
            .Select(t => new ControlPointTypeOption(t, localization))
            .ToList();

        _code = point.Code;
        _latitudeText = FormatCoord(point.Latitude);
        _longitudeText = FormatCoord(point.Longitude);
        _pointsText = FormatPoints(point.Points);
        _selectedType = TypeOptions.First(o => o.Value == point.Type);
        _isDisabled = point.IsDisabled;

        _initialized = true;
    }

    /// <summary>True while <see cref="Apply"/> copies fresh values onto the row; the page skips its save callbacks then.</summary>
    public bool IsApplying { get; private set; }

    /// <summary>
    /// Copies a freshly-read control point onto this row without triggering a save. Only the cells whose value
    /// changed raise a property change, so a live refresh touches nothing else on screen.
    /// </summary>
    public void Apply(ControlPoint point)
    {
        IsApplying = true;
        _initialized = false;
        try
        {
            _eventDayId = point.EventDayId;
            _order = point.Order;
            _createdAt = point.CreatedAt;
            if (_mapX != point.MapX || _mapY != point.MapY || _mapScale != point.MapScale)
            {
                _mapX = point.MapX;
                _mapY = point.MapY;
                _mapScale = point.MapScale;
                OnPropertyChanged(nameof(MapXText));
                OnPropertyChanged(nameof(MapYText));
            }
            Code = point.Code;
            LatitudeText = FormatCoord(point.Latitude);
            LongitudeText = FormatCoord(point.Longitude);
            PointsText = FormatPoints(point.Points);
            SelectedType = TypeOptions.First(o => o.Value == point.Type);
            IsDisabled = point.IsDisabled;
        }
        finally
        {
            _initialized = true;
            IsApplying = false;
        }
    }

    public ILocalizationService Localization { get; }

    public Guid Id => _id;

    /// <summary>
    /// Read-only ground X in metres for the "by map" coordinate mode: paper millimetres scaled by
    /// the map scale (mm × scale ÷ 1000). Empty when the row has no map position or no scale.
    /// </summary>
    public string MapXText => FormatMapMetres(_mapX);

    /// <summary>Read-only ground Y in metres for the "by map" coordinate mode (see <see cref="MapXText"/>).</summary>
    public string MapYText => FormatMapMetres(_mapY);

    private string FormatMapMetres(double? mm)
    {
        if (mm is null || _mapScale is null or 0)
            return string.Empty;

        var metres = mm.Value * _mapScale.Value / 1000.0;
        return metres.ToString("0.#", CultureInfo.InvariantCulture);
    }

    /// <summary>Type options (value + localized label) shown in the Type ComboBox.</summary>
    public IReadOnlyList<ControlPointTypeOption> TypeOptions { get; } = [];

    public ControlPoint ToEntity() => new()
    {
        Id = _id,
        EventDayId = _eventDayId,
        Order = _order,
        Code = (Code ?? string.Empty).Trim(),
        Latitude = ParseCoord(LatitudeText),
        Longitude = ParseCoord(LongitudeText),
        MapX = _mapX,
        MapY = _mapY,
        MapScale = _mapScale,
        Type = SelectedType.Value,
        Points = ParsePoints(PointsText),
        IsDisabled = IsDisabled,
        CreatedAt = _createdAt
    };

    // Each change names its column's header key: the page labels the undo step with it.
    partial void OnCodeChanged(string value) => QueueSave("ControlPoints.Col.Code");
    partial void OnLatitudeTextChanged(string value) => QueueSave("ControlPoints.Col.Lat");
    partial void OnLongitudeTextChanged(string value) => QueueSave("ControlPoints.Col.Lon");
    partial void OnPointsTextChanged(string value) => QueueSave("ControlPoints.Col.Points");
    partial void OnSelectedTypeChanged(ControlPointTypeOption value) => QueueSave("ControlPoints.Col.Type");
    partial void OnIsDisabledChanged(bool value) => QueueSave("ControlPoints.Col.Disabled");

    partial void OnClockOffsetTextChanged(string value)
    {
        if (!_initialized)
            return;
        _clockOffsetEdited = true;
        QueueSave("ControlPoints.Col.ClockOffset");
    }

    private void QueueSave(string columnKey)
    {
        if (_initialized)
            _requestSave(this, columnKey);
    }

    private static string FormatCoord(double? value)
        => value?.ToString("0.######", CultureInfo.InvariantCulture) ?? string.Empty;

    private static double? ParseCoord(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        // Accept both comma and dot as the decimal separator; store canonically.
        var normalized = text.Trim().Replace(',', '.');
        return double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }

    private static string FormatPoints(int? value)
        => value?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

    private static int? ParsePoints(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        return int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }
}
