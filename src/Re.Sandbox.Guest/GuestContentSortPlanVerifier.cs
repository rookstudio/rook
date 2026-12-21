using Re.Product;

namespace Re.Sandbox.Guest;

/// <summary>Verifies that a guest-supplied content-sort plan actually accounts for the hard
/// constraints in the request. Shape, membership, duplicate-id and bounded-message checks run in
/// the caller first; this verifier covers ordering edges and required conflict reporting so a
/// provider cannot return <c>CanApply == true</c> with an unsafe order or omit a mandatory
/// conflict.</summary>
internal static class GuestContentSortPlanVerifier
{
    internal static string? FindViolation(
        ContentSortProviderRequest request,
        ContentSortPlan plan)
    {
        var active = new Dictionary<string, ContentSortEntry>(StringComparer.Ordinal);
        var activeEntries = new List<ContentSortEntry>();
        var duplicates = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in request.Entries)
        {
            if (entry is null || !entry.Enabled || string.IsNullOrWhiteSpace(entry.Id))
                continue;
            if (!active.TryAdd(entry.Id, entry))
            {
                duplicates.Add(entry.Id);
                continue;
            }
            activeEntries.Add(entry);
        }

        var required = new List<(string Kind, string[] Ids)>();
        foreach (var id in duplicates)
            required.Add((ContentSortConflictKinds.Duplicate, [id]));

        var edges = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var indegree = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var entry in activeEntries)
        {
            edges[entry.Id] = new HashSet<string>(StringComparer.Ordinal);
            indegree[entry.Id] = 0;
        }

        void AddEdge(string before, string after)
        {
            if (string.Equals(before, after, StringComparison.Ordinal)
                || !edges.TryGetValue(before, out var outgoing)
                || !edges.ContainsKey(after)
                || !outgoing.Add(after))
            {
                return;
            }
            indegree[after]++;
        }

        var incompatibilities = new HashSet<(string First, string Second)>();
        foreach (var entry in activeEntries)
        {
            foreach (var reference in entry.Masters ?? [])
            {
                if (string.IsNullOrWhiteSpace(reference) || !active.ContainsKey(reference))
                {
                    required.Add((
                        ContentSortConflictKinds.MissingMaster,
                        [entry.Id, reference ?? string.Empty]));
                    continue;
                }
                AddEdge(reference, entry.Id);
            }

            foreach (var reference in entry.After ?? [])
            {
                if (!string.IsNullOrWhiteSpace(reference) && active.ContainsKey(reference))
                    AddEdge(reference, entry.Id);
            }

            foreach (var reference in entry.Before ?? [])
            {
                if (!string.IsNullOrWhiteSpace(reference) && active.ContainsKey(reference))
                    AddEdge(entry.Id, reference);
            }

            foreach (var reference in entry.ForceAfter ?? [])
            {
                if (string.IsNullOrWhiteSpace(reference) || !active.ContainsKey(reference))
                {
                    required.Add((
                        ContentSortConflictKinds.MissingReference,
                        [entry.Id, reference ?? string.Empty]));
                    continue;
                }
                AddEdge(reference, entry.Id);
            }

            foreach (var reference in entry.ForceBefore ?? [])
            {
                if (string.IsNullOrWhiteSpace(reference) || !active.ContainsKey(reference))
                {
                    required.Add((
                        ContentSortConflictKinds.MissingReference,
                        [entry.Id, reference ?? string.Empty]));
                    continue;
                }
                AddEdge(entry.Id, reference);
            }

            foreach (var other in entry.IncompatibleWith ?? [])
            {
                if (string.IsNullOrWhiteSpace(other)
                    || string.Equals(other, entry.Id, StringComparison.Ordinal)
                    || !active.ContainsKey(other))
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
            required.Add((ContentSortConflictKinds.Incompatible, [first, second]));
        }

        var ready = new Queue<string>(
            activeEntries.Select(entry => entry.Id).Where(id => indegree[id] == 0));
        var processed = 0;
        while (ready.Count > 0)
        {
            var current = ready.Dequeue();
            processed++;
            foreach (var next in edges[current])
            {
                indegree[next]--;
                if (indegree[next] == 0)
                    ready.Enqueue(next);
            }
        }
        var hasCycle = processed != activeEntries.Count;

        foreach (var (kind, ids) in required)
        {
            var reported = plan.Conflicts.Any(conflict =>
                string.Equals(conflict.Kind, kind, StringComparison.Ordinal)
                && conflict.EntryIds.SequenceEqual(ids, StringComparer.Ordinal));
            if (!reported)
            {
                return $"The content-sort plan does not report the required '{kind}' conflict "
                    + "for the request constraints.";
            }
        }

        if (hasCycle)
        {
            var reportedCycle = plan.Conflicts.Any(conflict =>
                string.Equals(conflict.Kind, ContentSortConflictKinds.Cycle, StringComparison.Ordinal)
                && conflict.EntryIds.Count > 0);
            if (!reportedCycle)
            {
                return "The content-sort plan does not report the required cycle conflict.";
            }
            return null;
        }

        var positions = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var index = 0; index < plan.Order.Count; index++)
            positions[plan.Order[index]] = index;
        foreach (var (before, outgoing) in edges)
        {
            foreach (var after in outgoing)
            {
                if (positions[before] >= positions[after])
                {
                    return $"The content-sort plan order places '{after}' before required "
                        + $"predecessor '{before}'.";
                }
            }
        }

        return null;
    }
}
