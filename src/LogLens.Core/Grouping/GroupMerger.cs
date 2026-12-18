namespace LogLens.Core.Grouping;

/// <summary>Where a merged group was seen: one entry per log that has it.</summary>
public sealed record GroupSource(string File, int Count, int FirstLine, int LastLine);

/// <summary>
/// One problem across all the logs given. <see cref="Group"/> is the first log's group with the counts, times and
/// lists of the others added, so the model sees the whole picture; its lines are the first log's.
/// </summary>
/// <param name="Number">1-based position in the ranked list: what the CLI's <c>--group</c> takes.</param>
public sealed record MergedGroup(int Number, ErrorGroup Group, IReadOnlyList<GroupSource> Sources);

/// <summary>Merges the groups of several logs by <see cref="Fingerprint"/>, so one problem is one row.</summary>
public static class GroupMerger
{
    /// <summary>The most messages a group keeps, as the grouper does.</summary>
    public const int MaxMessages = 3;

    /// <summary>
    /// One log keeps the grouper's order. Several logs are sorted the grouper's way: most severe, then most frequent,
    /// then first seen, then the order they were found in.
    /// </summary>
    /// <param name="files">Each log's name, as the report shows it, and what was found in it.</param>
    public static IReadOnlyList<MergedGroup> Merge(IReadOnlyList<(string Name, LogAnalysis Analysis)> files)
    {
        var parts = new Dictionary<Fingerprint, List<(string File, ErrorGroup Group)>>();
        var order = new List<Fingerprint>();
        foreach (var file in files)
        {
            foreach (var group in file.Analysis.Grouping.Groups)
            {
                if (!parts.TryGetValue(group.Fingerprint, out var list))
                {
                    parts[group.Fingerprint] = list = [];
                    order.Add(group.Fingerprint);
                }

                list.Add((file.Name, group));
            }
        }

        var merged = order.Select(fingerprint => Combine(parts[fingerprint]));
        if (files.Count > 1)
        {
            merged = merged
                .Select((group, index) => (group, index))
                .OrderByDescending(x => x.group.Group.HighestLevel.HasValue ? (int)x.group.Group.HighestLevel.Value : -1)
                .ThenByDescending(x => x.group.Group.Count)
                .ThenBy(x => x.group.Group.FirstSeen ?? DateTimeOffset.MaxValue)
                .ThenBy(x => x.index)
                .Select(x => x.group);
        }

        return [.. merged.Select((group, index) => group with { Number = index + 1 })];
    }

    private static MergedGroup Combine(List<(string File, ErrorGroup Group)> parts)
    {
        var sources = parts.Select(p => new GroupSource(p.File, p.Group.Count, p.Group.FirstLine, p.Group.LastLine)).ToList();
        if (parts.Count == 1)
        {
            return new MergedGroup(0, parts[0].Group, sources);
        }

        var groups = parts.Select(p => p.Group).ToList();
        var merged = groups[0] with
        {
            Count = groups.Sum(g => g.Count),
            HighestLevel = groups.Max(g => g.HighestLevel),
            FirstSeen = groups.Min(g => g.FirstSeen),
            LastSeen = groups.Max(g => g.LastSeen),
            Categories = [.. groups.SelectMany(g => g.Categories).Distinct(StringComparer.Ordinal)],
            Messages = [.. groups.SelectMany(g => g.Messages).DistinctBy(message => MessageNormalizer.Normalize(message)).Take(MaxMessages)],
            Facts = [.. groups.SelectMany(g => g.Facts).Distinct(StringComparer.Ordinal)],
            Hints = [.. groups.SelectMany(g => g.Hints).Distinct(StringComparer.Ordinal)],
            DuplicatesSkipped = groups.Sum(g => g.DuplicatesSkipped),
            Places = [.. groups.SelectMany(g => g.Places).Distinct(StringComparer.Ordinal).Take(ErrorGroup.MaxPlaces)],
        };
        return new MergedGroup(0, merged, sources);
    }
}
