using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DiskInventory;

/// Petites briques d'interface communes.
internal static class Ui
{
    public static readonly Brush Warning = Brushes.DarkOrange;
    private static readonly FontFamily Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    public static TextBlock Text(string text, double size = 0, bool bold = false, bool secondary = false,
        Brush? color = null, bool wrap = true)
    {
        var block = new TextBlock
        {
            Text = text, VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
        };
        if (size > 0) block.FontSize = size;
        if (bold) block.FontWeight = FontWeights.SemiBold;
        if (secondary) block.Opacity = 0.65;
        if (color != null) block.Foreground = color;
        return block;
    }

    public static TextBlock Icon(string glyph) => new()
    {
        Text = glyph, FontFamily = Icons, FontSize = 15, VerticalAlignment = VerticalAlignment.Center,
    };

    public static Button Button(string title, Action action, string? glyph = null, string? tip = null)
    {
        // Avec un pictogramme, le titre passe en infobulle.
        var button = new Button
        {
            Content = glyph == null ? title : Icon(glyph), ToolTip = tip ?? (glyph == null ? null : title),
            Margin = new Thickness(3, 0, 3, 0), VerticalAlignment = VerticalAlignment.Center,
        };
        System.Windows.Automation.AutomationProperties.SetName(button, title);
        ToolTipService.SetShowOnDisabled(button, true);
        button.Click += (_, _) => action();
        return button;
    }

    public static StackPanel Row(params UIElement[] children) => Stack(Orientation.Horizontal, children);
    public static StackPanel Column(params UIElement[] children) => Stack(Orientation.Vertical, children);

    private static StackPanel Stack(Orientation orientation, UIElement[] children)
    {
        var panel = new StackPanel { Orientation = orientation };
        foreach (var child in children) panel.Children.Add(child);
        return panel;
    }

    /// Titre à gauche, boutons à droite ; les boutons passent dessous si la place manque.
    public static DockPanel Split(UIElement left, params UIElement[] right)
    {
        var panel = new DockPanel();
        var buttons = Row(right);
        DockPanel.SetDock(buttons, Dock.Right);
        panel.Children.Add(buttons);
        panel.Children.Add(left);
        return panel;
    }

    /// La dernière ligne prend toute la place restante.
    public static Grid Fill(params UIElement[] rows)
    {
        var grid = new Grid();
        for (var i = 0; i < rows.Length; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition
            {
                Height = i == rows.Length - 1 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto,
            });
            Grid.SetRow(rows[i], i);
            grid.Children.Add(rows[i]);
        }
        return grid;
    }

    public static Border Card(UIElement content)
    {
        var card = new Border
        {
            Child = content, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1),
            Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 10),
        };
        card.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        return card;
    }

    public static ComboBox Picker<T>(
        IEnumerable<(string Label, T Value)> items, T selected, Action<T> changed)
    {
        var box = new ComboBox { Margin = new Thickness(3), MinWidth = 90, MaxWidth = 280 };
        Fill(box, items, selected);
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedItem is ComboBoxItem { Tag: var tag }) changed((T)tag!);
        };
        return box;
    }

    public static void Fill<T>(ComboBox box, IEnumerable<(string Label, T Value)> items, T selected)
    {
        box.Items.Clear();
        foreach (var (label, value) in items)
        {
            var item = new ComboBoxItem { Content = label, Tag = value };
            box.Items.Add(item);
            if (Equals(value, selected)) box.SelectedItem = item;
        }
    }

    public static ProgressBar Bar(double value, double total) => new()
    {
        Maximum = Math.Max(total, 1), Value = Math.Min(value, Math.Max(total, 1)), Height = 6,
        Margin = new Thickness(0, 4, 0, 4),
    };

    public static void CopyText(string text)
    {
        // Le presse-papiers peut être tenu par une autre application.
        try { Clipboard.SetDataObject(text, true); }
        catch (COMException) { }
    }
}
