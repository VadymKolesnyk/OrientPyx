using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Services;

/// <summary>
/// What changed inside a JSON value of the action log (a settings row: «Налаштування загальнокомандного заліку», монітор,
/// онлайн, жеребкування…), as readable fields: one per changed value, the way to it as a path (property code names,
/// list items by their name, day or code), ids replaced by names, a list of plain values compared as a set (taken out /
/// put in). The UI names the properties and the codes (&lt;c&gt;ActionLog.Json.*&lt;/c&gt;, the pages' own texts).
/// </summary>
internal static partial class ActionLogJsonDiff
{
    // What identifies a list item, in order of preference (property names compared ignoring case); when the first one
    // present in every item repeats (two «Field» columns), the second-level key tells them apart. A list of objects with
    // none is compared by position.
    private static readonly string[] IdentityProperties = ["Id", "Key", "DayId", "GroupId", "Column", "Code", "Path", "Value", "Name"];
    private static readonly string[] SecondaryIdentity = ["Key", "FieldKey"];

    // What a list item is called on screen.
    private static readonly string[] LabelProperties = ["Name", "Title", "Label"];

    // Internal values with nothing to tell the user: ids, format versions, a day's number beside its id — and a password
    // (the MOP server's), never shown.
    private static readonly HashSet<string> HiddenProperties =
        new(StringComparer.OrdinalIgnoreCase) { "Id", "v", "Version", "DayNumber", "Password" };

    /// <summary>
    /// The changes between two JSON values of the field, or null when neither is JSON (an ordinary text). A JSON value the
    /// log cut (an older log kept only its start) gives one field of the shape «змінено».
    /// </summary>
    public static List<ActionLogField>? Diff(string field, string? before, string? after,
        IReadOnlyDictionary<Guid, string> names, IReadOnlyDictionary<Guid, int> dayNumbers)
    {
        if (!LooksLikeJson(before) && !LooksLikeJson(after))
            return null;
        if (!TryParse(before, out var a) || !TryParse(after, out var b))
        {
            var cut = (LooksLikeJson(before) && before!.EndsWith('…')) || (LooksLikeJson(after) && after!.EndsWith('…'));
            return cut ? [new ActionLogField(field, null, null) { Shape = ActionLogFieldShape.Changed }] : null;
        }

        var walker = new Walker(field, names, dayNumbers);
        walker.CollectLabels(a);
        walker.CollectLabels(b);
        walker.Walk([], a, b);
        return walker.Fields;
    }

    private static bool LooksLikeJson(string? text) => text is ['{' or '[', ..];

    private static bool TryParse(string? text, out JsonElement? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text))
            return true;
        try
        {
            using var document = JsonDocument.Parse(text);
            value = document.RootElement.Clone();
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    // A team key of the team standings: a region / club / ДЮСШ id ("N" format) and the team number («…-2»).
    [GeneratedRegex("^([0-9a-fA-F]{32})(?:-([0-9]+))?$")]
    private static partial Regex CompactIdPattern();

    // How a list item reads: its text, and the property whose code the text is (null when it is a name already).
    private readonly record struct ItemName(string Text, string? Of, ActionLogPathKind Kind);

    private sealed class Walker(string field, IReadOnlyDictionary<Guid, string> names, IReadOnlyDictionary<Guid, int> dayNumbers)
    {
        // Items of the value itself that carry an id and a name (a standing referred to by SelectedId).
        private readonly Dictionary<Guid, string> _ownLabels = [];

        public List<ActionLogField> Fields { get; } = [];

        public void CollectLabels(JsonElement? element)
        {
            switch (element?.ValueKind)
            {
                case JsonValueKind.Object:
                    if (Guid.TryParse(Scalar(element.Value, "Id"), out var id) && Label(element.Value) is { } label)
                        _ownLabels[id] = label;
                    foreach (var property in element.Value.EnumerateObject())
                        CollectLabels(property.Value);
                    break;
                case JsonValueKind.Array:
                    foreach (var item in element.Value.EnumerateArray())
                        CollectLabels(item);
                    break;
            }
        }

        public void Walk(List<ActionLogPathPart> path, JsonElement? a, JsonElement? b)
        {
            var ka = KindOf(a);
            var kb = KindOf(b);
            if ((ka == JsonValueKind.Object || kb == JsonValueKind.Object) && ka is JsonValueKind.Object or JsonValueKind.Null
                && kb is JsonValueKind.Object or JsonValueKind.Null)
                Objects(path, a, b);
            else if ((ka == JsonValueKind.Array || kb == JsonValueKind.Array) && ka is JsonValueKind.Array or JsonValueKind.Null
                     && kb is JsonValueKind.Array or JsonValueKind.Null)
                Lists(path, Items(a), Items(b));
            else
                Leaf(path, a, b);
        }

        private void Objects(List<ActionLogPathPart> path, JsonElement? a, JsonElement? b)
        {
            // The new value's order first (how the settings read now), then what only the old one had.
            var properties = new List<string>();
            foreach (var element in new[] { b, a })
            {
                if (KindOf(element) != JsonValueKind.Object)
                    continue;
                foreach (var property in element!.Value.EnumerateObject())
                {
                    if (!properties.Contains(property.Name, StringComparer.Ordinal))
                        properties.Add(property.Name);
                }
            }
            foreach (var name in properties)
            {
                if (HiddenProperties.Contains(name))
                    continue;
                Walk([.. path, new ActionLogPathPart(ActionLogPathKind.Property, name)], Property(a, name), Property(b, name));
            }
        }

        private void Lists(List<ActionLogPathPart> path, List<JsonElement> xs, List<JsonElement> ys)
        {
            var all = xs.Concat(ys).ToList();
            if (all.Count == 0)
                return;
            if (all.TrueForAll(e => e.ValueKind == JsonValueKind.Object))
                ObjectLists(path, xs, ys);
            else
                ValueLists(path, xs.Select(e => Text(e)).ToList(), ys.Select(e => Text(e)).ToList());
        }

        // Plain values: a set — what was taken out and put in; only the order changed — the whole list before and after.
        private void ValueLists(List<ActionLogPathPart> path, List<string?> before, List<string?> after)
        {
            if (before.SequenceEqual(after))
                return;
            var of = LastProperty(path);
            var removed = Without(before, after);
            var added = Without(after, before);
            if (removed.Count == 0 && added.Count == 0)
                AddList(path, ActionLogFieldShape.Value, Readable(before), Readable(after), of);
            else
                AddList(path, ActionLogFieldShape.Set, Readable(removed), Readable(added), of);
        }

        private void ObjectLists(List<ActionLogPathPart> path, List<JsonElement> xs, List<JsonElement> ys)
        {
            var all = xs.Concat(ys).ToList();
            var primary = IdentityProperties.FirstOrDefault(p => all.TrueForAll(e => Scalar(e, p) is { Length: > 0 }));
            if (primary is null)
            {
                for (var i = 0; i < Math.Max(xs.Count, ys.Count); i++)
                {
                    Walk([.. path, new ActionLogPathPart(ActionLogPathKind.Index, (i + 1).ToString(CultureInfo.InvariantCulture))],
                        i < xs.Count ? xs[i] : null, i < ys.Count ? ys[i] : null);
                }
                return;
            }
            string[] keys = Repeats(xs, primary) || Repeats(ys, primary)
                ? [primary, .. SecondaryIdentity.Where(p => !string.Equals(p, primary, StringComparison.OrdinalIgnoreCase))]
                : [primary];
            string Id(JsonElement e) => string.Join("|", keys.Select(k => Scalar(e, k) ?? string.Empty));

            var oldById = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var x in xs)
                oldById.TryAdd(Id(x), x);
            var newIds = ys.Select(Id).ToHashSet(StringComparer.Ordinal);

            var of = default(string);
            List<string> Names(IEnumerable<JsonElement> items) => items.Select(e =>
            {
                var name = NameOf(e, keys);
                of ??= name.Of;
                return name.Text;
            }).ToList();

            var removed = Names(xs.Where(x => !newIds.Contains(Id(x))));
            var added = Names(ys.Where(y => !oldById.ContainsKey(Id(y))));
            if (removed.Count > 0 || added.Count > 0)
                AddList(path, ActionLogFieldShape.Set, removed, added, of);

            var keptBefore = xs.Where(x => newIds.Contains(Id(x))).ToList();
            var keptAfter = ys.Where(y => oldById.ContainsKey(Id(y))).ToList();
            if (!keptBefore.Select(Id).SequenceEqual(keptAfter.Select(Id)))
                AddList(path, ActionLogFieldShape.Value, Names(keptBefore), Names(keptAfter), of);

            foreach (var y in ys)
            {
                if (oldById.TryGetValue(Id(y), out var x))
                    Walk(ItemPath(path, y, keys), x, y);
            }
        }

        private static bool Repeats(List<JsonElement> items, string key) =>
            items.Select(e => Scalar(e, key)).Distinct(StringComparer.Ordinal).Count() < items.Count;

        // An item named by itself (a standing, a day, a group) stands in place of its list; a code follows the list.
        private List<ActionLogPathPart> ItemPath(List<ActionLogPathPart> path, JsonElement item, string[] keys)
        {
            var name = NameOf(item, keys);
            var parent = path.Count > 0 ? path[..^1] : path;
            return name.Of is null
                ? [.. parent, new ActionLogPathPart(name.Kind, name.Text)]
                : [.. path, new ActionLogPathPart(ActionLogPathKind.Name, name.Text, name.Of)];
        }

        // An item reads as its name, else what its id names (a group, a day), else its own key (a field column's
        // «FieldKey»), else the identifying code (a protocol column's number) for the UI to name.
        private ItemName NameOf(JsonElement item, string[] keys)
        {
            if (Label(item) is { } label)
                return new ItemName(label, null, ActionLogPathKind.Name);
            var id = Scalar(item, keys[0]) ?? string.Empty;
            if (Guid.TryParse(id, out var guid))
            {
                if (dayNumbers.TryGetValue(guid, out var day))
                    return new ItemName(day.ToString(CultureInfo.InvariantCulture), null, ActionLogPathKind.Day);
                if (_ownLabels.TryGetValue(guid, out var own) || names.TryGetValue(guid, out own))
                    return new ItemName(own, null, ActionLogPathKind.Name);
            }
            foreach (var key in keys.Skip(1))
            {
                if (Scalar(item, key) is { Length: > 0 } second)
                    return new ItemName(second, key, ActionLogPathKind.Name);
            }
            return new ItemName(id, PropertyName(item, keys[0]) ?? keys[0], ActionLogPathKind.Name);
        }

        private void Leaf(List<ActionLogPathPart> path, JsonElement? a, JsonElement? b)
        {
            var x = Text(a);
            var y = Text(b);
            if (string.Equals(x, y, StringComparison.Ordinal))
                return;
            if (!Readable(x, out var before) || !Readable(y, out var after))
                return; // an id that names nothing (a row long gone): nothing to show
            Fields.Add(new ActionLogField(field, before, after)
            {
                Path = path.ToArray(), Shape = ActionLogFieldShape.Value, ValueOf = LastProperty(path),
            });
        }

        private void AddList(List<ActionLogPathPart> path, ActionLogFieldShape shape, List<string> before, List<string> after, string? of)
        {
            if (before.Count == 0 && after.Count == 0)
                return;
            Fields.Add(new ActionLogField(field, Join(before), Join(after))
            {
                Path = path.ToArray(), Shape = shape, ValueOf = of, BeforeItems = before, AfterItems = after,
            });
        }

        private static string? Join(List<string> items) => items.Count == 0 ? null : string.Join(", ", items);

        private static string? LastProperty(List<ActionLogPathPart> path) =>
            path.LastOrDefault(p => p.Kind == ActionLogPathKind.Property).Value;

        // The readable entries of a list (ids that name nothing and blanks dropped).
        private List<string> Readable(List<string?> items)
        {
            var texts = new List<string>();
            foreach (var item in items)
            {
                if (Readable(item, out var text) && !string.IsNullOrEmpty(text))
                    texts.Add(text);
            }
            return texts;
        }

        // False when the value is an id with no name to show for it.
        private bool Readable(string? value, out string? text)
        {
            text = value;
            if (value is null)
                return true;
            if (Guid.TryParse(value, out var id))
            {
                if (_ownLabels.TryGetValue(id, out var own) || names.TryGetValue(id, out own))
                {
                    text = own;
                    return true;
                }
                if (dayNumbers.TryGetValue(id, out var day))
                {
                    text = day.ToString(CultureInfo.InvariantCulture);
                    return true;
                }
                return false;
            }
            if (CompactIdPattern().Match(value) is { Success: true } match)
            {
                if (!Guid.TryParse(match.Groups[1].Value, out var entity) || !names.TryGetValue(entity, out var name))
                    return false;
                text = match.Groups[2].Success ? name + " " + match.Groups[2].Value : name;
            }
            return true;
        }

        private static string? Label(JsonElement item) =>
            LabelProperties.Select(p => Scalar(item, p)).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));

        private static List<string?> Without(List<string?> from, List<string?> other)
        {
            var left = other.ToList();
            var result = new List<string?>();
            foreach (var item in from)
            {
                if (!left.Remove(item))
                    result.Add(item);
            }
            return result;
        }
    }

    private static JsonValueKind KindOf(JsonElement? element) =>
        element is { ValueKind: not JsonValueKind.Undefined } e ? e.ValueKind : JsonValueKind.Null;

    private static List<JsonElement> Items(JsonElement? element) =>
        KindOf(element) == JsonValueKind.Array ? element!.Value.EnumerateArray().ToList() : [];

    private static JsonElement? Property(JsonElement? element, string name) =>
        KindOf(element) == JsonValueKind.Object && element!.Value.TryGetProperty(name, out var value) ? value : null;

    // The property's name as the JSON writes it («key» of an online column, «Column» of a protocol one).
    private static string? PropertyName(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object
            ? element.EnumerateObject().Select(p => p.Name).FirstOrDefault(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase))
            : null;

    // A property's value as text, its name compared ignoring case (the monitor and online settings write «key», «path»).
    private static string? Scalar(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return null;
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                return Text(property.Value);
        }
        return null;
    }

    // A value as text: a string as it is (blank = none), a number / true / false as written, anything else as JSON.
    private static string? Text(JsonElement? element) => KindOf(element) switch
    {
        JsonValueKind.Null => null,
        JsonValueKind.String => element!.Value.GetString() is { Length: > 0 } s ? s : null,
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => element!.Value.GetRawText(),
    };
}
