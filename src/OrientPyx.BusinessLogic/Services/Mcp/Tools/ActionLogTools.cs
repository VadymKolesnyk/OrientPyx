using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Services.Mcp.Tools;

/// <summary>
/// <c>get_action_log</c>: «Довідка → Журнал дій» — every committed change of the competition's data (who: the machine or
/// «…·mcp» for the assistant, when, what: «було → стало»), newest first, as the page reads it. Read only.
/// </summary>
public sealed class ActionLogTools(McpContext ctx) : IMcpToolHandler
{
    public IReadOnlyCollection<string> Tools { get; } = ["get_action_log"];

    public async Task<object?> InvokeAsync(string tool, McpArgs args, McpCall call, CancellationToken cancellationToken)
    {
        var competition = ctx.ReadCompetition(args);
        var limit = Math.Clamp(args.Int("limit") ?? 100, 1, 500);
        var entity = args.Str("entity")?.Trim();
        var origin = args.Str("origin")?.Trim();
        var day = args.Int("day");
        IReadOnlyList<ActionLogItem> items;
        using (McpContext.Pin(competition, null))
            items = await ctx.Editor.GetActionLogAsync(limit * 4, cancellationToken);

        var rows = items
            .Where(i => string.IsNullOrEmpty(entity) || i.Entity.Contains(entity, StringComparison.OrdinalIgnoreCase)
                || i.Subject.Contains(entity, StringComparison.OrdinalIgnoreCase))
            .Where(i => string.IsNullOrEmpty(origin) || i.Origin.Contains(origin, StringComparison.OrdinalIgnoreCase))
            .Where(i => day is null || i.DayNumber == day)
            .Take(limit)
            .Select(i => new
            {
                at = i.At.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture),
                origin = i.Origin,
                kind = i.Kind.ToString().ToLowerInvariant(),
                entity = i.Entity,
                subject = i.Subject,
                day = i.DayNumber,
                bulk = i.BulkVerb,
                fields = i.Fields.Take(20).Select(f => new
                {
                    name = f.Name,
                    path = f.Path.Count == 0 ? null : string.Join(" > ", f.Path.Select(p => p.Value)),
                    before = f.Before,
                    after = f.After,
                }).ToList(),
            })
            .ToList();
        return new
        {
            competition = competition.Identifier,
            count = rows.Count,
            note = "Newest first; origin is the machine that wrote it ('<station>·mcp' = the assistant, 'local' = a machine outside the network mode). " +
                "Not the same as list_changes (only your own changes this session, with undo).",
            entries = rows,
        };
    }
}
