using System.ComponentModel;
using OrientPyx.BusinessLogic.Interfaces;

namespace OrientPyx.Presentation.Services;

public sealed class UiScaleService : IUiScaleService
{
    private readonly IAppSettingsService _settings;
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private double _scale = 1.0;

    public UiScaleService(IAppSettingsService settings)
    {
        _settings = settings;
        _scale = settings.DefaultFontScale;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public double Scale
    {
        get => _scale;
        private set
        {
            if (Math.Abs(_scale - value) < 0.0001)
                return;

            _scale = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Scale)));
        }
    }

    // Fixed design type ramp. The whole UI is scaled by the root LayoutTransform, so these
    // stay constant — multiplying them by Scale here would double-scale text.
    public double ScaledFontSize => 14.0;
    public double TitleFontSize => 20.0;
    public double SectionFontSize => 16.0;
    public double BrandFontSize => 22.0;
    public double SmallFontSize => 13.0;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        Scale = await _settings.GetFontScaleAsync(cancellationToken);
    }

    public async Task SetScaleAsync(double scale, CancellationToken cancellationToken = default)
    {
        Scale = scale;
        // A slider sends a burst of values: one write at a time — two first writes into an app.db without its settings
        // row would both insert it (UNIQUE constraint failed: Settings.Id) — each with the latest value.
        await _saveGate.WaitAsync(cancellationToken);
        try
        {
            await _settings.SaveFontScaleAsync(Scale, cancellationToken);
        }
        finally
        {
            _saveGate.Release();
        }
    }
}
