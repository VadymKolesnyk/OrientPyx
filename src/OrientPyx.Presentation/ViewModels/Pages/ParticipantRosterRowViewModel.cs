using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services;
using OrientPyx.Localization;
using OrientPyx.Presentation.Services.Undo;

namespace OrientPyx.Presentation.ViewModels.Pages;

/// <summary>
/// One row in the roster ("Мандатка") grid: a single competition participant with a
/// <see cref="RosterDayCellViewModel"/> per day. Identity fields are competition-level and editable
/// here (affecting every day); the per-day cells carry membership and group. Identity edits invoke
/// the page-supplied <c>requestSave</c> callback (debounced); membership/group edits are handled by
/// the cells via their own callback.
/// </summary>
public sealed partial class ParticipantRosterRowViewModel : ObservableObject
{
    private readonly Guid _participantId;
    // The debounced identity save; the string is the edited column's header key (the undo step's fallback label).
    private readonly Action<ParticipantRosterRowViewModel, string> _requestSave;
    private readonly Action<ParticipantRosterRowViewModel> _requestRegionChange;
    private readonly Action<ParticipantRosterRowViewModel> _requestAddRegion;
    private readonly Action<ParticipantRosterRowViewModel> _requestClubChange;
    private readonly Action<ParticipantRosterRowViewModel> _requestAddClub;
    private readonly Action<ParticipantRosterRowViewModel> _requestDusshChange;
    private readonly Action<ParticipantRosterRowViewModel> _requestAddDussh;
    private readonly Action<ParticipantRosterRowViewModel> _requestRaisedFeeChange;
    private readonly Action<ParticipantRosterRowViewModel, Guid, bool> _requestDiscountChange;
    private EntryFeeContext _fees;
    // Whether the competition charges the entry fee per day: decides whether «Оплата» is one row-level value
    // or the per-day block, and which fee each payment is measured against.
    private bool _paymentPerDay;
    private bool _initialized;
    // The page's shared rank list the row's own list was derived from (an "unknown" option may be prepended).
    private IReadOnlyList<RankOption> _sharedRankOptions;

    /// <summary>Whether this participant is charged the raised (late) fee. Competition-level.</summary>
    [ObservableProperty]
    private bool _paysRaisedFee;

    /// <summary>
    /// «Мандатку пройдено» (competition-level). Drives the green tint of the «Номер» cell. Not part of the
    /// debounced row save: the page toggles it (F8 / cell menu) and writes it through its own service call.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CheckedInKey))]
    private bool _checkedIn;

    /// <summary>«Номер» column's "by status" token: <see cref="CheckedInStatus.Yes"/> / <see cref="CheckedInStatus.No"/>.</summary>
    public string CheckedInKey => CheckedIn ? CheckedInStatus.Yes : CheckedInStatus.No;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectionCaption))]
    private string _fullName;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectionCaption))]
    private string _number;

    [ObservableProperty]
    private string _rank;

    [ObservableProperty]
    private string _coach;

    [ObservableProperty]
    private DateTimeOffset? _birthDate;

    [ObservableProperty]
    private RegionOption _selectedRegion;

    [ObservableProperty]
    private ClubOption _selectedClub;

    [ObservableProperty]
    private DusshOption _selectedDussh;

    [ObservableProperty]
    private RankOption _selectedRank;

    [ObservableProperty]
    private string _representative;

    [ObservableProperty]
    private string _fsouCode;

    [ObservableProperty]
    private bool _isFsouMember;

    [ObservableProperty]
    private string _payment;

    [ObservableProperty]
    private string _note;


    public ParticipantRosterRowViewModel(
        ParticipantRosterRow row,
        IReadOnlyList<RosterDayCellViewModel> dayCells,
        IReadOnlyList<RegionOption> regionOptions,
        IReadOnlyList<ClubOption> clubOptions,
        IReadOnlyList<DusshOption> dusshOptions,
        IReadOnlyList<RankOption> rankOptions,
        IReadOnlyList<EntryFeeDiscount> discounts,
        EntryFeeContext fees,
        ILocalizationService localization,
        Action<ParticipantRosterRowViewModel, string> requestSave,
        Action<ParticipantRosterRowViewModel> requestRegionChange,
        Action<ParticipantRosterRowViewModel> requestAddRegion,
        Action<ParticipantRosterRowViewModel> requestClubChange,
        Action<ParticipantRosterRowViewModel> requestAddClub,
        Action<ParticipantRosterRowViewModel> requestDusshChange,
        Action<ParticipantRosterRowViewModel> requestAddDussh,
        Action<ParticipantRosterRowViewModel> requestRaisedFeeChange,
        Action<ParticipantRosterRowViewModel, Guid, bool> requestDiscountChange)
    {
        _participantId = row.ParticipantId;
        _requestSave = requestSave;
        _requestRegionChange = requestRegionChange;
        _requestAddRegion = requestAddRegion;
        _requestClubChange = requestClubChange;
        _requestAddClub = requestAddClub;
        _requestDusshChange = requestDusshChange;
        _requestAddDussh = requestAddDussh;
        _requestRaisedFeeChange = requestRaisedFeeChange;
        _requestDiscountChange = requestDiscountChange;
        _fees = fees;
        _paymentPerDay = row.PaymentPerDay;
        Localization = localization;

        Days = new ObservableCollection<RosterDayCellViewModel>(dayCells);
        // The collapsed merged cells aggregate over the day cells, so refresh them whenever a cell's
        // group/chip/membership changes (e.g. an expanded edit, or a join/leave).
        foreach (var cell in Days)
            cell.PropertyChanged += OnDayCellChanged;

        // One DiscountFlags entry per discount column, in the same order the column builder uses, so
        // the per-discount checkbox binds DiscountFlags[i]. The FSOU-member discount's flag mirrors
        // «Член ФСОУ» and is read-only; manual discounts seed from the participant's saved selection.
        _paysRaisedFee = row.PaysRaisedFee;
        _checkedIn = row.CheckedIn;
        var selected = row.SelectedDiscountIds.ToHashSet();
        DiscountFlags = new ObservableCollection<DiscountFlagViewModel>();
        foreach (var d in discounts)
        {
            var on = d.IsFsouMemberDiscount ? row.IsFsouMember : selected.Contains(d.Id);
            DiscountFlags.Add(new DiscountFlagViewModel(d.Id, d.IsFsouMemberDiscount, on, OnDiscountFlagChanged));
        }
        _totalEntryFee = row.TotalEntryFee;

        RegionOptions = regionOptions;
        ClubOptions = clubOptions;
        DusshOptions = dusshOptions;

        _fullName = row.FullName;
        _number = row.Number;
        _rank = row.Rank;
        // Rank stores text; resolve the dropdown selection by matching the stored name (case-insensitive).
        var (rankOpts, rankSel) = RankOptionResolver.Resolve(rankOptions, row.Rank, localization);
        _sharedRankOptions = rankOptions;
        _rankOptions = rankOpts;
        _selectedRank = rankSel;
        _coach = row.Coach;
        _birthDate = row.BirthDate;
        _representative = row.Representative;
        _fsouCode = row.FsouCode;
        _isFsouMember = row.IsFsouMember;
        _payment = row.Payment;
        _note = row.Note;
        // Region/Club match by id across their shared lists; fall back to "(none)" (the first option).
        _selectedRegion = regionOptions.FirstOrDefault(o => !o.IsAdd && o.Id == row.RegionId) ?? regionOptions[0];
        _committedRegion = _selectedRegion;
        _selectedClub = clubOptions.FirstOrDefault(o => !o.IsAdd && o.Id == row.ClubId) ?? clubOptions[0];
        _committedClub = _selectedClub;
        _selectedDussh = dusshOptions.FirstOrDefault(o => !o.IsAdd && o.Id == row.DusshId) ?? dusshOptions[0];
        _committedDussh = _selectedDussh;

        _initialized = true;

        // Seed the breakdown tooltip (and reconcile the total with live UI state) from the same
        // computation the live edits use, so the hover text is present on first render.
        RecomputeTotal();
    }

    // The last region/club/ДЮСШ the page accepted, so a cancelled "+ new" can revert the selection.
    private RegionOption _committedRegion;
    private ClubOption _committedClub;
    private DusshOption _committedDussh;

    public ILocalizationService Localization { get; }

    /// <summary>The row in the table's status bar while it is selected: bib and / or the relay leg number(s), then the
    /// name (several relay days with different numbers read «Д2: 100.2 · Д3: 205.1», as the merged cell).</summary>
    public string SelectionCaption => ParticipantSelectionCaption.Format(Number, CollapsedRelayBib, FullName, Localization);

    public Guid ParticipantId => _participantId;

    /// <summary>True while <see cref="Apply"/> copies fresh values onto the row; the page skips its callbacks then.</summary>
    public bool IsApplying { get; private set; }

    /// <summary>
    /// Copies a freshly-read roster row onto this one without triggering any save or dialog. The identity cells
    /// raise a change only when their value moved; the per-day cells are applied in place by day id, and the cell
    /// list is rebuilt (through <paramref name="createCell"/>) only when the day set changed. The shared option
    /// lists are swapped only when the page rebuilt them. The additional-field cells are applied by the page.
    /// </summary>
    public void Apply(
        ParticipantRosterRow row,
        IReadOnlyDictionary<Guid, IReadOnlyList<GroupOption>> groupsByDay,
        Func<RosterDayCell, RosterDayCellViewModel> createCell,
        IReadOnlyList<RegionOption> regionOptions,
        IReadOnlyList<ClubOption> clubOptions,
        IReadOnlyList<DusshOption> dusshOptions,
        IReadOnlyList<RankOption> rankOptions,
        IReadOnlyList<EntryFeeDiscount> discounts,
        EntryFeeContext fees)
    {
        IsApplying = true;
        _initialized = false;
        try
        {
            _fees = fees;
            _paymentPerDay = row.PaymentPerDay;

            if (!ReferenceEquals(RegionOptions, regionOptions))
                RegionOptions = regionOptions;
            SelectedRegion = regionOptions.FirstOrDefault(o => !o.IsAdd && o.Id == row.RegionId) ?? regionOptions[0];
            _committedRegion = SelectedRegion;

            if (!ReferenceEquals(ClubOptions, clubOptions))
                ClubOptions = clubOptions;
            SelectedClub = clubOptions.FirstOrDefault(o => !o.IsAdd && o.Id == row.ClubId) ?? clubOptions[0];
            _committedClub = SelectedClub;

            if (!ReferenceEquals(DusshOptions, dusshOptions))
                DusshOptions = dusshOptions;
            SelectedDussh = dusshOptions.FirstOrDefault(o => !o.IsAdd && o.Id == row.DusshId) ?? dusshOptions[0];
            _committedDussh = SelectedDussh;

            var rankChanged = !string.Equals(Rank, row.Rank, StringComparison.Ordinal);
            Rank = row.Rank;
            if (rankChanged || !ReferenceEquals(_sharedRankOptions, rankOptions))
            {
                _sharedRankOptions = rankOptions;
                var (rankOpts, rankSel) = RankOptionResolver.Resolve(rankOptions, row.Rank, Localization);
                if (!ReferenceEquals(RankOptions, rankOpts))
                    RankOptions = rankOpts;
                SelectedRank = rankSel;
            }

            FullName = row.FullName;
            Number = row.Number;
            Coach = row.Coach;
            BirthDate = row.BirthDate;
            Representative = row.Representative;
            FsouCode = row.FsouCode;
            Note = row.Note;
            IsFsouMember = row.IsFsouMember;
            Payment = row.Payment;
            PaysRaisedFee = row.PaysRaisedFee;
            CheckedIn = row.CheckedIn;

            ApplyDiscountFlags(discounts, row);

            // Per-day cells: same day set ⇒ apply in place; otherwise rebuild the list (the columns follow the days).
            var sameDays = Days.Count == row.Days.Count;
            for (var i = 0; sameDays && i < row.Days.Count; i++)
                sameDays = Days[i].DayId == row.Days[i].DayId;
            if (sameDays)
            {
                for (var i = 0; i < row.Days.Count; i++)
                {
                    var cell = row.Days[i];
                    var options = groupsByDay.TryGetValue(cell.DayId, out var o) ? o : Days[i].GroupOptions;
                    Days[i].Apply(cell, options);
                }
            }
            else
            {
                foreach (var cell in Days)
                    cell.PropertyChanged -= OnDayCellChanged;
                Days.Clear();
                foreach (var cell in row.Days)
                {
                    var vm = createCell(cell);
                    vm.PropertyChanged += OnDayCellChanged;
                    Days.Add(vm);
                }
            }

            // The cell changes were ignored while applying (see OnDayCellChanged): refresh every aggregate once.
            RaiseGroupAggregates();
            RaiseChipAggregates();
            RaiseStartTimeAggregates();
            RaiseOutOfCompetitionAggregates();
            RaisePaymentAggregates();
            RaiseRaisedFeeAggregates();
            RaiseResultAggregates();
            RaiseBonusAggregates();
            RecomputeTotal();
        }
        finally
        {
            _initialized = true;
            IsApplying = false;
        }
    }

    // One flag per discount column, in build order. The collection is rebuilt only when the discount set moved
    // (the page then rebuilds the columns too); otherwise each flag is set silently.
    private void ApplyDiscountFlags(IReadOnlyList<EntryFeeDiscount> discounts, ParticipantRosterRow row)
    {
        var selected = row.SelectedDiscountIds.ToHashSet();
        var same = DiscountFlags.Count == discounts.Count;
        for (var i = 0; same && i < discounts.Count; i++)
            same = DiscountFlags[i].DiscountId == discounts[i].Id
                && DiscountFlags[i].IsFsouMemberDiscount == discounts[i].IsFsouMemberDiscount;

        if (!same)
            DiscountFlags.Clear();
        for (var i = 0; i < discounts.Count; i++)
        {
            var d = discounts[i];
            var on = d.IsFsouMemberDiscount ? row.IsFsouMember : selected.Contains(d.Id);
            if (same)
                DiscountFlags[i].SetSilently(on);
            else
                DiscountFlags.Add(new DiscountFlagViewModel(d.Id, d.IsFsouMemberDiscount, on, OnDiscountFlagChanged));
        }
    }

    /// <summary>The participant's additional fields (Р-13), bound by the <c>field.&lt;key&gt;</c> columns as
    /// <c>Fields[key].Text</c> etc. Set by the page right after the row is built.</summary>
    public ParticipantFieldsViewModel Fields
    {
        get => _fields;
        set
        {
            _fields = value;
            RefreshGroupSex();
        }
    }

    private ParticipantFieldsViewModel _fields = ParticipantFieldsViewModel.Empty;

    /// <summary>Re-reads the participant's groups for the «Стать» cell: a women's group on any day they run tints a
    /// man's «Стать» red, the tooltip naming each such group.</summary>
    public void RefreshGroupSex()
        => _fields.SetGroups(Days.Where(c => c.IsMember).Select(c => c.SelectedGroup).OfType<GroupOption>().ToList());

    /// <summary>Per-discount checkboxes, one per discount column in build order (FSOU-member first).</summary>
    public ObservableCollection<DiscountFlagViewModel> DiscountFlags { get; }

    private decimal _totalEntryFee;

    /// <summary>The computed total start-entry fee across all days. Sortable/filterable numeric value.</summary>
    public decimal TotalEntryFee
    {
        get => _totalEntryFee;
        private set
        {
            if (SetProperty(ref _totalEntryFee, value))
            {
                OnPropertyChanged(nameof(FormattedTotalFee));
                // The total is the baseline the payment cell compares against — re-tint when it moves
                // (discount / raised-fee / group / chip edits recompute it).
                OnPropertyChanged(nameof(PaymentStatus));
                OnPropertyChanged(nameof(PaymentStatusKey));
                OnPropertyChanged(nameof(CollapsedPaymentStatus));
            }
        }
    }

    /// <summary>The total fee formatted for display (no currency symbol, trims trailing zeros).</summary>
    public string FormattedTotalFee => TotalEntryFee.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>True while the competition charges the entry fee per day (the roster shows a per-day block).</summary>
    public bool PaymentPerDay => _paymentPerDay;

    /// <summary>How «Оплата» compares to the computed total fee — drives the payment cell tint + filter.</summary>
    public PaymentStatus PaymentStatus => PaymentStatusExtensions.Classify(Payment, TotalEntryFee);

    /// <summary>
    /// What the participant has paid in total: the sum of the (numeric) per-day payments in per-day mode,
    /// else the one competition-level value. Feeds the read-only «Разом сплачено» column and the status
    /// bar sums, so both read the same number whichever mode is in force.
    /// </summary>
    public decimal TotalPaid
    {
        get
        {
            if (!_paymentPerDay)
                return PaymentValue.TryParse(Payment, out var single) ? single : 0m;

            var sum = 0m;
            foreach (var cell in Days)
                if (cell.IsMember && PaymentValue.TryParse(cell.Payment, out var amount))
                    sum += amount;
            return sum;
        }
    }

    /// <summary>«Разом сплачено» formatted for display (no currency symbol, trims trailing zeros).</summary>
    public string FormattedTotalPaid => TotalPaid.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>The payment status as a stable token, used as the payment column's filter value.</summary>
    public string PaymentStatusKey => PaymentStatus.ToString();

    private string _feeBreakdown = string.Empty;

    /// <summary>
    /// A multi-line, localized explanation of how <see cref="TotalEntryFee"/> was reached (per-day
    /// entry + chip rental, discounts applied). Shown as the total-fee cell's hover tooltip.
    /// </summary>
    public string FeeBreakdown
    {
        get => _feeBreakdown;
        private set => SetProperty(ref _feeBreakdown, value);
    }

    // Recomputes the total from the row's current UI state (raised-fee flag, FSOU membership, selected
    // discounts, per-day group/chip), using the shared fee context — no DB round-trip. Also refreshes
    // the breakdown tooltip from the same computation.
    private void RecomputeTotal()
    {
        var selected = DiscountFlags
            .Where(f => !f.IsFsouMemberDiscount && f.IsSelected)
            .Select(f => f.DiscountId)
            .ToList();
        // Each day carries its own raised-fee flag; the context reads those only in per-day payment mode
        // and falls back to the row-level flag otherwise.
        var memberDays = Days
            .Where(d => d.IsMember)
            .Select(d => new EntryFeeDay(d.DayId, d.SelectedGroup.Id, d.Chip ?? string.Empty, d.PaysRaisedFee))
            .ToList();
        var breakdown = _fees.Describe(PaysRaisedFee, IsFsouMember, selected, memberDays);
        TotalEntryFee = breakdown.Total;
        // Hand each day its own share, so a per-day payment cell tints against what that day costs.
        foreach (var cell in Days)
            cell.DayEntryFee = cell.IsMember ? breakdown.DayTotal(cell.DayId) : 0m;
        FeeBreakdown = EntryFeeBreakdownFormatter.Format(breakdown, Localization);
    }

    /// <summary>
    /// Swaps in a rebuilt fee snapshot (e.g. after a rental chip was toggled, which changes which chips
    /// are charged rental) and recomputes the total from it. The new context replaces the one captured
    /// at construction; no DB round-trip.
    /// </summary>
    public void RefreshFees(EntryFeeContext fees)
    {
        _fees = fees;
        RecomputeTotal();
    }

    partial void OnPaysRaisedFeeChanged(bool value)
    {
        if (!_initialized)
            return;
        _requestRaisedFeeChange(this);
        RecomputeTotal();
    }

    // A manual discount checkbox toggled (the FSOU-member flag is read-only, so it never fires here).
    private void OnDiscountFlagChanged(DiscountFlagViewModel flag)
    {
        if (!_initialized)
            return;
        _requestDiscountChange(this, flag.DiscountId, flag.IsSelected);
        RecomputeTotal();
    }

    /// <summary>Region choices for the competition (shared list): "(none)", regions A→Z, "+ new".</summary>
    [ObservableProperty]
    private IReadOnlyList<RegionOption> _regionOptions;

    /// <summary>Club choices for the competition (shared list): "(none)", clubs A→Z, "+ new".</summary>
    [ObservableProperty]
    private IReadOnlyList<ClubOption> _clubOptions;

    /// <summary>ДЮСШ choices for the competition (shared list): "(none)", schools A→Z, "+ new".</summary>
    [ObservableProperty]
    private IReadOnlyList<DusshOption> _dusshOptions;

    /// <summary>
    /// Rank choices (shared list): "(none)", then the application-level ranks. Rank is stored as text,
    /// so picking an option writes its name into <see cref="Rank"/> (saved with the row); no "+ new".
    /// A stored value not in the list is preserved as a one-off "unknown" option on this row.
    /// </summary>
    [ObservableProperty]
    private IReadOnlyList<RankOption> _rankOptions;

    /// <summary>
    /// Swaps in a rebuilt shared options list (e.g. after a "+ new" added a region) while keeping the
    /// current selection by id. Done silently so it doesn't re-fire the region-change callback.
    /// </summary>
    public void ResetRegionOptions(IReadOnlyList<RegionOption> options)
    {
        var keepId = SelectedRegion?.Id;
        var wasInitialized = _initialized;
        _initialized = false;
        RegionOptions = options;
        SelectedRegion = options.FirstOrDefault(o => !o.IsAdd && o.Id == keepId) ?? options[0];
        _committedRegion = SelectedRegion;
        _initialized = wasInitialized;
    }

    /// <summary>Swaps in a rebuilt shared club options list while keeping the selection by id (silent).</summary>
    public void ResetClubOptions(IReadOnlyList<ClubOption> options)
    {
        var keepId = SelectedClub?.Id;
        var wasInitialized = _initialized;
        _initialized = false;
        ClubOptions = options;
        SelectedClub = options.FirstOrDefault(o => !o.IsAdd && o.Id == keepId) ?? options[0];
        _committedClub = SelectedClub;
        _initialized = wasInitialized;
    }

    /// <summary>Swaps in a rebuilt shared ДЮСШ options list while keeping the selection by id (silent).</summary>
    public void ResetDusshOptions(IReadOnlyList<DusshOption> options)
    {
        var keepId = SelectedDussh?.Id;
        var wasInitialized = _initialized;
        _initialized = false;
        DusshOptions = options;
        SelectedDussh = options.FirstOrDefault(o => !o.IsAdd && o.Id == keepId) ?? options[0];
        _committedDussh = SelectedDussh;
        _initialized = wasInitialized;
    }

    /// <summary>Per-day cells, in day order. Bound by the runtime per-day columns in the view.</summary>
    public ObservableCollection<RosterDayCellViewModel> Days { get; }

    partial void OnFullNameChanged(string value) => QueueSave("Participants.Col.FullName");
    partial void OnNumberChanged(string value) => QueueSave("Participants.Col.Number");
    partial void OnRankChanged(string value) => QueueSave("Participants.Col.Rank");
    partial void OnCoachChanged(string value) => QueueSave("Participants.Col.Coach");
    partial void OnBirthDateChanged(DateTimeOffset? value)
    {
        OnPropertyChanged(nameof(BirthDateViolatesAge));
        OnPropertyChanged(nameof(AgeViolationTooltip));
        QueueSave("Participants.Col.BirthDate");
    }

    /// <summary>
    /// True when this participant's birth year falls outside the allowed age window of ANY group they run
    /// on a member day (each day's <c>SelectedGroup.Min/MaxBirthYear</c>, both inclusive). Drives the red
    /// tint on the single (competition-level) birth-date cell. False when the date is unset or no member
    /// day's group has bounds.
    /// </summary>
    public bool BirthDateViolatesAge =>
        Days.Where(d => d.IsMember && d.SelectedGroup.Id is not null)
            .Any(d => d.SelectedGroup.ViolatesAge(BirthDate));

    /// <summary>
    /// Localized explanation of every breached day-group age window (one line per distinct group), shown as
    /// the birth-date cell's tooltip; null when no member day's group is breached, which hides the tooltip.
    /// </summary>
    public string? AgeViolationTooltip
    {
        get
        {
            var reasons = Days
                .Where(d => d.IsMember && d.SelectedGroup.Id is not null)
                .Select(d => d.SelectedGroup.AgeViolationReason(BirthDate))
                .Where(r => !string.IsNullOrEmpty(r))
                .Distinct()
                .ToList();
            return reasons.Count == 0 ? null : string.Join(Environment.NewLine, reasons);
        }
    }

    // Region is competition-level and NOT part of the debounced identity save: "+ new" has a modal
    // side effect, so the page owns it. A real region / "(none)" persists via its own callback.
    partial void OnSelectedRegionChanged(RegionOption value)
    {
        if (!_initialized || value is null)
            return;

        if (value.IsAdd)
            _requestAddRegion(this);
        else
        {
            _committedRegion = value;
            _requestRegionChange(this);
        }
    }

    /// <summary>The previously committed region (to restore after a cancelled "+ new").</summary>
    public RegionOption CommittedRegion => _committedRegion;

    /// <summary>Sets the region without re-triggering the change callback (revert after a cancelled "+ new").</summary>
    public void SetRegionSilently(RegionOption value)
    {
        var wasInitialized = _initialized;
        _initialized = false;
        SelectedRegion = value;
        _committedRegion = value;
        _initialized = wasInitialized;
    }

    // Club mirrors Region: NOT part of the debounced save (the "+ new" sentinel opens a modal).
    partial void OnSelectedClubChanged(ClubOption value)
    {
        if (!_initialized || value is null)
            return;

        if (value.IsAdd)
            _requestAddClub(this);
        else
        {
            _committedClub = value;
            _requestClubChange(this);
        }
    }

    /// <summary>The previously committed club (to restore after a cancelled "+ new").</summary>
    public ClubOption CommittedClub => _committedClub;

    /// <summary>Sets the club without re-triggering the change callback (revert after a cancelled "+ new").</summary>
    public void SetClubSilently(ClubOption value)
    {
        var wasInitialized = _initialized;
        _initialized = false;
        SelectedClub = value;
        _committedClub = value;
        _initialized = wasInitialized;
    }

    // ДЮСШ mirrors Region/Club: NOT part of the debounced save (the "+ new" sentinel opens a modal).
    partial void OnSelectedDusshChanged(DusshOption value)
    {
        if (!_initialized || value is null)
            return;

        if (value.IsAdd)
            _requestAddDussh(this);
        else
        {
            _committedDussh = value;
            _requestDusshChange(this);
        }
    }

    /// <summary>The previously committed ДЮСШ (to restore after a cancelled "+ new").</summary>
    public DusshOption CommittedDussh => _committedDussh;

    /// <summary>Sets the ДЮСШ without re-triggering the change callback (revert after a cancelled "+ new").</summary>
    public void SetDusshSilently(DusshOption value)
    {
        var wasInitialized = _initialized;
        _initialized = false;
        SelectedDussh = value;
        _committedDussh = value;
        _initialized = wasInitialized;
    }

    // Rank is stored as text: picking an option writes its name into Rank, which persists through the
    // debounced identity save (OnRankChanged). "(none)" writes blank.
    partial void OnSelectedRankChanged(RankOption value)
    {
        if (!_initialized || value is null)
            return;
        Rank = value.Value;
    }

    /// <summary>
    /// Swaps in a rebuilt rank list while keeping the current selection by value (silent — no save).
    /// </summary>
    public void ResetRankOptions(IReadOnlyList<RankOption> options)
    {
        var wasInitialized = _initialized;
        _initialized = false;
        var (rankOpts, rankSel) = RankOptionResolver.Resolve(options, Rank, Localization);
        RankOptions = rankOpts;
        SelectedRank = rankSel;
        _initialized = wasInitialized;
    }

    // The competition-level text/bool fields persist through the debounced identity save.
    partial void OnRepresentativeChanged(string value) => QueueSave("Participants.Col.Representative");
    partial void OnFsouCodeChanged(string value) => QueueSave("Participants.Col.FsouCode");
    partial void OnNoteChanged(string value) => QueueSave("Participants.Col.Note");
    partial void OnIsFsouMemberChanged(bool value)
    {
        QueueSave("Participants.Col.IsFsouMember");
        // The FSOU-member discount auto-applies, so mirror the flag onto its (read-only) checkbox and
        // recompute the total. Its own change callback is suppressed (it is never persisted per-row).
        foreach (var flag in DiscountFlags)
            if (flag.IsFsouMemberDiscount)
                flag.SetSilently(value);
        if (_initialized)
            RecomputeTotal();
    }
    partial void OnPaymentChanged(string value)
    {
        OnPropertyChanged(nameof(TotalPaid));
        OnPropertyChanged(nameof(FormattedTotalPaid));
        // Re-tint the payment cell (and re-evaluate the status filter) as the user types.
        OnPropertyChanged(nameof(PaymentStatus));
        OnPropertyChanged(nameof(PaymentStatusKey));
        QueueSave("Participants.Col.Payment");
    }

    // columnKey: the edited column's header key — the undo step's label when no cell edit or paste names it.
    private void QueueSave(string columnKey)
    {
        if (_initialized)
            _requestSave(this, columnKey);
    }

    // ── Collapsed-block aggregates
    // The roster groups its per-day columns into collapsible blocks. When a block is collapsed it
    // shows ONE merged cell per row whose value is computed from the relevant day cells:
    //   • Groups span ALL days; Chips span only the days the participant runs (IsMember).
    //   • If the relevant cells share one value, the merged cell edits and writes it to all of them.
    //   • If they differ (>1 distinct value), the merged cell shows a read-only "різні" label.
    // These are computed getters; OnDayCellChanged raises change notifications to keep them live.

    /// <summary>
    /// The shared group across all days (null when they differ/none). Setting it fans out to every day.
    /// Bound TwoWay by the collapsed Groups cell, so an edit there writes to all days.
    /// </summary>
    public GroupOption? CollapsedGroupValue
    {
        get => GroupShowsInput && Days.Count > 0 ? Days[0].SelectedGroup : null;
        set
        {
            // Typing reaches this only while no day is closed (the combo is shut otherwise); a paste / the fill handle
            // write the open days and leave a closed one as it is (the user's choice, like Delete).
            if (value is not null)
                SetGroupForAllDays(value.Id, openDaysOnly: true);
        }
    }

    /// <summary>The collapsed Groups cell's resting text: the shared option's label, but «без групи» when the shared
    /// "value" is no group and the participant runs one of those days.</summary>
    public string CollapsedGroupLabel => CollapsedGroupValue is { Id: null } && HasDayWithoutGroup
        ? Localization.Get("Participants.Group.Missing")
        : CollapsedGroupValue?.Label ?? string.Empty;

    /// <summary>The participant runs a day with no group on it (<see cref="RosterDayCellViewModel.HasNoGroup"/>) —
    /// the collapsed Groups cell is amber then, whatever summary it shows.</summary>
    public bool HasDayWithoutGroup => Days.Any(d => d.HasNoGroup);

    /// <summary>The amber collapsed Groups cell's tooltip, naming the days with no group; null otherwise.</summary>
    public string? NoGroupTooltip => HasDayWithoutGroup
        ? string.Format(Localization.Get("Participants.Group.Missing.DaysTooltip"),
            string.Join(", ", Days.Where(d => d.HasNoGroup).Select(d => d.DayNumber)))
        : null;

    /// <summary>The collapsed Groups cell's tint: amber when a day has no group (<see cref="HasDayWithoutGroup"/>), else
    /// red when a day's relay leg number has no usable course (<see cref="RosterDayCellViewModel.HasRelayCourseIssue"/>).</summary>
    public GroupCellTint CollapsedGroupTint => HasDayWithoutGroup ? GroupCellTint.NoGroup
        : Days.Any(d => d.HasRelayCourseIssue) ? GroupCellTint.RelayCourse
        : GroupCellTint.None;

    /// <summary>Why the collapsed Groups cell is tinted: the days with no group, else each day's relay course problem
    /// («День 2: …»); null otherwise.</summary>
    public string? CollapsedGroupTooltip => HasDayWithoutGroup
        ? NoGroupTooltip
        : Days.Any(d => d.HasRelayCourseIssue)
            ? string.Join(Environment.NewLine, Days.Where(d => d.HasRelayCourseIssue).Select(d =>
                string.Format(Localization.Get("Participants.Relay.Course.DayTooltip"), d.DayNumber, d.Relay.CourseIssueTooltip)))
            : null;

    // The collapsed Groups cell has three states, decided by the distinct ACTUAL (non-null) groups
    // across all days — a day with no group / where the participant doesn't run is the null sentinel
    // and is ignored when counting "real" groups:
    //   • input  — every day shares one value (all the same real group, or all "(none)"): editable combo.
    //   • single — exactly one real group, but not on every day (the rest are "(none)"): read-only
    //              "<group> (<n> днів)" summary, where n is how many days use that group. No input.
    //   • differ — two or more distinct real groups across days: read-only "різні" label.
    private IReadOnlyList<RosterDayCellViewModel> RealGroupDays =>
        Days.Where(d => d.SelectedGroup.Id is not null).ToList();

    private int DistinctRealGroupCount =>
        Days.Select(d => d.SelectedGroup.Id).Where(id => id is not null).Distinct().Count();

    // ── Collapsed blocks vs the day lock
    // A merged cell writes to EVERY relevant day at once, so it is editable only while all of those days
    // are open. Writing to just the open ones would silently apply the edit to some days and not others —
    // worse than refusing it, because the user would believe the value is now the same everywhere. The
    // блок stays readable; to edit, expand it and use the open days' own cells (or open the closed day).

    /// <summary>True when a day the merged Groups cell would write to is closed (Groups span all days).</summary>
    public bool GroupsHaveLockedDay => Days.Any(d => d.IsDayLocked);

    /// <summary>The first closed day the Groups block covers, for the "why can't I edit this" tooltip.</summary>
    public int LockedGroupDayNumber => Days.FirstOrDefault(d => d.IsDayLocked)?.DayNumber ?? 0;

    /// <summary>True when a day the member-scoped merged cells write to is closed (Chips, start times, …).</summary>
    public bool MemberDaysHaveLockedDay => Days.Any(d => d.IsMember && d.IsDayLocked);

    /// <summary>The first closed member day, for the member-scoped blocks' tooltip.</summary>
    public int LockedMemberDayNumber => Days.FirstOrDefault(d => d.IsMember && d.IsDayLocked)?.DayNumber ?? 0;

    /// <summary>True when the merged Groups cell may be edited (a shared value AND no closed day).</summary>
    public bool GroupMergedEditable => GroupShowsInput && !GroupsHaveLockedDay && !Days.Any(d => d.Relay.HasTeam);

    /// <summary>
    /// The closed day blocking the merged Groups cell (0 when none). Bound by the cell so a refused
    /// click can name the day that has to be opened.
    /// </summary>
    public int GroupMergedLockedDay => GroupsHaveLockedDay ? LockedGroupDayNumber : 0;

    /// <summary>The closed day blocking the member-scoped merged cells (chip, поза конкурсом); 0 when none.</summary>
    public int MemberMergedLockedDay => MemberDaysHaveLockedDay ? LockedMemberDayNumber : 0;

    /// <summary>True when the merged Chips cell may be edited.</summary>
    public bool ChipMergedEditable => ChipShowsInput && !MemberDaysHaveLockedDay;

    /// <summary>True when the merged «Оплата» cell may be edited (its own shared value, not the chip's).</summary>
    public bool PaymentMergedEditable => PaymentShowsInput && !MemberDaysHaveLockedDay;

    /// <summary>True when the merged start-time cell may be edited.</summary>
    public bool StartTimeMergedEditable => StartTimeShowsInput && !MemberDaysHaveLockedDay;

    /// <summary>True when the merged «бонус» cell may be edited.</summary>
    public bool BonusMergedEditable => BonusShowsInput && !MemberDaysHaveLockedDay;

    /// <summary>
    /// A paste or the fill handle may write the member-scoped merged cells (chip, payment, start time, «бонус», the flags):
    /// the participant runs a day that is open. Unlike typing, a «різні» cell takes it too, and a closed day only keeps its
    /// own value — the rest of the member days get it (the user's choices for the fill handle, like Delete).
    /// </summary>
    public bool MemberMergedWritable => Days.Any(d => d.IsMember && !d.IsDayLocked);

    /// <summary>A paste or the fill handle may write the merged Groups cell: some day is open (each open day then takes the
    /// group if its list has it, a relay runner's day through the page's one question, see SetGroupForAllDays).</summary>
    public bool GroupMergedWritable => Days.Any(d => !d.IsDayLocked);

    // The merged setters (typing, a paste, the fill handle): every member day that is open. Typing reaches them only while
    // no member day is closed (the merged editors are shut otherwise), so it still writes all of them or nothing; a paste
    // or the fill handle leave a closed day as it is. One undo step.
    private void SetOpenMemberDays(Action<RosterDayCellViewModel> set)
    {
        using (UndoGesture.Group())
            foreach (var cell in Days.Where(d => d.IsMember && !d.IsDayLocked))
                set(cell);
    }

    /// <summary>True when the merged «поза конкурсом» cell may be edited.</summary>
    public bool OutOfCompetitionMergedEditable => OutOfCompetitionShowsInput && !MemberDaysHaveLockedDay;

    /// <summary>
    /// Tooltip for a merged cell the lock is holding shut, naming the closed day so the user knows which
    /// one to open. Empty while nothing is locked.
    /// </summary>
    public string MergedLockTooltip
    {
        get
        {
            var day = GroupsHaveLockedDay ? LockedGroupDayNumber : LockedMemberDayNumber;
            return day == 0
                ? string.Empty
                : string.Format(Localization.Get("DayLock.Merged.Tooltip"), day);
        }
    }

    /// <summary>True when every day shares one value (one real group on all, or "(none)" on all).</summary>
    public bool GroupShowsInput =>
        Days.Select(d => d.SelectedGroup.Id).Distinct().Count() <= 1;

    /// <summary>True when the days do not share one group (the partial-days summary or «різні»): the merged cell holds no
    /// one value to fill from.</summary>
    public bool GroupValuesDiffer => !GroupShowsInput;

    /// <summary>True when one real group is used on some (not all) days, the rest having none.</summary>
    public bool GroupShowsSingle => !GroupShowsInput && DistinctRealGroupCount == 1;

    /// <summary>True when the collapsed Groups cell should show the read-only "різні" label.</summary>
    public bool GroupShowsDifferent => DistinctRealGroupCount > 1;

    /// <summary>"&lt;group&gt; (&lt;n&gt; днів)" for the single-group summary state (empty otherwise).</summary>
    public string GroupSingleSummary
    {
        get
        {
            if (!GroupShowsSingle)
                return string.Empty;
            var days = RealGroupDays;
            return Localization.Get("Participants.Roster.GroupSomeDays")
                .Replace("{0}", days[0].SelectedGroup.Label)
                .Replace("{1}", days.Count.ToString());
        }
    }

    /// <summary>
    /// The value the collapsed Groups column FILTERS by: the participant's group name (the first real
    /// group across days), or empty when they run no group anywhere. Unlike <see cref="CollapsedGroupSortKey"/>
    /// this is a plain label with no tier/index/control-char packing, so the filter's value list shows real
    /// group names ("Ж14") rather than sort-key garbage ("Ж14␛00000"). Used as the column's FilterPath.
    /// </summary>
    public string CollapsedGroupFilterText
    {
        get
        {
            var real = RealGroupDays;
            if (real.Count > 0)
                return real[0].SelectedGroup.Label;
            return HasDayWithoutGroup ? Localization.Get("Participants.Group.Missing") : string.Empty;
        }
    }

    /// <summary>
    /// Sort key for the collapsed Groups column. Rows are grouped by their FIRST real group — the group
    /// on the earliest day the participant runs — so a person who runs one group sorts under it whether
    /// they run it every day, one day, or alongside others. Within one such group the order is, in turn:
    ///   1. rows where every day is that one group,
    ///   2. rows where it is a single day's group (earlier day first),
    ///   3. genuinely "різні" rows, at the end of that group's block.
    /// The key is "&lt;firstGroupLabel&gt;&lt;tier&gt;&lt;dayIndex&gt;": the label drives the outer
    /// (natural) order; the tier digit then the day index break ties. A control-char separator keeps a
    /// label that ends in digits (e.g. "Група 10") from merging with the tier digit under natural
    /// comparison. Empty for a participant with no group on any day, so those clump together as before.
    /// </summary>
    public string CollapsedGroupSortKey
    {
        get
        {
            // Earliest participating day index that carries a real group (Days is in day-number order).
            int firstIndex = -1;
            for (int i = 0; i < Days.Count; i++)
                if (Days[i].SelectedGroup.Id is not null)
                {
                    firstIndex = i;
                    break;
                }
            if (firstIndex < 0)
                return string.Empty;

            var label = Days[firstIndex].SelectedGroup.Label;
            // tier: 0 = same on every day, 1 = single day, 2 = genuinely different.
            int tier = GroupShowsDifferent ? 2 : GroupShowsInput ? 0 : 1;
            return $"{label}{tier}{firstIndex:D4}";
        }
    }

    /// <summary>
    /// The merged group cell may be cleared (Delete over a selection): some day's group may go
    /// (<see cref="RosterDayCellViewModel.CanClearGroup"/> — an open day, not a relay runner's). A closed day keeps its own.
    /// </summary>
    public bool CanClearGroups => Days.Any(d => d.CanClearGroup);

    /// <summary>Clears every day's group it may: the runner stays on each day «без групи» (each cell persists itself).</summary>
    public void ClearGroups()
    {
        using (UndoGesture.Group())
            foreach (var cell in Days)
                cell.ClearGroup();
    }

    /// <summary>
    /// The merged cell of a per-day block (chip / payment / start time / «бонус» / the two flags / the status) may be emptied
    /// — Delete over a selection: some open member day holds a value («різні» included; a closed day keeps its own).
    /// </summary>
    public bool CanClearMerged(RosterField field) => Days.Any(d => CanClearDay(d, field));

    /// <summary>
    /// Empties the block's value on every member day that is open, like typing a blank into each (the status back to
    /// «автоматично»); a closed day is left as it is. Each cell persists itself; one undo step.
    /// </summary>
    public void ClearMerged(RosterField field)
    {
        using (UndoGesture.Group())
            foreach (var day in Days.Where(d => CanClearDay(d, field)))
                switch (field)
                {
                    case RosterField.Chips: day.Chip = string.Empty; break;
                    case RosterField.Payment: day.Payment = string.Empty; break;
                    case RosterField.StartTimes: day.StartTimeText = string.Empty; break;
                    case RosterField.Bonus: day.BonusText = string.Empty; break;
                    case RosterField.OutOfCompetition: day.OutOfCompetition = false; break;
                    case RosterField.RaisedFee: day.PaysRaisedFee = false; break;
                    case RosterField.ResultStatus: day.SelectedStatus = FinishStatusOptions.Select(day.StatusOptions, null); break;
                }
    }

    /// <summary>The blocks whose merged cell <see cref="ClearMerged"/> empties.</summary>
    public static bool IsClearableMerged(RosterField field) => field is RosterField.Chips or RosterField.Payment
        or RosterField.StartTimes or RosterField.Bonus or RosterField.OutOfCompetition or RosterField.RaisedFee
        or RosterField.ResultStatus;

    // An open day the participant runs, holding a value of the field.
    private static bool CanClearDay(RosterDayCellViewModel day, RosterField field) => day.CanEditMemberFields && field switch
    {
        RosterField.Chips => !string.IsNullOrWhiteSpace(day.Chip),
        RosterField.Payment => !string.IsNullOrWhiteSpace(day.Payment),
        RosterField.StartTimes => day.StartTime is not null,
        RosterField.Bonus => !string.IsNullOrWhiteSpace(day.BonusText),
        RosterField.OutOfCompetition => day.OutOfCompetition,
        RosterField.RaisedFee => day.PaysRaisedFee,
        RosterField.ResultStatus => day.SelectedStatus?.Status is not null,
        _ => false,
    };

    /// <summary>Sets every day's group to <paramref name="value"/> (each cell persists itself).</summary>
    public void SetGroupForAllDays(GroupOption value) => SetGroupForAllDays(value.Id);

    /// <summary>
    /// Sets every day's group to the group with <paramref name="groupId"/> (each cell persists itself).
    /// A day whose own group list doesn't include that group is left untouched. Used by the collapsed
    /// Groups cell and by bulk edit (which only has the group id from the dialog).
    /// </summary>
    public void SetGroupForAllDays(Guid? groupId) => SetGroupForAllDays(groupId, openDaysOnly: false);

    // openDaysOnly: a paste / the fill handle — the open days take the group, a closed one keeps its own. Otherwise (bulk
    // edit) all-or-nothing: a closed day among these would leave the group applied to only part of them.
    private void SetGroupForAllDays(Guid? groupId, bool openDaysOnly)
    {
        if (!openDaysOnly && GroupsHaveLockedDay)
            return;

        // Each day owns a distinct GroupOptions list, and the combo matches its selection by reference.
        // Resolve the equivalent option (by group id) from each day's own list so its per-day combo can
        // find the selected item — assigning the shared instance directly leaves other days' combos blank.
        // Through ComboGroup, so «не бере участі» also takes the participant off a day they run with no group (where
        // the selection itself would not move). A relay runner's day goes through BulkGroup: their group is the team's
        // (Р-22), and the page asks once for the whole bulk edit.
        // One undo step for every day it writes (a merged cell's edit session or a paste already is one; a bulk edit
        // gesture is joined).
        using (UndoGesture.Group())
            foreach (var cell in Days.Where(d => !d.IsDayLocked))
                if (cell.GroupOptions.FirstOrDefault(o => o.Id == groupId) is { } option)
                {
                    if (cell.Relay.HasTeam)
                        cell.BulkGroup = option;
                    else
                        cell.ComboGroup = option;
                }
    }

    /// <summary>True when the participant runs at least one day (so a chip can be set).</summary>
    public bool HasAnyChipMember => Days.Any(d => d.IsMember);

    /// <summary>
    /// The shared chip across the member days (empty when they differ/none). Setting it fans out to
    /// every member day. Bound TwoWay by the collapsed Chips cell, so an edit there writes to all
    /// member days.
    /// </summary>
    public string CollapsedChipValue
    {
        get
        {
            var members = Days.Where(d => d.IsMember).ToList();
            return members.Count == 0 || ChipValuesDiffer ? string.Empty : members[0].Chip;
        }
        set => SetOpenMemberDays(c => c.Chip = value ?? string.Empty);
    }

    /// <summary>
    /// Every member day's chip (blank ones included) — what the merged «Чіп» column's «За станом» filter judges
    /// (<see cref="RentalChipStatus"/>), since <see cref="CollapsedChipValue"/> is blank when the days differ.
    /// </summary>
    public IEnumerable<string> MemberChips => Days.Where(d => d.IsMember).Select(d => d.Chip ?? string.Empty);

    /// <summary>True when the member days do not all share one chip (by trimmed value).</summary>
    public bool ChipValuesDiffer =>
        Days.Where(d => d.IsMember).Select(d => (d.Chip ?? string.Empty).Trim()).Distinct().Count() > 1;

    /// <summary>True when the collapsed Chips cell should show the editable input (a member day, all equal).</summary>
    public bool ChipShowsInput => HasAnyChipMember && !ChipValuesDiffer;

    /// <summary>True when the collapsed Chips cell should show the read-only "різні" label.</summary>
    public bool ChipShowsDifferent => HasAnyChipMember && ChipValuesDiffer;

    /// <summary>Sets the chip on every member day to <paramref name="value"/> (each cell persists itself).</summary>
    public void SetChipForMemberDays(string value)
    {
        if (MemberDaysHaveLockedDay)
            return;

        using (UndoGesture.Group())
            foreach (var cell in Days.Where(d => d.IsMember))
                cell.Chip = value;
    }

    // ── Payment (member-only, like Chips) — the roster per-day «Оплата» block
    /// <summary>
    /// The shared payment across the member days (empty when they differ/none). Setting it fans out to every
    /// member day, like the merged chip cell. Only meaningful while the competition charges per day.
    /// </summary>
    public string CollapsedPaymentValue
    {
        get
        {
            var members = Days.Where(d => d.IsMember).ToList();
            return members.Count == 0 || PaymentValuesDiffer ? string.Empty : members[0].Payment;
        }
        set => SetOpenMemberDays(c => c.Payment = value ?? string.Empty);
    }

    /// <summary>True when the member days do not all share one payment value (by trimmed text).</summary>
    public bool PaymentValuesDiffer =>
        Days.Where(d => d.IsMember).Select(d => (d.Payment ?? string.Empty).Trim()).Distinct().Count() > 1;

    /// <summary>True when the collapsed «Оплата» cell shows the editable input (a member day, all equal).</summary>
    public bool PaymentShowsInput => HasAnyChipMember && !PaymentValuesDiffer;

    /// <summary>True when the collapsed «Оплата» cell shows the read-only "різні" label.</summary>
    public bool PaymentShowsDifferent => HasAnyChipMember && PaymentValuesDiffer;

    /// <summary>
    /// The tint of the merged «Оплата» cell: the total paid measured against the total fee, so a collapsed
    /// block still says at a glance whether the whole competition is settled. (Each expanded day cell tints
    /// against its own day.) Blank cells across the board stay untinted-as-empty like a single cell would.
    /// </summary>
    public PaymentStatus CollapsedPaymentStatus
    {
        get
        {
            if (!HasAnyChipMember)
                return PaymentStatus.Empty;
            var members = Days.Where(d => d.IsMember).ToList();
            if (members.All(d => string.IsNullOrWhiteSpace(d.Payment)))
                return PaymentStatus.Empty;
            // A day carrying text instead of a number can not be summed — report it as such.
            if (members.Any(d => !string.IsNullOrWhiteSpace(d.Payment) && !PaymentValue.TryParse(d.Payment, out _)))
                return PaymentStatus.NotANumber;
            return PaymentStatusExtensions.Classify(FormattedTotalPaid, TotalEntryFee);
        }
    }

    /// <summary>Sets the payment on every member day to <paramref name="value"/> (each cell persists itself).</summary>
    public void SetPaymentForMemberDays(string value)
    {
        if (MemberDaysHaveLockedDay)
            return;

        using (UndoGesture.Group())
            foreach (var cell in Days.Where(d => d.IsMember))
                cell.Payment = value;
    }

    // ── Start time (member-only, like Chips)
    /// <summary>
    /// The shared start time across member days as "hh:mm:ss" text (empty when they differ/none; also the collapsed sort
    /// key). Setting it fans out to every member day, like the merged chip: the collapsed Start-times cell edits it while
    /// the days agree, and a paste / the fill handle write it (a «різні» cell too).
    /// </summary>
    public string CollapsedStartTimeText
    {
        get
        {
            var members = Days.Where(d => d.IsMember).ToList();
            return members.Count == 0 || StartTimeValuesDiffer ? string.Empty : members[0].StartTimeText;
        }
        set => SetOpenMemberDays(c => c.StartTimeText = value ?? string.Empty);
    }

    /// <summary>True when the member days do not all share one start time.</summary>
    public bool StartTimeValuesDiffer =>
        Days.Where(d => d.IsMember).Select(d => d.StartTime).Distinct().Count() > 1;

    /// <summary>True when the collapsed Start-times cell should show the shared read-only value.</summary>
    public bool StartTimeShowsInput => HasAnyChipMember && !StartTimeValuesDiffer;

    /// <summary>True when the collapsed Start-times cell should show the read-only "різні" label.</summary>
    public bool StartTimeShowsDifferent => HasAnyChipMember && StartTimeValuesDiffer;

    /// <summary>Sets the start time (hh:mm:ss text) on every member day (each cell persists itself). Used
    /// by bulk edit; the per-day cells parse/format the text the same way the inline editor does.</summary>
    public void SetStartTimeForMemberDays(string value)
    {
        if (MemberDaysHaveLockedDay)
            return;

        using (UndoGesture.Group())
            foreach (var cell in Days.Where(d => d.IsMember))
                cell.StartTimeText = value;
    }

    // ── Out of competition (member-only, like Chips)
    /// <summary>
    /// The shared "out of competition" flag across member days (null when they differ/none). Setting
    /// it fans out to every member day. Bound TwoWay by the collapsed cell's CheckBox.
    /// </summary>
    public bool? CollapsedOutOfCompetition
    {
        get
        {
            var members = Days.Where(d => d.IsMember).ToList();
            return members.Count == 0 || OutOfCompetitionValuesDiffer ? null : members[0].OutOfCompetition;
        }
        set
        {
            if (value is { } v)
                SetOpenMemberDays(c => c.OutOfCompetition = v);
        }
    }

    /// <summary>True when the member days do not all share one flag value.</summary>
    public bool OutOfCompetitionValuesDiffer =>
        Days.Where(d => d.IsMember).Select(d => d.OutOfCompetition).Distinct().Count() > 1;

    /// <summary>
    /// The merged per-day raised-fee flag: the shared value when every member day agrees, else null
    /// ("різні"). Only meaningful in per-day payment mode, where the block is built at all — otherwise
    /// the flag is the competition-level <see cref="PaysRaisedFee"/> identity column.
    /// </summary>
    public bool? CollapsedRaisedFee
    {
        get
        {
            var members = Days.Where(d => d.IsMember).ToList();
            return members.Count == 0 || RaisedFeeValuesDiffer ? null : members[0].PaysRaisedFee;
        }
        set
        {
            if (value is { } v)
                SetOpenMemberDays(c => c.PaysRaisedFee = v);
        }
    }

    /// <summary>True when the member days do not all share one raised-fee flag value.</summary>
    public bool RaisedFeeValuesDiffer =>
        Days.Where(d => d.IsMember).Select(d => d.PaysRaisedFee).Distinct().Count() > 1;

    /// <summary>True when the collapsed cell should show the editable CheckBox (a member day, all equal).</summary>
    public bool RaisedFeeShowsInput => HasAnyChipMember && !RaisedFeeValuesDiffer;

    /// <summary>True when the collapsed cell should show the read-only "різні" label.</summary>
    public bool RaisedFeeShowsDifferent => HasAnyChipMember && RaisedFeeValuesDiffer;

    /// <summary>The merged raised-fee checkbox accepts edits only while no member day is closed.</summary>
    public bool RaisedFeeMergedEditable => RaisedFeeShowsInput && !MemberDaysHaveLockedDay;

    /// <summary>Sets the raised-fee flag on every member day (each cell persists itself).</summary>
    public void SetRaisedFeeForMemberDays(bool value)
    {
        if (MemberDaysHaveLockedDay)
            return;

        using (UndoGesture.Group())
            foreach (var cell in Days.Where(d => d.IsMember))
                cell.PaysRaisedFee = value;
    }

    /// <summary>True when the collapsed cell should show the editable CheckBox (a member day, all equal).</summary>
    public bool OutOfCompetitionShowsInput => HasAnyChipMember && !OutOfCompetitionValuesDiffer;

    /// <summary>True when the collapsed cell should show the read-only "різні" label.</summary>
    public bool OutOfCompetitionShowsDifferent => HasAnyChipMember && OutOfCompetitionValuesDiffer;

    /// <summary>Sets the flag on every member day (each cell persists itself).</summary>
    public void SetOutOfCompetitionForMemberDays(bool value)
    {
        if (MemberDaysHaveLockedDay)
            return;

        using (UndoGesture.Group())
            foreach (var cell in Days.Where(d => d.IsMember))
                cell.OutOfCompetition = value;
    }

    /// <summary>Sets the result-status override (null = auto) on every member day; each cell's status
    /// callback persists it and re-ranks that day. Used by bulk edit (no merged status cell is editable).</summary>
    public void SetResultStatusForMemberDays(FinishStatus? status)
    {
        if (MemberDaysHaveLockedDay)
            return;

        using (UndoGesture.Group())
            foreach (var cell in Days.Where(d => d.IsMember))
                cell.SelectedStatus = FinishStatusOptions.Select(cell.StatusOptions, status);
    }

    /// <summary>Sets the «бонус» text (a signed integer; blank clears) on every member day; each cell
    /// persists itself through the page's bonus callback. Used by bulk edit.</summary>
    public void SetBonusForMemberDays(string value)
    {
        if (MemberDaysHaveLockedDay)
            return;

        using (UndoGesture.Group())
            foreach (var cell in Days.Where(d => d.IsMember))
                cell.BonusText = value;
    }

    // ── «Бонус» (member-only, like Chips)
    /// <summary>
    /// The shared «бонус» across member days (empty when they differ/none). Setting it fans out to every member day: the
    /// collapsed «Бонус» cell edits it while the days agree, a paste / the fill handle write it (a «різні» cell too).
    /// </summary>
    public string CollapsedBonusValue
    {
        get
        {
            var members = Days.Where(d => d.IsMember).ToList();
            return members.Count == 0 || BonusValuesDiffer ? string.Empty : members[0].BonusText;
        }
        set => SetOpenMemberDays(c => c.BonusText = value ?? string.Empty);
    }

    /// <summary>True when the member days do not all share one «бонус» (by trimmed text).</summary>
    public bool BonusValuesDiffer =>
        Days.Where(d => d.IsMember).Select(d => (d.BonusText ?? string.Empty).Trim()).Distinct().Count() > 1;

    /// <summary>True when the collapsed «Бонус» cell shows the editable input (a member day, all equal).</summary>
    public bool BonusShowsInput => HasAnyChipMember && !BonusValuesDiffer;

    /// <summary>True when the collapsed «Бонус» cell shows the read-only "різні" label.</summary>
    public bool BonusShowsDifferent => HasAnyChipMember && BonusValuesDiffer;

    // ── Collapsed (merged) result blocks — read-only
    // Each shows the shared per-day text when all member days agree, else the localized "різні".
    public string CollapsedActualStart => MergedResult(c => c.ActualStartText);
    public string CollapsedFinish => MergedResult(c => c.FinishText);
    public string CollapsedResultStatus => MergedResult(c => c.ResultStatusText);
    public string CollapsedResult => MergedResult(c => c.ResultText_);
    public string CollapsedPlace => MergedResult(c => c.PlaceText);
    public string CollapsedOtherRankings => MergedResult(c => c.OtherRankingsText);
    public string CollapsedScore => MergedResult(c => c.ScoreText);
    public string CollapsedPoints => MergedResult(c => c.PointsText);
    public string CollapsedAwardedRank => MergedResult(c => c.AwardedRankText);
    // The «бонус» merged cell's sort / copy / filter value: the shared entered value across member days, or "різні" when
    // they disagree (the cell itself edits CollapsedBonusValue).
    public string CollapsedBonus => MergedResult(c => c.BonusText);

    // The merged team cells over the team days (read-only; the team is set per day): the leg number and the leg over the
    // relay days, the team's name and number over every day with teams (rogaine too).
    public string CollapsedRelayBib => MergedRelay(r => r.BibText, legs: true);
    public string CollapsedRelayTeam => MergedRelay(r => r.TeamName, legs: false);
    public string CollapsedRelayTeamNumber => MergedRelay(r => r.TeamText, legs: false);
    public string CollapsedRelayLeg => MergedRelay(r => r.LegText, legs: true);

    // One team value over the team (or relay) days: the value when every such day has the same one, else each day's own
    // («Д2: 100.2 · Д3: 205.1»); blank when no day has one.
    private string MergedRelay(Func<TeamCellsViewModel, string> selector, bool legs)
    {
        var relayDays = Days.Where(d => legs ? d.IsRelayDay : d.IsTeamDay).ToList();
        var held = relayDays.Where(d => selector(d.Relay).Length > 0).ToList();
        if (held.Count == 0)
            return string.Empty;
        if (held.Count == relayDays.Count && held.Select(d => selector(d.Relay)).Distinct().Count() == 1)
            return selector(held[0].Relay);
        var format = Localization.Get("Participants.Roster.RelayDayValue");
        return string.Join(" · ", held.Select(d => string.Format(format, d.DayNumber, selector(d.Relay))));
    }

    private void RaiseRelayAggregates()
    {
        OnPropertyChanged(nameof(CollapsedRelayBib));
        OnPropertyChanged(nameof(SelectionCaption));
        OnPropertyChanged(nameof(CollapsedRelayTeam));
        OnPropertyChanged(nameof(CollapsedRelayTeamNumber));
        OnPropertyChanged(nameof(CollapsedRelayLeg));
    }

    // The shared value of a read-only per-day result text across member days, or the localized "різні"
    // when they disagree; blank when no member day. Mirrors the collapsed start-time behaviour.
    private string MergedResult(Func<RosterDayCellViewModel, string> selector)
    {
        var values = Days.Where(d => d.IsMember).Select(selector).ToList();
        if (values.Count == 0)
            return string.Empty;
        return values.Distinct().Count() > 1
            ? Localization.Get("Participants.Roster.Different")
            : values[0];
    }

    private void RaiseResultAggregates()
    {
        OnPropertyChanged(nameof(CollapsedActualStart));
        OnPropertyChanged(nameof(CollapsedFinish));
        OnPropertyChanged(nameof(CollapsedResultStatus));
        OnPropertyChanged(nameof(CollapsedResult));
        OnPropertyChanged(nameof(CollapsedPlace));
        OnPropertyChanged(nameof(CollapsedOtherRankings));
        OnPropertyChanged(nameof(CollapsedScore));
        OnPropertyChanged(nameof(CollapsedPoints));
        OnPropertyChanged(nameof(CollapsedAwardedRank));
        OnPropertyChanged(nameof(CollapsedBonus));
        RaiseRelayAggregates();
    }

    private void OnDayCellChanged(object? sender, PropertyChangedEventArgs e)
    {
        // While a live refresh applies the row, every aggregate is refreshed once at the end (see Apply) — and a
        // cell flipping to "member" must not copy another day's chip over the value the store is about to give it.
        if (IsApplying)
            return;

        switch (e.PropertyName)
        {
            case nameof(RosterDayCellViewModel.SelectedGroup):
                RaiseGroupAggregates();
                RecomputeTotal();
                break;
            // A relay place moves the merged «Естафета» cell, and a team holds the runner's group (Р-22).
            case nameof(RosterDayCellViewModel.Relay):
            case nameof(RosterDayCellViewModel.CanEditGroup):
                RaiseRelayAggregates();
                OnPropertyChanged(nameof(GroupMergedEditable));
                break;
            // A day's relay leg number without a usable course tints the collapsed Groups cell red.
            case nameof(RosterDayCellViewModel.HasRelayCourseIssue):
                OnPropertyChanged(nameof(CollapsedGroupTint));
                OnPropertyChanged(nameof(CollapsedGroupTooltip));
                break;
            case nameof(RosterDayCellViewModel.Chip):
                RaiseChipAggregates();
                RecomputeTotal();
                break;
            case nameof(RosterDayCellViewModel.Payment):
                RaisePaymentAggregates();
                break;
            case nameof(RosterDayCellViewModel.StartTime):
                RaiseStartTimeAggregates();
                break;
            case nameof(RosterDayCellViewModel.OutOfCompetition):
                RaiseOutOfCompetitionAggregates();
                break;
            // A day's raised-fee flag replaces that day's group fee, so the total moves with it.
            case nameof(RosterDayCellViewModel.PaysRaisedFee):
                RaiseRaisedFeeAggregates();
                RecomputeTotal();
                break;
            // Any result-text change (after a status edit re-ranks the day) refreshes the merged result cells.
            case nameof(RosterDayCellViewModel.ResultStatusText):
            case nameof(RosterDayCellViewModel.ActualStartText):
            case nameof(RosterDayCellViewModel.FinishText):
            case nameof(RosterDayCellViewModel.ResultText_):
            case nameof(RosterDayCellViewModel.PlaceText):
            case nameof(RosterDayCellViewModel.OtherRankingsText):
            case nameof(RosterDayCellViewModel.ScoreText):
            case nameof(RosterDayCellViewModel.PointsText):
                RaiseResultAggregates();
                break;
            case nameof(RosterDayCellViewModel.BonusText):
                RaiseResultAggregates();
                RaiseBonusAggregates();
                break;
            case nameof(RosterDayCellViewModel.IsMember):
                // A participant who just joined a day inherits the chip they already use on their
                // other days, so the same card carries across the competition without re-typing.
                if (sender is RosterDayCellViewModel joined)
                    CopyChipOnJoin(joined);
                // Membership shifts which cells are relevant for every aggregate.
                RaiseGroupAggregates();
                RaiseChipAggregates();
                RaiseStartTimeAggregates();
                RaiseOutOfCompetitionAggregates();
                RaisePaymentAggregates();
                RaiseRaisedFeeAggregates();
                RaiseBonusAggregates();
                RecomputeTotal();
                break;
        }
    }

    private void RaisePaymentAggregates()
    {
        OnPropertyChanged(nameof(CollapsedPaymentValue));
        OnPropertyChanged(nameof(PaymentValuesDiffer));
        OnPropertyChanged(nameof(PaymentShowsInput));
        OnPropertyChanged(nameof(PaymentShowsDifferent));
        OnPropertyChanged(nameof(PaymentMergedEditable));
        OnPropertyChanged(nameof(CollapsedPaymentStatus));
        OnPropertyChanged(nameof(TotalPaid));
        OnPropertyChanged(nameof(FormattedTotalPaid));
    }

    // When a day cell flips to "member" with no chip of its own, copy a chip the participant already
    // uses on another member day. Setting Chip on the (now initialized) cell fires its save callback,
    // so the copied chip persists like any edit. No-op when the cell already has a chip or when no
    // other day carries one — and only acts on a join (IsMember just turned true).
    private void CopyChipOnJoin(RosterDayCellViewModel joined)
    {
        if (!joined.IsMember || !string.IsNullOrWhiteSpace(joined.Chip))
            return;

        var source = Days.FirstOrDefault(d =>
            !ReferenceEquals(d, joined) && d.IsMember && !string.IsNullOrWhiteSpace(d.Chip));
        if (source is not null)
            joined.Chip = source.Chip;
    }

    /// <summary>
    /// Applies the competition's closed-day set to this row: each day cell learns whether it is locked,
    /// and every merged block re-evaluates whether it can still be edited. Called by the page after the
    /// days are loaded and whenever a lock is flipped.
    /// </summary>
    public void ApplyDayLocks(IReadOnlyCollection<Guid> lockedDayIds)
    {
        foreach (var cell in Days)
            cell.IsDayLocked = lockedDayIds.Contains(cell.DayId);

        OnPropertyChanged(nameof(GroupsHaveLockedDay));
        OnPropertyChanged(nameof(LockedGroupDayNumber));
        OnPropertyChanged(nameof(MemberDaysHaveLockedDay));
        OnPropertyChanged(nameof(LockedMemberDayNumber));
        OnPropertyChanged(nameof(MergedLockTooltip));
        OnPropertyChanged(nameof(GroupMergedLockedDay));
        OnPropertyChanged(nameof(MemberMergedLockedDay));

        RaiseGroupAggregates();
        RaiseChipAggregates();
        RaiseStartTimeAggregates();
        RaiseOutOfCompetitionAggregates();
        RaisePaymentAggregates();
        RaiseRaisedFeeAggregates();
        RaiseBonusAggregates();
    }

    private void RaiseGroupAggregates()
    {
        OnPropertyChanged(nameof(CollapsedGroupValue));
        OnPropertyChanged(nameof(CollapsedGroupLabel));
        OnPropertyChanged(nameof(HasDayWithoutGroup));
        OnPropertyChanged(nameof(NoGroupTooltip));
        OnPropertyChanged(nameof(CollapsedGroupTint));
        OnPropertyChanged(nameof(CollapsedGroupTooltip));
        OnPropertyChanged(nameof(GroupShowsInput));
        OnPropertyChanged(nameof(GroupShowsSingle));
        OnPropertyChanged(nameof(GroupShowsDifferent));
        OnPropertyChanged(nameof(GroupSingleSummary));
        OnPropertyChanged(nameof(GroupMergedEditable));
        // The age window is read off each day's group, so a group/membership change can flip the highlight.
        OnPropertyChanged(nameof(BirthDateViolatesAge));
        OnPropertyChanged(nameof(AgeViolationTooltip));
        // So can the chip-capacity flag: the course length comes from each day's group.
        OnPropertyChanged(nameof(ChipTooSmall));
        OnPropertyChanged(nameof(ChipCapacityTooltip));
    }

    private void RaiseChipAggregates()
    {
        OnPropertyChanged(nameof(CollapsedChipValue));
        OnPropertyChanged(nameof(ChipValuesDiffer));
        OnPropertyChanged(nameof(HasAnyChipMember));
        OnPropertyChanged(nameof(ChipShowsInput));
        OnPropertyChanged(nameof(ChipShowsDifferent));
        OnPropertyChanged(nameof(ChipMergedEditable));
        OnPropertyChanged(nameof(ChipTooSmall));
        OnPropertyChanged(nameof(ChipCapacityTooltip));
    }

    /// <summary>
    /// True when on ANY member day the chip is a SportIdent card too small for that day's group course
    /// (<see cref="RosterDayCellViewModel.ChipTooSmall"/>). Drives the amber tint on the collapsed (all-days)
    /// chip cell; the expanded per-day cells read their own day's flag.
    /// </summary>
    public bool ChipTooSmall => Days.Any(d => d.ChipTooSmall);

    /// <summary>Every member day's capacity breach (one line per distinct reason); null when none, which hides the tooltip.</summary>
    public string? ChipCapacityTooltip
    {
        get
        {
            var reasons = Days
                .Select(d => d.ChipCapacityTooltip)
                .Where(r => !string.IsNullOrEmpty(r))
                .Distinct()
                .ToList();
            return reasons.Count == 0 ? null : string.Join(Environment.NewLine, reasons);
        }
    }

    private void RaiseStartTimeAggregates()
    {
        OnPropertyChanged(nameof(CollapsedStartTimeText));
        OnPropertyChanged(nameof(StartTimeValuesDiffer));
        OnPropertyChanged(nameof(StartTimeShowsInput));
        OnPropertyChanged(nameof(StartTimeShowsDifferent));
        OnPropertyChanged(nameof(StartTimeMergedEditable));
    }

    private void RaiseBonusAggregates()
    {
        OnPropertyChanged(nameof(CollapsedBonusValue));
        OnPropertyChanged(nameof(BonusValuesDiffer));
        OnPropertyChanged(nameof(BonusShowsInput));
        OnPropertyChanged(nameof(BonusShowsDifferent));
        OnPropertyChanged(nameof(BonusMergedEditable));
    }

    private void RaiseOutOfCompetitionAggregates()
    {
        OnPropertyChanged(nameof(CollapsedOutOfCompetition));
        OnPropertyChanged(nameof(OutOfCompetitionValuesDiffer));
        OnPropertyChanged(nameof(OutOfCompetitionShowsInput));
        OnPropertyChanged(nameof(OutOfCompetitionShowsDifferent));
        OnPropertyChanged(nameof(OutOfCompetitionMergedEditable));
    }

    private void RaiseRaisedFeeAggregates()
    {
        OnPropertyChanged(nameof(CollapsedRaisedFee));
        OnPropertyChanged(nameof(RaisedFeeValuesDiffer));
        OnPropertyChanged(nameof(RaisedFeeShowsInput));
        OnPropertyChanged(nameof(RaisedFeeShowsDifferent));
        OnPropertyChanged(nameof(RaisedFeeMergedEditable));
    }
}
