using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Reactive;
using OrientPyx.Presentation.Controls;
using OrientPyx.Presentation.ViewModels.Pages;
using OrientPyx.Presentation.Services;

namespace OrientPyx.Presentation.Views.Pages;

public partial class CompetitionDaysView : UserControl
{
    private CompetitionDaysViewModel? _vm;

    public CompetitionDaysView()
    {
        InitializeComponent();
        SheetEditing.Bind(this, Sheet);
        DataContextChanged += OnDataContextChanged;
        DetachedFromVisualTree += (_, _) => Unsubscribe();

        // Capture the Ctrl modifier before the delete button consumes the press (it marks
        // PointerPressed handled), so Ctrl+Click on Delete can skip the confirmation prompt.
        AddHandler(PointerPressedEvent, OnTunnelPointerPressed, RoutingStrategies.Tunnel);
    }

    private void OnDataContextChanged(object? sender, System.EventArgs e)
    {
        Unsubscribe();
        _vm = DataContext as CompetitionDaysViewModel;
        if (_vm is null)
            return;

        // Column headers are baked into the band model at build time, so a language switch is
        // handled by rebuilding the bands.
        _vm.Localization.PropertyChanged += OnLocalizationChanged;
        _vm.FocusGridRequested += OnFocusGridRequested;
        _vm.RevealRequested += OnRevealRequested;
        BuildBands();
        ApplyPendingReveal();
    }

    private void OnRevealRequested(object? sender, System.EventArgs e) => ApplyPendingReveal();

    // «Перейти» from the day readiness check: the day's row, its «Вид змагань» cell.
    private void ApplyPendingReveal()
    {
        if (_vm is { } vm)
            SheetReveal.Apply(vm, Sheet, id => vm.Days.FirstOrDefault(d => d.Id == id));
    }

    private void OnLocalizationChanged(object? sender, PropertyChangedEventArgs e) => BuildBands();

    // After the delete-confirmation modal closes, return keyboard focus to the table (on its new
    // selected row). Posted so it runs once the overlay has been torn down and the table is live again.
    private void OnFocusGridRequested(object? sender, System.EventArgs e)
        => Avalonia.Threading.Dispatcher.UIThread.Post(() => Sheet.Focus());

    private void BuildBands()
    {
        if (_vm is null)
            return;

        var loc = _vm.Localization;
        Sheet.Bands = new SheetColumnBuilder(loc)
            // Day number: read-only, sorts by number. Styled stronger than a plain read-only cell.
            .Custom("CompetitionDays.Col.Day", BuildNumberCell, width: 80,
                    sortPath: nameof(DayRowViewModel.Number))
            // Each row IS a day, so the lock is per row (lockedDayPath) rather than table-wide: a closed
            // day's date/venue/discipline rest read-only while its neighbours stay editable. Changing a
            // finished day's discipline would recompute its results, which is exactly what the lock guards.
            .Date("CompetitionDays.Col.Date", nameof(DayRowViewModel.Date), width: 115,
                  lockedDayPath: nameof(DayRowViewModel.LockedDayNumber))
            .Text("CompetitionDays.Col.Venue", nameof(DayRowViewModel.Venue),
                  editPath: nameof(DayRowViewModel.Venue), width: 160,
                  placeholderPath: nameof(DayRowViewModel.VenuePlaceholder),
                  lockedDayPath: nameof(DayRowViewModel.LockedDayNumber))
            .Combo("CompetitionDays.Col.Discipline",
                   nameof(DayRowViewModel.DisciplineOptions),
                   nameof(DayRowViewModel.SelectedDiscipline),
                   nameof(DisciplineTypeOption.Label),
                   width: 200,
                   sortPath: $"{nameof(DayRowViewModel.SelectedDiscipline)}.Value",
                   lockedDayPath: nameof(DayRowViewModel.LockedDayNumber))
            // Closed-for-editing lock. The days grid is the only place every day is visible at once, so
            // this is where the whole competition's state can be seen and set; the same lock also sits
            // next to the day selector on each per-day page.
            .Custom("DayLock.Col.Locked", BuildLockCell, width: 70)
            // Actions: Change-number / Delete (an edited cell saves itself — no Save button). A custom cell so the
            // ChangeNumber button can bind to the VM's command with the row as parameter.
            .Custom("CompetitionDays.Col.Actions", BuildActionsCell, width: RowButtons.ColumnWidth(2))
            .Bands;
    }

    private Control BuildNumberCell()
    {
        return new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0),
            FontWeight = FontWeight.Medium,
            Foreground = (IBrush?)Application.Current!.FindResource("TextPrimary"),
            [!TextBlock.TextProperty] = new Binding(nameof(DayRowViewModel.NumberLabel))
        };
    }

    // A single toggle button showing the day's lock state: the whole button turns red (Button.locked)
    // with a closed padlock when the day is closed, a muted open one when it isn't. The VM confirms
    // before opening a closed day.
    private Control BuildLockCell()
    {
        var button = RowButtons.Icon(null);
        var icon = (Icon)button.Content!;
        icon.Bind(Icon.KindProperty, new Binding(nameof(DayRowViewModel.IsLocked))
        {
            Converter = new FuncValueConverter<bool, string>(locked => locked ? "Lock" : "LockOpen")
        });
        icon.Bind(Icon.ForegroundProperty, new Binding(nameof(DayRowViewModel.IsLocked))
        {
            Converter = new FuncValueConverter<bool, IBrush?>(locked => locked
                ? (IBrush?)Application.Current!.FindResource("DangerBrush")
                : (IBrush?)Application.Current!.FindResource("TextMuted"))
        });

        button.Command = _vm!.ToggleDayLockCommand;
        button.Bind(Button.CommandParameterProperty, new Binding());
        button.Bind(ToolTip.TipProperty, new Binding(nameof(DayRowViewModel.IsLocked))
        {
            Converter = new FuncValueConverter<bool, string>(locked => _vm.Localization.Get(
                locked ? "DayLock.Unlock.Tooltip" : "DayLock.Lock.Tooltip"))
        });

        // Classes take no binding and the cell is recycled across rows, so the "locked" class is
        // re-applied whenever the bound row — or its lock state — changes.
        void Sync() => button.Classes.Set(
            "locked", (button.DataContext as DayRowViewModel)?.IsLocked == true);

        PropertyChangedEventHandler onRowChanged = (_, e) =>
        {
            if (e.PropertyName is null or nameof(DayRowViewModel.IsLocked))
                Sync();
        };

        INotifyPropertyChanged? watched = null;
        button.GetObservable(StyledElement.DataContextProperty).Subscribe(
            new AnonymousObserver<object?>(_ =>
            {
                if (watched is not null)
                    watched.PropertyChanged -= onRowChanged;
                watched = button.DataContext as INotifyPropertyChanged;
                if (watched is not null)
                    watched.PropertyChanged += onRowChanged;
                Sync();
            }));

        return button;
    }

    private Control BuildActionsCell()
    {
        var changeNumber = RowButtons.Icon("Hash", _vm!.Localization.Get("CompetitionDays.ChangeNumber.Hint"));
        changeNumber.Command = _vm.ChangeDayNumberCommand;
        changeNumber.Bind(Button.CommandParameterProperty, new Binding());
        changeNumber.Bind(IsEnabledProperty, new Binding(nameof(DayRowViewModel.CanEdit)));

        // Click confirms before deleting; Ctrl+Click deletes immediately. Off for the active day and
        // for a closed one.
        var delete = RowButtons.Icon("Trash", _vm.Localization.Get("CompetitionDays.Delete"), danger: true);
        delete.Bind(IsEnabledProperty, new Binding(nameof(DayRowViewModel.CanDelete)));
        delete.Click += (_, _) =>
        {
            if (delete.DataContext is DayRowViewModel row)
                DeleteRow(row, _deleteCtrlDown);
            _deleteCtrlDown = false;
        };

        return RowButtons.Cell(changeNumber, delete);
    }

    private void OnDeleteRequested(object? sender, SheetDeleteEventArgs e)
    {
        if (_vm is null || e.Row is not DayRowViewModel row)
            return;
        DeleteRow(row, e.SkipConfirm);
    }

    // The per-row delete button. Button.Click doesn't carry key modifiers, and the button marks its
    // own PointerPressed handled — so we capture the Ctrl state in the tunnel phase. A plain click
    // confirms first; Ctrl+Click deletes immediately.
    private bool _deleteCtrlDown;

    private void OnTunnelPointerPressed(object? sender, PointerPressedEventArgs e)
        => _deleteCtrlDown = PlatformKeys.IsCommandClick(e.KeyModifiers);

    // A cell of a closed day refused to enter edit — say why (see GroupsView.OnLockedEditAttempted).
    private void OnLockedEditAttempted(object? sender, SheetLockedEditEventArgs e)
    {
        if (_vm is not null)
            _ = _vm.ExplainDayLockAsync(e.DayNumber, e.Merged);
    }

    private void DeleteRow(DayRowViewModel row, bool skipConfirm)
    {
        // The keyboard Delete reaches here too, and the table has no lock of its own on this page
        // (its rows are the days), so the row's own state is what decides.
        if (row.IsLocked)
        {
            _ = _vm!.ExplainDayLockAsync(row.Number);
            return;
        }

        if (skipConfirm)
            _ = _vm!.DeleteDayNoConfirmAsync(row);
        else
            _ = _vm!.DeleteDayCommand.ExecuteAsync(row);
    }

    private void Unsubscribe()
    {
        if (_vm is not null)
        {
            _vm.Localization.PropertyChanged -= OnLocalizationChanged;
            _vm.FocusGridRequested -= OnFocusGridRequested;
            _vm.RevealRequested -= OnRevealRequested;
        }
        _vm = null;
    }
}
