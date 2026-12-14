using Re.Product;

namespace Re.GameKit;

/// <summary>Deterministic topological load ordering. Input order is the stable tie-break within a
/// tier; masters, after/before and forced edges produce the same order on every call. A missing
/// forced reference, an incompatibility or a cycle is a typed conflict, never a silently dropped
/// entry. Soft after/before references to absent entries are warnings; the returned order always
/// contains every active entry so a caller that chooses to write a forced order has a full list.</summary>
public static class ContentSortPlanner
{
    /// <summary>Plans one order and reports every conflict. Disabled entries are omitted.</summary>
    public static ContentSortPlan Plan(
        string instanceId,
        IReadOnlyList<ContentSortEntry> entries)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        ArgumentNullException.ThrowIfNull(entries);
        var conflicts = new List<ContentSortConflict>();
        var warnings = new List<string>();
        var byId = new Dictionary<string, int>(StringComparer.Ordinal);
        var active = new List<(ContentSortEntry Entry, int Index)>();
        for (var index = 0; index < entries.Count; index++)
        {
            var entry = entries[index];
            if (string.IsNullOrWhiteSpace(entry.Id))
            {
                warnings.Add("A disabled or unnamed entry was skipped.");
                continue;
            }
            if (!entry.Enabled)
                continue;
            if (!byId.TryAdd(entry.Id, index))
            {
                conflicts.Add(new ContentSortConflict(
                    ContentSortConflictKinds.Duplicate,
                    [entry.Id],
                    $"Two active entries claim '{entry.Id}'."));
            }
            else
            {
                active.Add((entry, index));
            }
        }

        var edges = active.ToDictionary(
            item => item.Entry.Id,
            _ => new HashSet<string>(StringComparer.Ordinal),
            StringComparer.Ordinal);
        var indegree = active.ToDictionary(
            item => item.Entry.Id,
            _ => 0,
            StringComparer.Ordinal);
        var tierById = active.ToDictionary(
            item => item.Entry.Id,
            item => item.Entry.Tier,
            StringComparer.Ordinal);
        foreach (var (entry, _) in active)
        {
            AddMasterEdges(entry.Id, entry.Masters);
            AddAfterEdges(entry.Id, entry.After, "after", hard: false);
            AddAfterEdges(entry.Id, entry.ForceAfter, "forced after", hard: true);
            AddBeforeEdges(entry.Id, entry.Before, "before", hard: false);
            AddBeforeEdges(entry.Id, entry.ForceBefore, "forced before", hard: true);
        }

        var incompatibilities = new HashSet<(string First, string Second)>();
        foreach (var (entry, _) in active)
        {
            foreach (var other in entry.IncompatibleWith ?? [])
            {
                if (string.IsNullOrWhiteSpace(other)
                    || string.Equals(other, entry.Id, StringComparison.Ordinal)
                    || !byId.ContainsKey(other))
                {
                    continue;
                }
                var first = string.CompareOrdinal(entry.Id, other) <= 0 ? entry.Id : other;
                var second = string.Equals(first, entry.Id, StringComparison.Ordinal)
                    ? other
                    : entry.Id;
                incompatibilities.Add((first, second));
            }
        }
        foreach (var (first, second) in incompatibilities
            .OrderBy(pair => pair.First, StringComparer.Ordinal)
            .ThenBy(pair => pair.Second, StringComparer.Ordinal))
        {
            conflicts.Add(new ContentSortConflict(
                ContentSortConflictKinds.Incompatible,
                [first, second],
                $"'{first}' and '{second}' are incompatible and cannot both be active."));
        }

        var order = new List<string>(active.Count);
        var ready = new SortedSet<(int Tier, int Index, string Id)>(
            Comparer<(int Tier, int Index, string Id)>.Create((left, right) =>
            {
                var byTier = left.Tier.CompareTo(right.Tier);
                if (byTier != 0)
                    return byTier;
                var byIndex = left.Index.CompareTo(right.Index);
                return byIndex != 0
                    ? byIndex
                    : string.CompareOrdinal(left.Id, right.Id);
            }));
        foreach (var (entry, index) in active)
        {
            if (indegree[entry.Id] == 0)
                ready.Add((entry.Tier, index, entry.Id));
        }
        while (ready.Count > 0)
        {
            var (_, _, id) = ready.Min;
            ready.Remove(ready.Min);
            order.Add(id);
            foreach (var next in edges[id])
            {
                indegree[next]--;
                if (indegree[next] == 0)
                    ready.Add((tierById[next], byId[next], next));
            }
        }

        if (order.Count != active.Count)
        {
            var emitted = new HashSet<string>(order, StringComparer.Ordinal);
            var remaining = active
                .Where(item => !emitted.Contains(item.Entry.Id))
                .ToArray();
            var cycle = remaining
                .Select(item => item.Entry.Id)
                .ToArray();
            conflicts.Add(new ContentSortConflict(
                ContentSortConflictKinds.Cycle,
                cycle,
                $"The load-order constraints form a cycle among {string.Join(", ", cycle)}."));
            foreach (var item in remaining
                .OrderBy(item => item.Entry.Tier)
                .ThenBy(item => item.Index)
                .ThenBy(item => item.Entry.Id, StringComparer.Ordinal))
            {
                order.Add(item.Entry.Id);
            }
        }

        return new ContentSortPlan(
            instanceId,
            order,
            conflicts,
            warnings);

        void AddMasterEdges(string id, IReadOnlyList<string>? references)
        {
            foreach (var reference in references ?? [])
            {
                if (string.IsNullOrWhiteSpace(reference) || !byId.ContainsKey(reference))
                {
                    conflicts.Add(new ContentSortConflict(
                        ContentSortConflictKinds.MissingMaster,
                        [id, reference ?? string.Empty],
                        $"'{id}' requires missing master '{reference}'."));
                    continue;
                }
                AddEdge(reference, id);
            }
        }

        void AddAfterEdges(
            string id,
            IReadOnlyList<string>? references,
            string kind,
            bool hard)
        {
            foreach (var reference in references ?? [])
            {
                if (string.IsNullOrWhiteSpace(reference) || !byId.ContainsKey(reference))
                {
                    var message = hard
                        ? $"'{id}' has a {kind} reference to missing '{reference}'."
                        : $"'{id}' has a missing {kind} reference '{reference}'.";
                    if (hard)
                    {
                        conflicts.Add(new ContentSortConflict(
                            ContentSortConflictKinds.MissingReference,
                            [id, reference ?? string.Empty],
                            message));
                    }
                    else
                    {
                        warnings.Add(message);
                    }
                    continue;
                }
                AddEdge(reference, id);
            }
        }

        void AddBeforeEdges(
            string id,
            IReadOnlyList<string>? references,
            string kind,
            bool hard)
        {
            foreach (var reference in references ?? [])
            {
                if (string.IsNullOrWhiteSpace(reference) || !byId.ContainsKey(reference))
                {
                    var message = hard
                        ? $"'{id}' has a {kind} reference to missing '{reference}'."
                        : $"'{id}' has a missing {kind} reference '{reference}'.";
                    if (hard)
                    {
                        conflicts.Add(new ContentSortConflict(
                            ContentSortConflictKinds.MissingReference,
                            [id, reference ?? string.Empty],
                            message));
                    }
                    else
                    {
                        warnings.Add(message);
                    }
                    continue;
                }
                AddEdge(id, reference);
            }
        }

        void AddEdge(string before, string after)
        {
            if (before == after || !edges[before].Add(after))
                return;
            indegree[after]++;
        }
    }
}
