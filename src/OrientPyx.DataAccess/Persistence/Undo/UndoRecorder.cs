using System.Data.Common;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services.Network;
using OrientPyx.BusinessLogic.Services.Undo;
using OrientPyx.DataAccess.Persistence.ActionLog;

namespace OrientPyx.DataAccess.Persistence.Undo;

/// <summary>
/// Journals every row an event-database <c>SaveChanges</c> changes under an undo step (<see cref="UndoScope.Current"/>):
/// its type, key and old/new values, into <see cref="UndoJournal.Shared"/> once the write is committed (at once without
/// a transaction, at <c>Commit</c> inside one; a failed save or a rolled-back / never-committed transaction leaves
/// nothing). A bulk statement (<c>ExecuteUpdate</c> / <c>ExecuteDelete</c>, raw DML) under a step makes the step not
/// undoable — the journal cannot see what it changed. Every committed write, under a step or not, also goes to the
/// competition's action log (<see cref="ActionLogFile"/>, «Довідка → Журнал дій») with the machine that made it; a
/// bulk statement as one «bulk» line. One set of interceptors per process, added by
/// <see cref="EventDbContextFactory"/>; the per-context state lives in a weak table.
/// </summary>
internal static class UndoRecorder
{
    private static readonly ConditionalWeakTable<DbContext, ContextState> States = new();

    /// <summary>Derived columns never journalled: the points-rule copy is recomputed after a revert (EditHistoryService);
    /// the plugin-name copy is refreshed on opening — a name left behind by a revert is harmless.</summary>
    internal static readonly IReadOnlySet<(Type Entity, string Property)> ExcludedColumns = new HashSet<(Type, string)>
    {
        (typeof(CompetitionInfo), nameof(CompetitionInfo.PointsRulesJson)),
        (typeof(CompetitionInfo), nameof(CompetitionInfo.PluginsJson)),
    };

    /// <summary>The journal the recorder writes to (the process-wide one).</summary>
    internal static UndoJournal Journal => UndoJournal.Shared;

    /// <summary>The activity log line writer (set once by DI); null in a bare test.</summary>
    internal static Action<string>? Log { get; set; }

    /// <summary>The name this machine's own writes are logged under (<c>IWorkspaceMode.SelfOrigin</c>, set once by DI).</summary>
    internal static Func<string>? SelfOrigin { get; set; }

    /// <summary>The interceptors to add to every event-database context.</summary>
    internal static readonly IInterceptor[] Interceptors =
    [
        new SaveInterceptor(),
        new TransactionInterceptor(),
        new CommandInterceptor(),
    ];

    /// <summary>Binds a new context to its competition folder (the journal's key).</summary>
    internal static void Attach(DbContext db, string eventFolderPath) => States.AddOrUpdate(db, new ContextState(eventFolderPath));

    /// <summary>Keeps a context's schema migration out of the action log (its statements are no user's change).</summary>
    internal static void SetMigrating(DbContext db, bool migrating)
    {
        if (States.TryGetValue(db, out var state))
            state.Migrating = migrating;
    }

    private sealed class ContextState
    {
        public ContextState(string path) => Path = path;

        public string Path { get; }

        public bool InSaveChanges { get; set; }

        public bool Migrating { get; set; }

        // Null: the write joins no undo step (it still goes to the action log).
        public Guid? CapturingStep { get; set; }

        public string? CapturingOwner { get; set; }

        public string CapturingOrigin { get; set; } = string.Empty;

        public List<UndoEntityChange>? Capturing { get; set; }

        // Saved inside a transaction, waiting for its commit (per transaction object, so a silently disposed one
        // never leaks into a later commit of the same context).
        public List<(DbTransaction Transaction, Guid? Step, string? Owner, string Origin, UndoChangeSet Set)> Pending { get; } = [];
    }

    // ── SaveChanges

    private static void OnSaving(DbContext? db)
    {
        if (db is null || !States.TryGetValue(db, out var state))
            return;
        state.InSaveChanges = true;
        state.Capturing = null;
        db.ChangeTracker.DetectChanges();

        // The undo step, if the write belongs to one. A task that outlived its step (or a write under an already
        // reverted one) is kept out of the step, logged so a missing Suppress shows up in the activity log.
        Guid? undoStep = UndoScope.Current;
        if (undoStep is { } step && (!UndoScope.IsActive(step) || Journal.IsReverted(state.Path, step)))
        {
            if (db.ChangeTracker.HasChanges())
                Log?.Invoke($"Undo: a write under step {step} after the step ended was kept out of it");
            undoStep = null;
        }

        var changes = new List<UndoEntityChange>();
        foreach (var entry in db.ChangeTracker.Entries())
        {
            if (Capture(entry) is { } change)
                changes.Add(change);
        }
        state.Capturing = changes;
        state.CapturingStep = undoStep;
        state.CapturingOwner = undoStep is null ? null : UndoScope.Owner;
        state.CapturingOrigin = CurrentOrigin();
    }

    private static string CurrentOrigin() => DataChangeOrigin.Current ?? SelfOrigin?.Invoke() ?? WorkspaceMode.LocalOrigin;

    private static UndoEntityChange? Capture(EntityEntry entry)
    {
        if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted))
            return null;
        var type = entry.Metadata.ClrType;
        var keyProperties = entry.Metadata.FindPrimaryKey()?.Properties;
        if (keyProperties is null)
            return null;
        var key = keyProperties
            .Select(p => entry.State == EntityState.Deleted ? entry.Property(p.Name).OriginalValue : entry.Property(p.Name).CurrentValue)
            .ToArray();
        if (key.Any(k => k is null))
            return null;

        switch (entry.State)
        {
            case EntityState.Added:
            {
                var change = new UndoEntityChange { EntityType = type, Key = key!, Kind = UndoChangeKind.Added };
                foreach (var property in entry.Properties)
                    change.After[property.Metadata.Name] = property.CurrentValue;
                return change;
            }
            case EntityState.Deleted:
            {
                var change = new UndoEntityChange { EntityType = type, Key = key!, Kind = UndoChangeKind.Deleted };
                foreach (var property in entry.Properties)
                    change.Before[property.Metadata.Name] = property.OriginalValue;
                return change;
            }
            default:
            {
                var change = new UndoEntityChange
                {
                    EntityType = type, Key = key!, Kind = UndoChangeKind.Modified, Context = new(StringComparer.Ordinal),
                };
                foreach (var property in entry.Properties)
                {
                    if (!property.IsModified || ExcludedColumns.Contains((type, property.Metadata.Name)))
                        continue;
                    var before = property.OriginalValue;
                    var after = property.CurrentValue;
                    if (property.Metadata.GetValueComparer().Equals(before, after))
                        continue;
                    change.Before[property.Metadata.Name] = before;
                    change.After[property.Metadata.Name] = after;
                }
                if (change.After.Count == 0)
                    return null;
                foreach (var property in entry.Properties)
                {
                    if (!property.IsModified && IsIdentifying(type, property.Metadata.Name, property.Metadata.ClrType))
                        change.Context![property.Metadata.Name] = property.CurrentValue;
                }
                return change;
            }
        }
    }

    // The values that name a row in the action log when only other columns of it changed.
    private static readonly HashSet<string> IdentifyingNames = new(StringComparer.Ordinal)
    {
        "FullName", "Name", "Number", "Code", "ChipNumber", "Leg", "TeamNumber", "Key", "Label",
    };

    // …and the ones a single table is known by: the start protocol's / draw page's kind, the plugin's discipline, the
    // rental note a chip price applies to.
    private static readonly HashSet<(Type Entity, string Property)> IdentifyingColumns =
    [
        (typeof(StartProtocolSettingsRow), nameof(StartProtocolSettingsRow.Kind)),
        (typeof(DrawSettingsRow), nameof(DrawSettingsRow.Kind)),
        (typeof(PluginSettingsRow), nameof(PluginSettingsRow.DisciplineId)),
        (typeof(ChipPriceOverride), nameof(ChipPriceOverride.Note)),
    ];

    private static bool IsIdentifying(Type entity, string name, Type clrType) =>
        IdentifyingNames.Contains(name)
        || IdentifyingColumns.Contains((entity, name))
        || (name.EndsWith("Id", StringComparison.Ordinal) && (Nullable.GetUnderlyingType(clrType) ?? clrType) == typeof(Guid));

    private static void OnSaved(DbContext? db)
    {
        if (db is null || !States.TryGetValue(db, out var state))
            return;
        state.InSaveChanges = false;
        var captured = state.Capturing;
        state.Capturing = null;
        if (captured is null || captured.Count == 0)
            return;

        var set = new UndoChangeSet(captured);
        var transaction = db.Database.CurrentTransaction?.GetDbTransaction();
        if (transaction is null)
            Commit(state.Path, state.CapturingStep, state.CapturingOwner, state.CapturingOrigin, set);
        else
            state.Pending.Add((transaction, state.CapturingStep, state.CapturingOwner, state.CapturingOrigin, set));
    }

    // A committed write: into its undo step (if any) and the action log.
    private static void Commit(string path, Guid? step, string? owner, string origin, UndoChangeSet set)
    {
        if (step is { } id)
            Journal.Append(path, id, owner, set);
        ActionLogFile.Append(path, ToLogEntry(origin, set));
    }

    private static ActionLogEntry ToLogEntry(string origin, UndoChangeSet set)
    {
        var entry = new ActionLogEntry { At = DateTimeOffset.Now, Origin = origin, Total = set.Changes.Count };
        foreach (var change in set.Changes.Take(ActionLogFile.MaxChangesPerEntry))
        {
            var row = new ActionLogChange
            {
                Entity = change.EntityType.Name,
                Key = string.Join("|", change.Key.Select(ActionLogFile.Format)),
                Kind = change.Kind switch
                {
                    UndoChangeKind.Added => ActionLogChangeKind.Added,
                    UndoChangeKind.Deleted => ActionLogChangeKind.Deleted,
                    _ => ActionLogChangeKind.Modified,
                },
            };
            Copy(change.EntityType, change.Before, row.Before, skipEmpty: change.Kind != UndoChangeKind.Modified);
            Copy(change.EntityType, change.After, row.After, skipEmpty: change.Kind != UndoChangeKind.Modified);
            if (change.Context is { } context)
                Copy(change.EntityType, context, row.Context, skipEmpty: true);
            entry.Changes.Add(row);
        }
        return entry;
    }

    private static void Copy(Type entity, Dictionary<string, object?> from, Dictionary<string, string?> to, bool skipEmpty)
    {
        foreach (var (name, value) in from)
        {
            if (ExcludedColumns.Contains((entity, name)))
                continue;
            var text = ActionLogFile.Format(value);
            if (skipEmpty && (string.IsNullOrEmpty(text) || name == "CreatedAt"))
                continue;
            to[name] = text;
        }
    }

    private static void OnSaveFailed(DbContext? db)
    {
        if (db is null || !States.TryGetValue(db, out var state))
            return;
        state.InSaveChanges = false;
        state.Capturing = null;
    }

    // ── Transactions

    private static void OnCommitted(DbContext? db, DbTransaction transaction)
    {
        if (db is null || !States.TryGetValue(db, out var state) || state.Pending.Count == 0)
            return;
        foreach (var pending in state.Pending.Where(p => ReferenceEquals(p.Transaction, transaction)).ToList())
        {
            Commit(state.Path, pending.Step, pending.Owner, pending.Origin, pending.Set);
            state.Pending.Remove(pending);
        }
    }

    private static void OnRolledBack(DbContext? db, DbTransaction transaction)
    {
        if (db is null || !States.TryGetValue(db, out var state) || state.Pending.Count == 0)
            return;
        state.Pending.RemoveAll(p => ReferenceEquals(p.Transaction, transaction));
    }

    // ── Bulk statements

    private static void OnCommand(DbContext? db, DbCommand command)
    {
        if (db is null || !States.TryGetValue(db, out var state) || state.InSaveChanges || state.Migrating)
            return;
        if (!IsDataChange(command.CommandText))
            return;
        LogBulk(db, state, command.CommandText);
        if (UndoScope.Current is not { } step || !UndoScope.IsActive(step))
            return;
        Journal.MarkNotUndoable(state.Path, step, UndoScope.Owner);
        Log?.Invoke($"Undo: step {step} made a bulk write the journal cannot see — it cannot be undone");
    }

    private static readonly System.Text.RegularExpressions.Regex BulkTarget = new(
        @"^\s*(?:--[^\n]*\n\s*)*(INSERT|UPDATE|DELETE|REPLACE)\b(?:\s+OR\s+\w+)?(?:\s+INTO|\s+FROM)?\s+""?([A-Za-z0-9_]+)""?",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    // A bulk statement as one action-log line: its verb and the entity of its table (EF's own tables are skipped).
    private static void LogBulk(DbContext db, ContextState state, string sql)
    {
        var match = BulkTarget.Match(sql);
        if (!match.Success)
            return;
        var table = match.Groups[2].Value;
        if (table.StartsWith("__", StringComparison.Ordinal) || table.StartsWith("ef_", StringComparison.OrdinalIgnoreCase))
            return;
        var entity = db.Model.GetEntityTypes()
            .FirstOrDefault(t => string.Equals(t.GetTableName(), table, StringComparison.OrdinalIgnoreCase))?.ClrType.Name ?? table;
        var entry = new ActionLogEntry { At = DateTimeOffset.Now, Origin = CurrentOrigin(), Total = 1 };
        entry.Changes.Add(new ActionLogChange
        {
            Entity = entity, Key = match.Groups[1].Value.ToUpperInvariant(), Kind = ActionLogChangeKind.Bulk,
        });
        ActionLogFile.Append(state.Path, entry);
    }

    internal static bool IsDataChange(string? sql)
    {
        if (string.IsNullOrEmpty(sql))
            return false;
        var text = sql.AsSpan().TrimStart();
        // Skip leading line comments (EF tags) before the statement keyword.
        while (text.StartsWith("--"))
        {
            var end = text.IndexOf('\n');
            if (end < 0)
                return false;
            text = text[(end + 1)..].TrimStart();
        }
        return text.StartsWith("INSERT", StringComparison.OrdinalIgnoreCase)
               || text.StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase)
               || text.StartsWith("DELETE", StringComparison.OrdinalIgnoreCase)
               || text.StartsWith("REPLACE", StringComparison.OrdinalIgnoreCase);
    }

    // ── The EF hooks

    private sealed class SaveInterceptor : SaveChangesInterceptor
    {
        public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
        {
            OnSaving(eventData.Context);
            return result;
        }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            OnSaving(eventData.Context);
            return ValueTask.FromResult(result);
        }

        public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
        {
            OnSaved(eventData.Context);
            return result;
        }

        public override ValueTask<int> SavedChangesAsync(
            SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            OnSaved(eventData.Context);
            return ValueTask.FromResult(result);
        }

        public override void SaveChangesFailed(DbContextErrorEventData eventData) => OnSaveFailed(eventData.Context);

        public override Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
        {
            OnSaveFailed(eventData.Context);
            return Task.CompletedTask;
        }

        public override void SaveChangesCanceled(DbContextEventData eventData) => OnSaveFailed(eventData.Context);

        public override Task SaveChangesCanceledAsync(DbContextEventData eventData, CancellationToken cancellationToken = default)
        {
            OnSaveFailed(eventData.Context);
            return Task.CompletedTask;
        }
    }

    private sealed class TransactionInterceptor : DbTransactionInterceptor
    {
        public override void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData)
            => OnCommitted(eventData.Context, transaction);

        public override Task TransactionCommittedAsync(
            DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            OnCommitted(eventData.Context, transaction);
            return Task.CompletedTask;
        }

        public override void TransactionRolledBack(DbTransaction transaction, TransactionEndEventData eventData)
            => OnRolledBack(eventData.Context, transaction);

        public override Task TransactionRolledBackAsync(
            DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            OnRolledBack(eventData.Context, transaction);
            return Task.CompletedTask;
        }

        public override void TransactionFailed(DbTransaction transaction, TransactionErrorEventData eventData)
            => OnRolledBack(eventData.Context, transaction);

        public override Task TransactionFailedAsync(
            DbTransaction transaction, TransactionErrorEventData eventData, CancellationToken cancellationToken = default)
        {
            OnRolledBack(eventData.Context, transaction);
            return Task.CompletedTask;
        }
    }

    private sealed class CommandInterceptor : DbCommandInterceptor
    {
        public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
        {
            OnCommand(eventData.Context, command);
            return result;
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            OnCommand(eventData.Context, command);
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            OnCommand(eventData.Context, command);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            OnCommand(eventData.Context, command);
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
        {
            OnCommand(eventData.Context, command);
            return result;
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
        {
            OnCommand(eventData.Context, command);
            return ValueTask.FromResult(result);
        }
    }
}
