using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.DataAccess.Persistence;

namespace OrientPyx.Presentation.Services;

/// <summary>
/// Default <see cref="IUiPreferencesService"/>: persists app-wide UI preferences to
/// <c>preferences.json</c> in the data folder. Loaded once on construction; each setter writes the whole
/// file back (the file is tiny). Tolerant of a missing/corrupt file and never throws to the caller.
/// </summary>
public sealed class UiPreferencesService : IUiPreferencesService
{
    private const string FileName = "preferences.json";

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _path;
    private PreferencesData _data;

    public UiPreferencesService()
    {
        _path = Path.Combine(AppDatabasePaths.DefaultDataPath, FileName);
        _data = Read(_path);
    }

    public SplitsDock SplitsDock
    {
        get => _data.SplitsDock;
        set
        {
            if (_data.SplitsDock == value)
                return;
            _data.SplitsDock = value;
            Write();
        }
    }

    public double SplitsSize
    {
        get => _data.SplitsSize;
        set
        {
            // Round so a sub-pixel resize delta doesn't churn the file on every drag tick.
            var rounded = Math.Round(value);
            if (Math.Abs(_data.SplitsSize - rounded) < 1)
                return;
            _data.SplitsSize = rounded;
            Write();
        }
    }

    public double SplitsPrescribedWidth
    {
        get => _data.SplitsPrescribedWidth;
        set
        {
            // Round so a sub-pixel resize delta doesn't churn the file on every drag tick.
            var rounded = Math.Round(value);
            if (Math.Abs(_data.SplitsPrescribedWidth - rounded) < 1)
                return;
            _data.SplitsPrescribedWidth = rounded;
            Write();
        }
    }

    public bool CollectChipToast
    {
        get => _data.CollectChipToast;
        set
        {
            if (_data.CollectChipToast == value)
                return;
            _data.CollectChipToast = value;
            Write();
        }
    }

    public bool CollectChipSound
    {
        get => _data.CollectChipSound;
        set => Set(_data.CollectChipSound, value, v => _data.CollectChipSound = v);
    }

    public bool UnknownChipSound
    {
        get => _data.UnknownChipSound;
        set => Set(_data.UnknownChipSound, value, v => _data.UnknownChipSound = v);
    }

    public bool CollectChipSystemNotification
    {
        get => _data.CollectChipSystemNotification;
        set => Set(_data.CollectChipSystemNotification, value, v => _data.CollectChipSystemNotification = v);
    }

    public bool UnknownChipSystemNotification
    {
        get => _data.UnknownChipSystemNotification;
        set => Set(_data.UnknownChipSystemNotification, value, v => _data.UnknownChipSystemNotification = v);
    }

    public bool MissingStartSound
    {
        get => _data.MissingStartSound;
        set => Set(_data.MissingStartSound, value, v => _data.MissingStartSound = v);
    }

    public bool MissingStartSystemNotification
    {
        get => _data.MissingStartSystemNotification;
        set => Set(_data.MissingStartSystemNotification, value, v => _data.MissingStartSystemNotification = v);
    }

    public bool FlashWhenInactive
    {
        get => _data.FlashWhenInactive;
        set => Set(_data.FlashWhenInactive, value, v => _data.FlashWhenInactive = v);
    }

    public StartDrawWay StartDrawWay
    {
        get => _data.StartDrawWay;
        set => Set(_data.StartDrawWay, value, v => _data.StartDrawWay = v);
    }

    public StartNeighbourField StartAnalysisField
    {
        get => _data.StartAnalysisField;
        set => Set(_data.StartAnalysisField, value, v => _data.StartAnalysisField = v);
    }

    public string? SkippedUpdateVersion
    {
        get => _data.SkippedUpdateVersion;
        set
        {
            if (_data.SkippedUpdateVersion == value)
                return;
            _data.SkippedUpdateVersion = value;
            Write();
        }
    }

    private void Set<T>(T current, T value, Action<T> assign) where T : struct
    {
        if (EqualityComparer<T>.Default.Equals(current, value))
            return;
        assign(value);
        Write();
    }

    private void Write()
    {
        try
        {
            Directory.CreateDirectory(AppDatabasePaths.DefaultDataPath);
            File.WriteAllText(_path, JsonSerializer.Serialize(_data, Options));
        }
        catch
        {
            // A UI preference is convenience state — never crash the UI over a failed write.
        }
    }

    private static PreferencesData Read(string path)
    {
        try
        {
            if (!File.Exists(path))
                return Fresh();
            var json = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(json))
                return Fresh();
            var data = JsonSerializer.Deserialize<PreferencesData>(json, Options) ?? new PreferencesData();
            // The former default written along with another preference is nobody's choice: it follows the new one. A panel
            // moved or resized by the user stays.
            if (!data.SplitsRightByDefault && data.SplitsDock == SplitsDock.Bottom && Math.Abs(data.SplitsSize - SplitsDefaults.Height) < 1)
            {
                data.SplitsDock = SplitsDock.Right;
                data.SplitsSize = SplitsDefaults.Width;
            }
            data.SplitsRightByDefault = true;
            return data;
        }
        catch
        {
            return Fresh();
        }
    }

    private static PreferencesData Fresh() => new() { SplitsRightByDefault = true };

    // The on-disk shape. New preferences are added as properties with a sensible default so an older
    // file (missing the key) still loads.
    private sealed class PreferencesData
    {
        public SplitsDock SplitsDock { get; set; } = SplitsDock.Right;
        public double SplitsSize { get; set; } = SplitsDefaults.Width;

        /// <summary>False in a file written while the splits panel opened below the table by default.</summary>
        public bool SplitsRightByDefault { get; set; }
        public double SplitsPrescribedWidth { get; set; } = SplitsDefaults.PrescribedWidth;
        public bool CollectChipToast { get; set; } = true;
        public bool CollectChipSound { get; set; } = true;
        public bool UnknownChipSound { get; set; } = true;
        public bool CollectChipSystemNotification { get; set; } = true;
        public bool UnknownChipSystemNotification { get; set; } = true;
        public bool MissingStartSound { get; set; } = true;
        public bool MissingStartSystemNotification { get; set; } = true;
        public bool FlashWhenInactive { get; set; } = true;
        public StartDrawWay StartDrawWay { get; set; }
        public StartNeighbourField StartAnalysisField { get; set; }
        public string? SkippedUpdateVersion { get; set; }
    }
}
