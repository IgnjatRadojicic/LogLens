using CommunityToolkit.Mvvm.ComponentModel;

namespace LogLens.App.ViewModels;

/// <summary>A tab in the document well: the raw log, or one group's explanation.</summary>
public abstract partial class DocumentItem : ObservableObject
{
    public abstract string Title { get; }

    public abstract string Glyph { get; }

    /// <summary>Visual Studio's preview tab: opened by a single click, replaced by the next one, kept by a double click.</summary>
    [ObservableProperty]
    public partial bool IsPreview { get; set; }

    [ObservableProperty]
    public partial bool IsActive { get; set; }
}

/// <summary>One line of the raw log, 1-based like the line numbers in Core.</summary>
public sealed record LogLine(int Number, string Text);

/// <summary>The log as it was read, with line numbers; <see cref="TargetLine"/> scrolls it.</summary>
public sealed partial class LogDocument(string name, IReadOnlyList<LogLine> lines) : DocumentItem
{
    public override string Title => name;

    public override string Glyph => Icons.Log;

    public IReadOnlyList<LogLine> Lines { get; } = lines;

    /// <summary>The line to scroll to and mark; the view reacts to changes.</summary>
    [ObservableProperty]
    public partial int TargetLine { get; set; }
}

/// <summary>One group's explanation.</summary>
public sealed class GroupDocument(GroupItem group) : DocumentItem
{
    public GroupItem Group { get; } = group;

    public override string Title => Group.TypeName;

    public override string Glyph => Group.LevelGlyph;
}
