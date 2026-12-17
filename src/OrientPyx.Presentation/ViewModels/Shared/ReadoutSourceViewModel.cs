using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OrientPyx.BusinessLogic.Enums;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services.SportIdent;
using OrientPyx.Localization;
using OrientPyx.Presentation.Services;

namespace OrientPyx.Presentation.ViewModels.Shared;

/// <summary>
/// «Джерело зчитки» beside every read-out file picker (the finish, «Чіпи», the chip-scanning dialog): a file another
/// program writes, or the USB SPORTident station on a chosen port, with the station's live status. One instance for
/// the whole app — the choice is this computer's (<see cref="StationReadoutService"/>). Shown only while «Тип
/// відмітки» is SPORTident; another timing system always reads its file.
/// </summary>
public sealed partial class ReadoutSourceViewModel : ViewModelBase
{
    private readonly StationReadoutService _station;
    private readonly ISerialPortCatalog _ports;
    private bool _applying;

    public ReadoutSourceViewModel(ILocalizationService localization, StationReadoutService station, ISerialPortCatalog ports)
    {
        Localization = localization;
        _station = station;
        _ports = ports;
        localization.PropertyChanged += OnLanguageChanged;
        station.StatusChanged += _ => Dispatcher.UIThread.Post(RaiseStatus);
    }

    public ILocalizationService Localization { get; }

    /// <summary>Raised (on the UI thread) when the station mode turns on or off, so pages hide their interval.</summary>
    public event Action? ModeChanged;

    /// <summary>The source choice is offered only for SPORTident.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStationMode), nameof(IsFileMode))]
    private bool _isSportIdent = true;

    /// <summary>The «Станція» radio; «Файл» is its negation.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStationMode), nameof(IsFileMode), nameof(FromFile))]
    private bool _fromStation;

    public bool FromFile
    {
        get => !FromStation;
        set { if (value) FromStation = false; }
    }

    /// <summary>Cards come from the station: the port row shows and the poll interval hides.</summary>
    public bool IsStationMode => IsSportIdent && FromStation;

    /// <summary>The read-out file is written by another program (SPORTident Reader, Sport Time).</summary>
    public bool IsFileMode => !IsStationMode;

    public ObservableCollection<string> Ports { get; } = [];

    [ObservableProperty]
    private string? _selectedPort;

    /// <summary>The chosen port as a short name for status lines: <c>COM3</c>, <c>cu.SLAB_USBtoUART</c>.</summary>
    public string PortShortName => string.IsNullOrWhiteSpace(SelectedPort) ? "—" : System.IO.Path.GetFileName(SelectedPort);

    /// <summary>No port to choose: the station is not plugged in or its driver is missing.</summary>
    public bool HasNoPorts => Ports.Count == 0;

    /// <summary>
    /// No SPORTident station is recognised among the ports, so the list offers every port (the station is unplugged,
    /// or it sits behind a USB-RS232 adapter); a hint under the picker says so.
    /// </summary>
    [ObservableProperty]
    private bool _showsAllPorts;

    /// <summary>The status line under the port picker.</summary>
    public string StatusText => Describe(_station.Status);

    /// <summary>The status is a problem (shown in the danger colour).</summary>
    public bool IsStatusError => _station.Status?.State is SiStationState.PortMissing or SiStationState.PortBusy
        or SiStationState.NoResponse or SiStationState.WrongMode or SiStationState.WrongProtocol
        or SiStationState.Disconnected or SiStationState.CardRemovedEarly or SiStationState.UnsupportedCard
        or SiStationState.CardError;

    /// <summary>The station is connected and waiting (shown in the success colour).</summary>
    public bool IsStatusOk => _station.Status?.State is SiStationState.Ready or SiStationState.Reading;

    /// <summary>Loads the saved choice and the port list; call when a panel showing it appears.</summary>
    public async Task LoadAsync()
    {
        await _station.RefreshAsync();
        _applying = true;
        try
        {
            IsSportIdent = _station.ReadoutType == ReadoutType.SportIdent;
            FromStation = _station.Settings.FromStation;
            FillPorts(_station.Settings.PortName);
        }
        finally
        {
            _applying = false;
        }
        // A station found in place of a port that is gone (or of none yet): keep it, so the link follows.
        if (SelectedPort is not null && SelectedPort != _station.Settings.PortName)
            SaveAsync().Forget();
        RaiseStatus();
        ModeChanged?.Invoke();
    }

    [RelayCommand]
    private void RefreshPorts() => FillPorts(SelectedPort);

    // Only the SPORTident stations plugged in now (told by their USB id); every port when none is recognised. The saved
    // port stays listed (and selected) even when unplugged, so the choice survives — unless a station is plugged in
    // while the saved port is gone (another station, a new COM number): then the station takes its place.
    private void FillPorts(string? keep)
    {
        var all = _ports.GetPortNames();
        var stations = _ports.GetStationPortNames();
        var names = (stations.Count > 0 ? stations : all).ToList();
        if (stations.Count > 0 && (string.IsNullOrWhiteSpace(keep) || !all.Contains(keep, StringComparer.OrdinalIgnoreCase)))
            keep = stations[0];
        if (!string.IsNullOrWhiteSpace(keep))
        {
            var listed = names.FirstOrDefault(n => n.Equals(keep, StringComparison.OrdinalIgnoreCase));
            if (listed is null)
                names.Insert(0, keep);
            else
                keep = listed;
        }

        var wasApplying = _applying;
        _applying = true;
        try
        {
            Ports.Clear();
            foreach (var name in names)
                Ports.Add(name);
            // No station and nothing chosen: no guess among foreign ports (Bluetooth links, modems) — the user picks.
            SelectedPort = !string.IsNullOrWhiteSpace(keep) ? keep : null;
        }
        finally
        {
            _applying = wasApplying;
        }
        ShowsAllPorts = stations.Count == 0 && all.Count > 0;
        OnPropertyChanged(nameof(HasNoPorts));
        if (!_applying && SelectedPort != _station.Settings.PortName)
            SaveAsync().Forget();
    }

    partial void OnFromStationChanged(bool value)
    {
        if (_applying)
            return;
        if (value && Ports.Count == 0)
            FillPorts(SelectedPort);
        SaveAsync().Forget();
        ModeChanged?.Invoke();
    }

    partial void OnSelectedPortChanged(string? value)
    {
        if (!_applying)
            SaveAsync().Forget();
        if (FromStation)
            ModeChanged?.Invoke();
    }

    partial void OnIsSportIdentChanged(bool value) => ModeChanged?.Invoke();

    private Task SaveAsync() =>
        _station.SaveAsync(new StationReadoutSettings(FromStation, SelectedPort ?? string.Empty));

    private void RaiseStatus()
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(IsStatusError));
        OnPropertyChanged(nameof(IsStatusOk));
    }

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e) => RaiseStatus();

    private string Describe(SiStationStatus? status)
    {
        if (status is null)
            return Localization.Get(string.IsNullOrWhiteSpace(SelectedPort) ? "ReadoutSource.Status.NoPort" : "ReadoutSource.Status.Idle");

        var station = status.Station is { } s
            ? string.Format(Localization.Get("ReadoutSource.StationInfo"), s.Model, s.SerialNumber)
            : SelectedPort ?? string.Empty;
        var card = status.Card?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
        var key = "ReadoutSource.Status." + status.State;
        if (status.State == SiStationState.Ready && status.Card is not null)
            key = "ReadoutSource.Status.ReadyLast";
        return string.Format(Localization.Get(key), station, card);
    }
}
