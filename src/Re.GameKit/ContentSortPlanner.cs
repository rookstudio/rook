using Re.Product;

namespace Re.GameKit;

/// <summary>Deterministic topological load ordering. Input order is the stable tie-break; masters
/// and after/before edges produce the same order on every call. A missing reference or a cycle is
/// a typed conflict, never a silently dropped entry.</summary>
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
        var active = new List<ContentSortEntry>();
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
                active.Add(entry);
            }
        }

        var edges = active.ToDictionary(
            entry => entry.Id,
            _ => new HashSet<string>(StringComparer.Ordinal),
            StringComparer.Ordinal);
        var indegree = active.ToDictionary(
            entry => entry.Id,
            _ => 0,
            StringComparer.Ordinal);
        foreach (var entry in active)
        {
            AddEdges(entry.Id, entry.Masters, "master");
            AddEdges(entry.Id, entry.After, "after");
            foreach (var before in entry.Before ?? [])
            {
                if (string.IsNullOrWhiteSpace(before) || !byId.ContainsKey(before))
                {
                    conflicts.Add(new ContentSortConflict(
                        ContentSortConflictKinds.MissingReference,
                        [entry.Id, before ?? string.Empty],
                        $"'{entry.Id}' must load before missing '{before}'."));
                    continue;
                }
                AddEdge(entry.Id, before);
            }
        }

        var order = new List<string>(active.Count);
        var ready = new SortedSet<(int Index, string Id)>(
            Comparer<(int Index, string Id)>.Create((left, right) =>
            {
                var byIndex = left.Index.CompareTo(right.Index);
                return byIndex != 0
                    ? byIndex
                    : string.CompareOrdinal(left.Id, right.Id);
            }));
        foreach (var entry in active)
        {
            if (indegree[entry.Id] == 0)
                ready.Add((byId[entry.Id], entry.Id));
        }
        while (ready.Count > 0)
        {
            var (_, id) = ready.Min;
            ready.Remove(ready.Min);
            order.Add(id);
            foreach (var next in edges[id].OrderBy(value => byId[value]))
            {
                indegree[next]--;
                if (indegree[next] == 0)
                    ready.Add((byId[next], next));
            }
        }

        if (order.Count != active.Count)
        {
            var cycle = active
                .Where(entry => !order.Contains(entry.Id, StringComparer.Ordinal))
                .Select(entry => entry.Id)
                .ToArray();
            conflicts.Add(new ContentSortConflict(
                ContentSortConflictKinds.Cycle,
                cycle,
                $"The load-order constraints form a cycle among {string.Join(", ", cycle)}."));
        }

        return new ContentSortPlan(
            instanceId,
            order,
            conflicts,
            warnings);

        void AddEdges(string id, IReadOnlyList<string>? references, string kind)
        {
            foreach (var reference in references ?? [])
            {
                if (string.IsNullOrWhiteSpace(reference) || !byId.ContainsKey(reference))
                {
                    conflicts.Add(new ContentSortConflict(
                        kind == "master"
                            ? ContentSortConflictKinds.MissingMaster
                            : ContentSortConflictKinds.MissingReference,
                        [id, reference ?? string.Empty],
                        $"'{id}' requires missing {kind} '{reference}'."));
                    continue;
                }
                AddEdge(reference, id);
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
