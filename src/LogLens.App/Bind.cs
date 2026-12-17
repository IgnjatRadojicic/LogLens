using System.Collections;
using LogLens.App.ViewModels;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace LogLens.App;

/// <summary>Small functions for x:Bind: visibility, brushes and fonts chosen from state.</summary>
public static class Bind
{
    public static Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility Collapsed(bool value) => value ? Visibility.Collapsed : Visibility.Visible;

    public static Visibility HasText(string? text) => string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>The "nothing here" hint of a list: shown for an empty list, hidden for none (no group selected).</summary>
    public static Visibility EmptyHint(IEnumerable? list) => list is not null && !list.GetEnumerator().MoveNext() ? Visibility.Visible : Visibility.Collapsed;

    public static Brush Resource(string key) => (Brush)Application.Current.Resources[key];

    public static Brush TabBackground(bool active) => active ? Resource("VsDocumentBrush") : new SolidColorBrush(Microsoft.UI.Colors.Transparent);

    public static Brush TabForeground(bool active) => Resource(active ? "VsTextBrightBrush" : "VsTextDimBrush");

    public static Brush Dim(bool dim) => Resource(dim ? "VsTextDimBrush" : "VsTextBrush");

    public static Windows.UI.Text.FontStyle Italic(bool italic) => italic ? Windows.UI.Text.FontStyle.Italic : Windows.UI.Text.FontStyle.Normal;

    public static Windows.UI.Text.FontWeight Weight(bool bold) => bold ? FontWeights.SemiBold : FontWeights.Normal;

    /// <summary>Status glyphs come from the Filled font, the rest from the Regular font.</summary>
    public static FontFamily IconFont(string glyph) =>
        (FontFamily)Application.Current.Resources[glyph is Icons.StatusError or Icons.StatusWarning or Icons.StatusInfo ? "FluentFilled" : "FluentRegular"];

    public static Brush IconBrush(string glyph) => Resource(glyph switch
    {
        Icons.StatusError => "VsStatusErrorBrush",
        Icons.StatusWarning => "VsStatusWarningBrush",
        Icons.StatusInfo => "VsStatusInfoBrush",
        _ => "VsTextDimBrush",
    });
}

/// <summary>Error Groups' templates: a category folder or a group.</summary>
public sealed partial class TreeTemplateSelector : DataTemplateSelector
{
    public DataTemplate? Category { get; set; }

    public DataTemplate? Group { get; set; }

    protected override DataTemplate? SelectTemplateCore(object item) => item switch
    {
        CategoryNode => Category,
        ViewModels.GroupItem => Group,
        _ => null,
    };

    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container) => SelectTemplateCore(item);
}

/// <summary>The document well's templates: the raw log or a group's explanation.</summary>
public sealed partial class DocumentTemplateSelector : DataTemplateSelector
{
    public DataTemplate? Log { get; set; }

    public DataTemplate? Group { get; set; }

    protected override DataTemplate? SelectTemplateCore(object item) => item switch
    {
        LogDocument => Log,
        GroupDocument => Group,
        _ => null, // no document: nothing drawn
    };

    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container) => SelectTemplateCore(item);
}
