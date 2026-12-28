using System.ComponentModel;
using System.IO;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using OrientPyx.Presentation.Controls;
using OrientPyx.Presentation.Services.Undo;
using OrientPyx.Presentation.ViewModels.Pages;
using OrientPyx.Presentation.Services;

namespace OrientPyx.Presentation.Views.Pages;

public partial class GroupsView : UserControl
{
    // The «Порядок / список КП» cell naming a code that is no control point of the day (same red as a duplicate chip).
    private static readonly Avalonia.Media.ISolidColorBrush UnknownCodeBrush =
        new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.FromArgb(0x55, 0xDC, 0x26, 0x26));

    // Amber over a «Рівень розрядів» the law does not provide for (a group younger than 12) — a hint, not an error.
    private static readonly Avalonia.Media.ISolidColorBrush RankHintBrush =
        new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.FromArgb(0x55, 0xF5, 0x9E, 0x0B));

    private GroupsViewModel? _vm;

    public GroupsView()
    {
        InitializeComponent();
        SheetEditing.Bind(this, Sheet, ScatterSheet);
        // On a low window the page scrolls instead of the editor (as tall as the user made it) squeezing the table out.
        EditorGrid.RowDefinitions[2].PropertyChanged += (_, e) =>
        {
            if (e.Property == RowDefinition.HeightProperty)
                FitEditorGrid();
        };
        FitEditorGrid();
        DataContextChanged += OnDataContextChanged;
        DetachedFromVisualTree += (_, _) =>
        {
            EndCourseOrderSession();
            Unsubscribe();
        };

        // Capture the Ctrl modifier before the delete button consumes the press (it marks
        // PointerPressed handled), so Ctrl+Click on Delete can skip the confirmation prompt.
        AddHandler(PointerPressedEvent, OnTunnelPointerPressed, RoutingStrategies.Tunnel);
    }

    private void OnDataContextChanged(object? sender, System.EventArgs e)
    {
        Unsubscribe();
        _vm = DataContext as GroupsViewModel;
        if (_vm is null)
            return;

        // Column headers and which columns appear are baked into the band model, so a language
        // switch or a change to the day's disciplines is handled by rebuilding the bands.
        _vm.Localization.PropertyChanged += OnLocalizationChanged;
        _vm.ColumnsChanged += OnColumnsChanged;
        _vm.FocusGridRequested += OnFocusGridRequested;
        _vm.PropertyChanged += OnViewModelPropertyChanged;
        _vm.RevealRequested += OnRevealRequested;
        BuildBands();
        FitEditorHeight();
        ApplyPendingReveal();
    }

    private void OnRevealRequested(object? sender, System.EventArgs e) => ApplyPendingReveal();

    // «Перейти» from the day readiness check: the group's row, its course (or type) cell.
    private void ApplyPendingReveal()
    {
        if (_vm is { } vm)
            SheetReveal.Apply(vm, Sheet, id => vm.Groups.FirstOrDefault(g => g.Id == id));
    }

    // The variants table shows the «Етап» column only for «своя на кожен етап».
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(GroupsViewModel.IsLegColumnVisible))
            BuildScatterBands();
        if (e.PropertyName is nameof(GroupsViewModel.IsRelayCoursesEditor) or nameof(GroupsViewModel.IsRelayEditorVisible)
            or nameof(GroupsViewModel.IsScatterEditorVisible) or nameof(GroupsViewModel.IsPatternPreviewVisible))
            FitEditorHeight();
    }

    // The editor's height until the user drags it: two lines of a course; a pattern with its check, a variants table or the
    // relay settings; the relay settings plus the courses table under them.
    private const double CourseEditorHeight = 104;
    private const double DetailedEditorHeight = 160;
    private const double RelayCoursesEditorHeight = 360;
    private bool _editorDragged;

    private void FitEditorGrid()
    {
        const double splitter = 18;
        var rows = EditorGrid.RowDefinitions;
        if (rows[2].Height.IsAbsolute)
            EditorGrid.MinHeight = rows[0].MinHeight + splitter + Math.Max(rows[2].MinHeight, rows[2].Height.Value);
    }

    // As tall as the selected group needs. A height the user dragged is only grown, for a relay group's courses table.
    private void FitEditorHeight()
    {
        if (_vm is null)
            return;
        var height = _vm.IsRelayCoursesEditor ? RelayCoursesEditorHeight
            : _vm.IsRelayEditorVisible || _vm.IsScatterEditorVisible || _vm.IsPatternPreviewVisible ? DetailedEditorHeight
            : CourseEditorHeight;
        var row = EditorGrid.RowDefinitions[2];
        if (!_editorDragged || (_vm.IsRelayCoursesEditor && row.Height.IsAbsolute && row.Height.Value < height))
            row.Height = new GridLength(height);
    }

    private void OnEditorSplitterDragCompleted(object? sender, VectorEventArgs e) => _editorDragged = true;

    private void OnLocalizationChanged(object? sender, PropertyChangedEventArgs e) => BuildBands();

    private void OnColumnsChanged(object? sender, System.EventArgs e) => BuildBands();

    // After the delete-confirmation modal closes, return keyboard focus to the table (on its new
    // selected row). Posted so it runs once the overlay has been torn down and the table is live again.
    private void OnFocusGridRequested(object? sender, System.EventArgs e)
        => Avalonia.Threading.Dispatcher.UIThread.Post(() => Sheet.Focus());

    // Builds the table's columns. The required-count and penalty columns appear only when some group
    // on the day uses that scoring format; the rest are always shown.
    private void BuildBands()
    {
        if (_vm is null)
            return;

        var loc = _vm.Localization;
        var builder = new SheetColumnBuilder(loc)
            .Text("Groups.Col.Name", nameof(GroupDayRowViewModel.Name),
                  editPath: nameof(GroupDayRowViewModel.Name), minWidth: 140)
            // Course order (set course) / list of allowed control points (score formats). Dimmed and
            // disabled where the single order is unused: a group with several courses (scatter variants, relay
            // leg courses) reads «(різні)» here and edits them in the bottom table instead.
            .Text("Groups.Col.CourseOrder", nameof(GroupDayRowViewModel.CourseOrderDisplay),
                  editPath: nameof(GroupDayRowViewModel.CourseOrder), minWidth: 160,
                  placeholder: "S1 31 32 33 F",
                  enabledPath: nameof(GroupDayRowViewModel.CanEditCourseOrderInline),
                  opacityPath: nameof(GroupDayRowViewModel.CanEditCourseOrderInline))
            // Red when the course names a code that is no control point of the day (S1/F without start/finish КП):
            // judging would give the whole group MP.
            .CellTint(nameof(GroupDayRowViewModel.HasUnknownCodes), UnknownCodeBrush, nameof(GroupDayRowViewModel.UnknownCodesTooltip))
            // Control count: auto-computed from the course/control list, read-only.
            .Text("Groups.Col.ControlCount", nameof(GroupDayRowViewModel.ControlCountText), minWidth: 90)
            // Participant count: how many participants are in this group on the day, read-only.
            .Text("Groups.Col.ParticipantCount", nameof(GroupDayRowViewModel.ParticipantCountText), minWidth: 90);

        // Relay legs (when some group of the day runs a relay): the same value as «Кількість етапів» in the relay
        // settings under the grid, editable here for every relay group at once; red when it holds no usable count.
        if (_vm.ShowLegCountColumn)
            builder.Text("Groups.Col.LegCount", nameof(GroupDayRowViewModel.LegCountDisplay),
                         editPath: nameof(GroupDayRowViewModel.LegCountText), minWidth: 80,
                         mask: SheetColumnBuilder.NumericMask.Integer,
                         enabledPath: nameof(GroupDayRowViewModel.IsRelay),
                         opacityPath: nameof(GroupDayRowViewModel.IsRelay),
                         commitOnLostFocus: true)
                .CellTint(nameof(GroupDayRowViewModel.LegCountInvalid), UnknownCodeBrush);

        // Required minimum control count (score by count).
        if (_vm.ShowRequiredCountColumn)
            builder.Text("Groups.Col.RequiredCount", nameof(GroupDayRowViewModel.RequiredCountText),
                         editPath: nameof(GroupDayRowViewModel.RequiredCountText), minWidth: 90,
                         mask: SheetColumnBuilder.NumericMask.Integer,
                         enabledPath: nameof(GroupDayRowViewModel.UsesRequiredCount),
                         opacityPath: nameof(GroupDayRowViewModel.UsesRequiredCount));

        // Penalty per minute late (score by time).
        if (_vm.ShowPenaltyColumn)
            builder.Text("Groups.Col.Penalty", nameof(GroupDayRowViewModel.PenaltyText),
                         editPath: nameof(GroupDayRowViewModel.PenaltyText), minWidth: 100,
                         mask: SheetColumnBuilder.NumericMask.Decimal,
                         enabledPath: nameof(GroupDayRowViewModel.UsesPenalty),
                         opacityPath: nameof(GroupDayRowViewModel.UsesPenalty));

        // Time limit (контрольний час) — applies to every discipline.
        builder.Text("Groups.Col.TimeLimit", nameof(GroupDayRowViewModel.TimeLimitText),
                     editPath: nameof(GroupDayRowViewModel.TimeLimitText), minWidth: 100,
                     placeholder: "гг:хх:сс", mask: SheetColumnBuilder.NumericMask.Time);

        // «Віднятий час на перегонах» (read-only; set on «Зчитка на фініші → Дистанція ▾»), when some group has them.
        if (_vm.ShowNeutralLegsColumn)
            builder.Text("Groups.Col.NeutralLegs", nameof(GroupDayRowViewModel.NeutralLegsText), minWidth: 120,
                         placeholder: null);

        // «Макс. запізнення» (rogaine, score-by-time): how long after the time limit a finish still counts; later = OVT.
        if (_vm.ShowMaxLateColumn)
            builder.Text("Groups.Col.MaxLate", nameof(GroupDayRowViewModel.MaxLateText),
                         editPath: nameof(GroupDayRowViewModel.MaxLateText), minWidth: 110,
                         placeholder: "гг:хх:сс", mask: SheetColumnBuilder.NumericMask.Time,
                         enabledPath: nameof(GroupDayRowViewModel.UsesMaxLate),
                         opacityPath: nameof(GroupDayRowViewModel.UsesMaxLate));

        // «Інтервал відмітки» (rogaine): how far apart the team's members may punch a control; 0 = not checked.
        if (_vm.ShowPunchIntervalColumn)
            builder.Text("Groups.Col.PunchInterval", nameof(GroupDayRowViewModel.PunchIntervalText),
                         editPath: nameof(GroupDayRowViewModel.PunchIntervalText), minWidth: 110,
                         placeholder: "гг:хх:сс", mask: SheetColumnBuilder.NumericMask.Time,
                         enabledPath: nameof(GroupDayRowViewModel.UsesPunchInterval),
                         opacityPath: nameof(GroupDayRowViewModel.UsesPunchInterval));

        builder
            .Text("Groups.Col.Distance", nameof(GroupDayRowViewModel.DistanceText),
                  editPath: nameof(GroupDayRowViewModel.DistanceText), minWidth: 110,
                  mask: SheetColumnBuilder.NumericMask.Decimal)
            .Text("Groups.Col.Climb", nameof(GroupDayRowViewModel.ClimbText),
                  editPath: nameof(GroupDayRowViewModel.ClimbText), minWidth: 80,
                  mask: SheetColumnBuilder.NumericMask.Integer)
            .Combo("Groups.Col.Discipline",
                   nameof(GroupDayRowViewModel.DisciplineOptions),
                   nameof(GroupDayRowViewModel.SelectedDiscipline),
                   nameof(DisciplineOverrideOption.Label),
                   minWidth: 170,
                   sortPath: $"{nameof(GroupDayRowViewModel.SelectedDiscipline)}.Value")
            // Per-group course-setter (начальник дистанції) override; a blank cell shows the competition
            // default (greyed) as its placeholder, in both the resting label and the editor's watermark.
            .Text("Groups.Col.CourseSetter", nameof(GroupDayRowViewModel.CourseSetter),
                  editPath: nameof(GroupDayRowViewModel.CourseSetter), minWidth: 150,
                  placeholderPath: nameof(GroupDayRowViewModel.CourseSetterPlaceholder))
            .Text("Groups.Col.CourseSetterCategory", nameof(GroupDayRowViewModel.CourseSetterCategory),
                  editPath: nameof(GroupDayRowViewModel.CourseSetterCategory), minWidth: 90,
                  placeholderPath: nameof(GroupDayRowViewModel.EffectiveCourseSetterCategoryPlaceholder))
            // Per-group points-rule override; the "(default: …)" sentinel inherits the competition default.
            .Combo("Groups.Col.PointsRule",
                   nameof(GroupDayRowViewModel.PointsRuleOptions),
                   nameof(GroupDayRowViewModel.SelectedPointsRule),
                   nameof(PointsRuleOption.Label),
                   minWidth: 170)
            // Which sports-rank level this group awards (Додаток 90), and how many «Майстер спорту» to award.
            .Combo("Groups.Col.RankLevel",
                   nameof(GroupDayRowViewModel.RankLevelOptions),
                   nameof(GroupDayRowViewModel.SelectedRankLevel),
                   nameof(RankLevelOption.Label),
                   minWidth: 150,
                   sortPath: $"{nameof(GroupDayRowViewModel.SelectedRankLevel)}.Value")
            .CellTint(nameof(GroupDayRowViewModel.RankLevelTooYoung), RankHintBrush,
                      nameof(GroupDayRowViewModel.RankLevelTooYoungTooltip))
            .Text("Groups.Col.MasterCount", nameof(GroupDayRowViewModel.MasterCountText),
                  editPath: nameof(GroupDayRowViewModel.MasterCountText), minWidth: 90,
                  mask: SheetColumnBuilder.NumericMask.Integer)
            // Age window (group-level, editable here): earliest ("не старше") and latest ("не молодше")
            // allowed birth year, both inclusive. A blank cell means that bound is unset.
            .Text("Groups.Col.MinBirthYear", nameof(GroupDayRowViewModel.MinBirthYearText),
                  editPath: nameof(GroupDayRowViewModel.MinBirthYearText), minWidth: 110,
                  mask: SheetColumnBuilder.NumericMask.Integer)
            .Text("Groups.Col.MaxBirthYear", nameof(GroupDayRowViewModel.MaxBirthYearText),
                  editPath: nameof(GroupDayRowViewModel.MaxBirthYearText), minWidth: 110,
                  mask: SheetColumnBuilder.NumericMask.Integer);
        // «Мін. сума віку» of a veterans' relay («Ж135»): on a day with a relay, editable for its relay groups.
        if (_vm.ShowLegCountColumn)
            builder.Text("Groups.Col.MinAgeSum", nameof(GroupDayRowViewModel.MinAgeSumText),
                         editPath: nameof(GroupDayRowViewModel.MinAgeSumText), minWidth: 110,
                         mask: SheetColumnBuilder.NumericMask.Integer,
                         enabledPath: nameof(GroupDayRowViewModel.IsRelay),
                         opacityPath: nameof(GroupDayRowViewModel.IsRelay));
        builder.DeleteAction(OnDeleteButton, "Groups.Delete");

        Sheet.Bands = builder.Bands;

        BuildScatterBands();
    }

    // Builds the bottom courses table's columns (scatter variants / relay courses): an editable Код and Дистанція —
    // with «Етап» between them for «своя на кожен етап» — the check, and the trailing delete column. Rebuilt alongside
    // the main grid on a language change and when the «Етап» column comes or goes.
    private void BuildScatterBands()
    {
        if (_vm is null)
            return;

        var builder = new SheetColumnBuilder(_vm.Localization)
            .Text("Groups.Scatter.Col.Code", nameof(CourseVariantRowViewModel.Code),
                  editPath: nameof(CourseVariantRowViewModel.Code), width: 120,
                  placeholder: "A");
        if (_vm.IsLegColumnVisible)
            builder
                .Text("Groups.Relay.Legs.Col.Leg", nameof(CourseVariantRowViewModel.LegText),
                      editPath: nameof(CourseVariantRowViewModel.LegText), width: 90,
                      mask: SheetColumnBuilder.NumericMask.Integer)
                // A course with no leg, or on a leg the relay does not have: it is never run.
                .CellTint(nameof(CourseVariantRowViewModel.HasLegProblem), UnknownCodeBrush,
                          nameof(CourseVariantRowViewModel.LegProblem));
        ScatterSheet.Bands = builder
            .Text("Groups.Scatter.Col.Order", nameof(CourseVariantRowViewModel.CourseOrder),
                  editPath: nameof(CourseVariantRowViewModel.CourseOrder), minWidth: 240,
                  placeholder: "S1 31 32 33 F")
            // Р-40: a variant is an order or a «mixed» pattern — the check flags a structural error.
            .Text("Groups.Scatter.Col.Check", nameof(CourseVariantRowViewModel.Check), minWidth: 120,
                  placeholder: string.Empty)
            .DeleteAction(OnScatterDeleteButton, "Groups.Scatter.Remove")
            .Bands;
    }

    private void OnDeleteRequested(object? sender, SheetDeleteEventArgs e)
    {
        if (_vm is null || e.Row is not GroupDayRowViewModel row)
            return;
        DeleteRow(row, e.SkipConfirm);
    }

    // Scatter variants table: keyboard Delete removes the selected variant row (no confirm — the whole
    // set autosaves, so a mistaken delete is trivially undone by re-adding).
    private void OnScatterDeleteRequested(object? sender, SheetDeleteEventArgs e)
    {
        if (_vm is null || e.Row is not CourseVariantRowViewModel row)
            return;
        _vm.RemoveScatterVariantCommand.Execute(row);
    }

    // Scatter variants table: the per-row delete button.
    private void OnScatterDeleteButton(object row)
    {
        if (_vm is null || row is not CourseVariantRowViewModel variant)
            return;
        _vm.RemoveScatterVariantCommand.Execute(variant);
    }

    // The per-row delete button. Button.Click doesn't carry key modifiers, and the button marks its
    // own PointerPressed handled — so we capture the Ctrl state in the tunnel phase. A plain click
    // confirms first; Ctrl+Click deletes immediately.
    private bool _deleteCtrlDown;

    private void OnTunnelPointerPressed(object? sender, PointerPressedEventArgs e)
        => _deleteCtrlDown = PlatformKeys.IsCommandClick(e.KeyModifiers);

    private void OnDeleteButton(object row)
    {
        if (_vm is null || row is not GroupDayRowViewModel group)
            return;
        var skipConfirm = _deleteCtrlDown;
        _deleteCtrlDown = false;
        DeleteRow(group, skipConfirm);
    }

    private void DeleteRow(GroupDayRowViewModel row, bool skipConfirm)
    {
        if (skipConfirm)
            _ = _vm!.DeleteGroupNoConfirmAsync(row);
        else
            _ = _vm!.DeleteGroupCommand.ExecuteAsync(row);
    }

    // File picking is a view concern (it needs the window's StorageProvider), so it lives here rather
    // than in the view model. We read the chosen file's text and hand it to the VM, which owns
    // parsing, the options modal, and the import itself. Mirrors ControlPointsView.OnImportClick.
    // «Експорт дистанцій (IOF XML)»: the VM builds the day's CourseData, this runs the save dialog (it needs the window's
    // StorageProvider) and writes it; a toast offers to show the file in its folder.
    // «Дії ▾» items.
    private void OnPullAllGroupsClick(object? sender, RoutedEventArgs e)
    {
        CloseContainingFlyout(sender);
        _vm?.PullAllGroupsCommand.Execute(null);
    }

    private void OnReorderGroupsClick(object? sender, RoutedEventArgs e)
    {
        CloseContainingFlyout(sender);
        _vm?.ReorderGroupsCommand.Execute(null);
    }

    private void OnRecalculateAgeClick(object? sender, RoutedEventArgs e)
    {
        CloseContainingFlyout(sender);
        _vm?.RecalculateAgeWindowsCommand.Execute(null);
    }

    private static void CloseContainingFlyout(object? sender)
    {
        if (sender is Avalonia.Visual visual
            && TopLevel.GetTopLevel(visual) is Avalonia.Controls.Primitives.PopupRoot { Parent: Avalonia.Controls.Primitives.Popup popup })
            popup.IsOpen = false;
    }

    private async void OnExportCoursesClick(object? sender, RoutedEventArgs e)
    {
        CloseContainingFlyout(sender);
        if (_vm is null || TopLevel.GetTopLevel(this) is not { } topLevel)
            return;

        var result = await _vm.ExportCourseDataAsync();
        if (result is null)
            return;

        var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = _vm.Localization.Get("Groups.ExportCourses"),
            SuggestedFileName = result.SuggestedFileName,
            DefaultExtension = "xml",
            FileTypeChoices =
            [
                new FilePickerFileType("IOF XML")
                {
                    Patterns = ["*.xml"],
                    MimeTypes = ["application/xml"]
                }
            ]
        });
        if (file is null)
            return;

        var saved = await _vm.FileSaver.SaveAsync(file, result.Bytes);
        if (saved is null)
            return;
        _vm.Toasts.Show(
            _vm.Localization.Get("IofExport.Saved.Title"),
            string.Format(_vm.Localization.Get("IofExport.Saved.Message"), Path.GetFileName(saved)),
            onClick: () => FileReveal.TryReveal(saved));
    }

    private async void OnImportClick(object? sender, RoutedEventArgs e)
    {
        if (_vm is null || !await _vm.EnsureDayEditableForActionAsync())
            return;

        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null)
            return;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = _vm.Localization.Get("Import.PickerTitle"),
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("IOF XML")
                {
                    Patterns = ["*.xml"],
                    MimeTypes = ["application/xml", "text/xml"]
                }
            ]
        });

        if (files.Count == 0)
            return;

        // Read the raw bytes once so we can both parse the text and archive the exact original file
        // into the day's folder. Decode through a StreamReader so any byte-order mark is detected and
        // stripped (matching the previous behaviour); the kept bytes stay the untouched original.
        string xml;
        byte[]? content = null;
        var fileName = files[0].Name;
        try
        {
            await using var stream = await files[0].OpenReadAsync();
            using var memory = new MemoryStream();
            await stream.CopyToAsync(memory);
            content = memory.ToArray();

            using var reader = new StreamReader(new MemoryStream(content), detectEncodingFromByteOrderMarks: true);
            xml = await reader.ReadToEndAsync();
        }
        catch
        {
            // Couldn't read the file (permissions, removed, etc.) — let the VM report via the modal.
            xml = string.Empty;
        }

        await _vm.ImportFromXmlAsync(xml, fileName, content);
    }

    private void Unsubscribe()
    {
        if (_vm is not null)
        {
            _vm.Localization.PropertyChanged -= OnLocalizationChanged;
            _vm.ColumnsChanged -= OnColumnsChanged;
            _vm.FocusGridRequested -= OnFocusGridRequested;
            _vm.PropertyChanged -= OnViewModelPropertyChanged;
            _vm.RevealRequested -= OnRevealRequested;
        }
        _vm = null;
    }

    // The table refused to enter edit because its day is closed. Explain why and how to reopen it —
    // otherwise the click just does nothing and reads as the app being broken.
    private void OnLockedEditAttempted(object? sender, Controls.SheetLockedEditEventArgs e)
    {
        if (DataContext is OrientPyx.Presentation.ViewModels.Pages.PageViewModelBase vm)
            _ = vm.ExplainDayLockAsync(e.DayNumber, e.Merged);
    }

    // The course-order box below the grid is read-only (rather than disabled) on a closed day, so its
    // text stays selectable and copyable. Clicking into it therefore does look like editing is possible
    // — say why it isn't, the same way a locked cell does.
    private void OnCourseOrderFocus(object? sender, FocusChangedEventArgs e)
    {
        if (_vm is { IsDayLocked: true })
            _ = _vm.ExplainDayLockAsync();
        if (_vm is null || sender is not TextBox box)
            return;
        // While the box has focus it is one undo edit session, like a table cell: the whole typed course is one step
        // («Порядок / список КП — Ж21»). Nothing to end on undo — the box writes as it is typed in, and its own Ctrl+Z
        // works while it has focus.
        EndCourseOrderSession();
        _courseOrderSession = UndoGesture.OpenSession(_vm.CourseOrderUndoLabel(), static () => { }, isText: true);
        box.LostFocus -= OnCourseOrderLostFocus;
        box.LostFocus += OnCourseOrderLostFocus;
    }

    private UndoGesture.Session? _courseOrderSession;

    private void OnCourseOrderLostFocus(object? sender, FocusChangedEventArgs e) => EndCourseOrderSession();

    private void EndCourseOrderSession()
    {
        UndoGesture.CloseSession(_courseOrderSession);
        _courseOrderSession = null;
    }
}
