using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace LogLens.App;

/// <summary>
/// A coloured icon (Explain All's green play, Stop's red square) that turns grey while its button or menu item is
/// disabled, as Visual Studio's toolbar icons do. Set <c>local:IconTint.Brush</c> on the icon instead of Foreground.
/// </summary>
public static class IconTint
{
    public static readonly DependencyProperty BrushProperty = DependencyProperty.RegisterAttached(
        "Brush", typeof(Brush), typeof(IconTint), new PropertyMetadata(null, OnBrushChanged));

    private static readonly DependencyProperty OwnerProperty = DependencyProperty.RegisterAttached(
        "Owner", typeof(Control), typeof(IconTint), new PropertyMetadata(null));

    public static Brush? GetBrush(IconElement icon) => (Brush?)icon.GetValue(BrushProperty);

    public static void SetBrush(IconElement icon, Brush? value) => icon.SetValue(BrushProperty, value);

    private static void OnBrushChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is IconElement icon)
        {
            icon.Loaded -= Icon_Loaded;
            icon.Loaded += Icon_Loaded;
            Apply(icon, FindOwner(icon));
        }
    }

    private static void Icon_Loaded(object sender, RoutedEventArgs e)
    {
        var icon = (IconElement)sender;
        var owner = FindOwner(icon);
        if (owner is not null && !ReferenceEquals(icon.GetValue(OwnerProperty), owner))
        {
            icon.SetValue(OwnerProperty, owner); // subscribe once per owner: menus load their items on every open
            owner.IsEnabledChanged += (_, _) => Apply(icon, owner);
        }

        Apply(icon, owner);
    }

    /// <summary>The nearest control above the icon: the button or menu item whose state it follows.</summary>
    private static Control? FindOwner(DependencyObject icon)
    {
        for (var node = VisualTreeHelper.GetParent(icon); node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is Control control)
            {
                return control;
            }
        }

        return null;
    }

    private static void Apply(IconElement icon, Control? owner)
    {
        var enabled = owner?.IsEnabled ?? true;
        icon.Foreground = enabled ? GetBrush(icon) : (Brush)Application.Current.Resources["VsTextDisabledBrush"];
    }
}
