using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using LogLens.AI.Explaining;

namespace LogLens.App.ViewModels;

/// <summary>
/// A folder in Error Groups: one of the model's categories, or the folder of groups the model has not placed yet.
/// The groups inside keep the CLI's rank. Rebuilt on every change; the view model carries the expanded state over.
/// </summary>
public sealed partial class CategoryNode(string? category, IEnumerable<GroupItem> groups) : ObservableObject
{
    public string? Category { get; } = category;

    public ObservableCollection<GroupItem> Groups { get; } = [.. groups.OrderBy(g => g.Number)];

    /// <summary>The unplaced folder reads "Explaining…" while the queue runs.</summary>
    public bool Running { get; init; }

    [ObservableProperty]
    public partial bool IsExpanded { get; set; } = true;

    public string Name => Category ?? (Running ? "Explaining…" : "Not explained");

    public string Glyph => Icons.Category(Category);

    public int EventCount => Groups.Sum(g => g.Group.Count);

    public string CountText => Groups.Count.ToString(System.Globalization.CultureInfo.CurrentCulture);

    public string ToolTip => $"{(Groups.Count == 1 ? "1 group" : $"{Groups.Count} groups")}, {EventCount:N0} events";

    /// <summary>Folder order: most severe explanation first, then most events; the unplaced folder last.</summary>
    public static IReadOnlyList<CategoryNode> Build(IEnumerable<GroupItem> groups, bool running)
    {
        var placed = groups
            .GroupBy(g => g.Category)
            .Select(set => new CategoryNode(set.Key, set) { Running = running })
            .ToList();

        return
        [
            .. placed
                .Where(node => node.Category is not null)
                .OrderByDescending(node => node.Groups.Max(g => g.Explanation?.Severity ?? ProblemSeverity.Unknown))
                .ThenByDescending(node => node.EventCount)
                .ThenBy(node => node.Category, StringComparer.Ordinal),
            .. placed.Where(node => node.Category is null),
        ];
    }
}
