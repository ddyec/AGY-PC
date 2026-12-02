using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace AGY.PC.WinUI;

internal static class Ui {
    public static Grid Root() {
        StartupLog.Mark("root.xaml.parse");
        var root = (Grid)XamlReader.Load("<Grid xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Background='{ThemeResource ApplicationPageBackgroundThemeBrush}'/>");
        StartupLog.Mark("root.xaml.ready");
        return root;
    }

    private static readonly Dictionary<string, Style> SurfaceStyleCache = new(StringComparer.Ordinal);
    private static Style? DividerStyleCache;

    private static Style GetSurfaceStyle(string brush, bool bordered) {
        var key = brush + "|" + (bordered ? "1" : "0");
        if (SurfaceStyleCache.TryGetValue(key, out var cached)) return cached;
        var xaml = bordered
            ? $"<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='Border'><Setter Property='Background' Value='{{ThemeResource {brush}}}'/><Setter Property='BorderBrush' Value='{{ThemeResource CardStrokeColorDefaultBrush}}'/><Setter Property='BorderThickness' Value='1'/></Style>"
            : $"<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='Border'><Setter Property='Background' Value='{{ThemeResource {brush}}}'/><Setter Property='BorderThickness' Value='0'/></Style>";
        var style = (Style)XamlReader.Load(xaml);
        SurfaceStyleCache[key] = style;
        return style;
    }

    private static Style GetDividerStyle() =>
        DividerStyleCache ??= (Style)XamlReader.Load("<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='Border'><Setter Property='Background' Value='{ThemeResource DividerStrokeColorDefaultBrush}'/></Style>");

    public static Border Card(UIElement child, double padding = 20, double radius = 14) => new() {
        Style = GetSurfaceStyle("CardBackgroundFillColorDefaultBrush", true),
        CornerRadius = new CornerRadius(radius),
        Padding = new Thickness(padding),
        Child = child
    };

    public static Border Surface(UIElement child, string brush, Thickness padding, double radius = 12, bool bordered = true) => new() {
        Style = GetSurfaceStyle(brush, bordered),
        Child = child,
        Padding = padding,
        CornerRadius = new CornerRadius(radius)
    };

    public static Border Divider(bool vertical = false) {
        var line = new Border { Style = GetDividerStyle() };
        if (vertical) {
            line.Width = 1;
            line.HorizontalAlignment = HorizontalAlignment.Stretch;
            line.VerticalAlignment = VerticalAlignment.Stretch;
        } else {
            line.Height = 1;
            line.HorizontalAlignment = HorizontalAlignment.Stretch;
        }
        return line;
    }

    public static TextBlock Title(string value, double size = 20) {
        var text = Text(value, size);
        text.FontWeight = new() { Weight = 600 };
        return text;
    }

    public static TextBlock SectionLabel(string value) {
        var text = Text(value, 11.5);
        text.FontWeight = new() { Weight = 600 };
        text.Opacity = 0.56;
        text.CharacterSpacing = 24;
        return text;
    }

    public static StackPanel Inline(params UIElement[] children) {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        foreach (var child in children) {
            if (child is FrameworkElement fe) fe.VerticalAlignment = VerticalAlignment.Center;
            panel.Children.Add(child);
        }
        return panel;
    }

    public static Viewbox Glyph(Symbol symbol, double size = 15) => new() {
        Width = size,
        Height = size,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Child = new SymbolIcon(symbol)
    };

    public static FontIcon FluentGlyph(string glyph, double size = 14) => new() {
        Glyph = glyph,
        FontSize = size,
        FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };

    public static Border NavIconBadge(string glyph, double boxSize = 26, double iconSize = 13.5) {
        var badge = Surface(
            FluentGlyph(glyph, iconSize),
            "LayerFillColorAltBrush",
            new Thickness(0),
            7,
            false);
        badge.Width = boxSize;
        badge.Height = boxSize;
        badge.HorizontalAlignment = HorizontalAlignment.Center;
        badge.VerticalAlignment = VerticalAlignment.Center;
        return badge;
    }

    public static Button Action(string label, Symbol symbol, Action click, bool accent = false) {
        var button = Button(label, click, accent);
        var icon = Glyph(symbol, 15);
        var text = Text(label, 13);
        text.FontWeight = new() { Weight = 500 };
        button.Content = Inline(icon, text);
        button.Padding = new Thickness(12, 7, 12, 7);
        return button;
    }

    public static Button ToolbarButton(string label, Symbol? symbol, string tooltip, Action click) {
        var button = Button(label, click);
        button.MinHeight = 32;
        button.Height = 32;
        button.Padding = new Thickness(10, 4, 10, 4);
        button.CornerRadius = new CornerRadius(8);
        var text = Text(label, 12.5);
        text.TextWrapping = TextWrapping.NoWrap;
        if (symbol is { } s) {
            var icon = Glyph(s, 14);
            button.Content = Inline(icon, text);
        } else {
            button.Content = text;
        }
        ToolTipService.SetToolTip(button, tooltip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, tooltip);
        return button;
    }

    public static Button StarterCard(Symbol symbol, string title, string subtitle, Action click) {
        var iconBadge = Surface(
            Glyph(symbol, 16),
            "LayerFillColorAltBrush",
            new Thickness(0),
            8);
        iconBadge.Width = 34;
        iconBadge.Height = 34;
        iconBadge.HorizontalAlignment = HorizontalAlignment.Left;

        var heading = Title(title, 13.5);
        var desc = Caption(subtitle);
        desc.FontSize = 12;
        desc.LineHeight = 18;

        var body = Stack(iconBadge, Stack(heading, desc));
        ((StackPanel)body.Children[1]).Spacing = 4;
        body.Spacing = 12;

        var button = Button(title, click);
        button.Content = body;
        button.Padding = new Thickness(16, 14, 16, 14);
        button.CornerRadius = new CornerRadius(12);
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.VerticalAlignment = VerticalAlignment.Stretch;
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.VerticalContentAlignment = VerticalAlignment.Top;
        return button;
    }

    public static Button Icon(Symbol symbol, string label, Action click) {
        var button = Button(label, click);
        button.Content = Glyph(symbol, 15);
        button.Width = 34;
        button.Height = 34;
        button.MinWidth = 34;
        button.MinHeight = 34;
        button.Padding = new Thickness(0);
        button.CornerRadius = new CornerRadius(8);
        button.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        button.BorderThickness = new Thickness(0);
        ToolTipService.SetToolTip(button, label);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, label);
        return button;
    }

    public static string Sanitize(string? value) =>
        string.IsNullOrEmpty(value) ? "" : value.Replace("\uFFFC", "").Replace("\uFFFD", "");

    public static TextBlock Text(string value, double size = 14) => new() {
        Text = Sanitize(value),
        FontSize = size,
        TextWrapping = TextWrapping.Wrap,
        IsTextSelectionEnabled = false
    };

    public static TextBlock Prose(string value, double size = 14) {
        var text = Text(value, size);
        text.IsTextSelectionEnabled = true;
        text.LineHeight = 23;
        return text;
    }

    public static TextBlock Caption(string value) {
        var text = Text(value, 12);
        text.Opacity = 0.68;
        return text;
    }

    public static StackPanel Stack(params UIElement[] children) {
        var result = new StackPanel { Spacing = 12 };
        foreach (var c in children) result.Children.Add(c);
        return result;
    }

    public static Grid Pair(UIElement left, UIElement right, double spacing = 12) {
        var grid = new Grid { ColumnSpacing = spacing, HorizontalAlignment = HorizontalAlignment.Stretch };
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        if (left is FrameworkElement l) l.HorizontalAlignment = HorizontalAlignment.Stretch;
        if (right is FrameworkElement r) {
            r.HorizontalAlignment = HorizontalAlignment.Stretch;
            Grid.SetColumn(r, 1);
        }
        grid.Children.Add(left);
        grid.Children.Add(right);
        return grid;
    }

    public static Button Button(string value, Action click, bool accent = false) {
        var result = new Button {
            Content = value,
            MinHeight = 34,
            Padding = new Thickness(14, 6, 14, 6),
            CornerRadius = new CornerRadius(8),
            FontSize = 13
        };
        if (accent) result.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        result.Click += (_, _) => click();
        return result;
    }

    public static Image Logo(double size, HorizontalAlignment align = HorizontalAlignment.Left) => new() {
        Source = new BitmapImage(new Uri("ms-appx:///Assets/Mark.png")),
        Width = size,
        Height = size,
        HorizontalAlignment = align,
        VerticalAlignment = VerticalAlignment.Center
    };

    public static Border BrandBadge(double boxSize = 60, double iconSize = 34) {
        var logo = Logo(iconSize, HorizontalAlignment.Center);
        var badge = Surface(logo, "CardBackgroundFillColorDefaultBrush", new Thickness(0), Math.Round(boxSize * 0.28));
        badge.Width = boxSize;
        badge.Height = boxSize;
        badge.HorizontalAlignment = HorizontalAlignment.Center;
        return badge;
    }

    public static void CleanEditableBox(TextBox box) {
        var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        box.Background = clear;
        box.BorderThickness = new Thickness(0);
        box.Resources["TextControlBackground"] = clear;
        box.Resources["TextControlBackgroundPointerOver"] = clear;
        box.Resources["TextControlBackgroundFocused"] = clear;
        box.Resources["TextControlBackgroundDisabled"] = clear;
        box.Resources["TextControlBorderBrush"] = clear;
        box.Resources["TextControlBorderBrushPointerOver"] = clear;
        box.Resources["TextControlBorderBrushFocused"] = clear;
        box.Resources["TextControlBorderBrushDisabled"] = clear;
        box.Resources["TextControlBorderThemeThickness"] = new Thickness(0);
        box.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(0);
    }

    public static void StyleSearchBox(TextBox box) {
        box.CornerRadius = new CornerRadius(8);
        box.MinHeight = 34;
        box.FontSize = 12.5;
        box.Padding = new Thickness(10, 6, 10, 6);
        box.Resources["TextControlBorderThemeThickness"] = new Thickness(1);
        box.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(1);
    }

    public static string Tail(string path) => path.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "工作区";

    public static WrapPanel Wrap(double hSpacing = 8, double vSpacing = 8, params UIElement[] children) {
        var panel = new WrapPanel { HorizontalSpacing = hSpacing, VerticalSpacing = vSpacing, HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var c in children) panel.Children.Add(c);
        return panel;
    }
}

internal sealed class WrapPanel : Panel {
    public double HorizontalSpacing { get; set; } = 8;
    public double VerticalSpacing { get; set; } = 8;

    protected override Windows.Foundation.Size MeasureOverride(Windows.Foundation.Size availableSize) {
        double maxWidth = double.IsInfinity(availableSize.Width) || availableSize.Width <= 0 ? 860 : availableSize.Width;
        double x = 0, y = 0, rowH = 0, usedW = 0;
        foreach (var child in Children) {
            child.Measure(new Windows.Foundation.Size(maxWidth, double.PositiveInfinity));
            var sz = child.DesiredSize;
            if (x > 0 && x + sz.Width > maxWidth) {
                usedW = Math.Max(usedW, x - HorizontalSpacing);
                x = 0;
                y += rowH + VerticalSpacing;
                rowH = 0;
            }
            x += sz.Width + HorizontalSpacing;
            rowH = Math.Max(rowH, sz.Height);
        }
        usedW = Math.Max(usedW, x > 0 ? x - HorizontalSpacing : 0);
        return new Windows.Foundation.Size(usedW, y + rowH);
    }

    protected override Windows.Foundation.Size ArrangeOverride(Windows.Foundation.Size finalSize) {
        double maxWidth = finalSize.Width > 0 ? finalSize.Width : 860;
        double x = 0, y = 0, rowH = 0;
        foreach (var child in Children) {
            var sz = child.DesiredSize;
            if (x > 0 && x + sz.Width > maxWidth) {
                x = 0;
                y += rowH + VerticalSpacing;
                rowH = 0;
            }
            child.Arrange(new Windows.Foundation.Rect(x, y, Math.Min(sz.Width, maxWidth), sz.Height));
            x += sz.Width + HorizontalSpacing;
            rowH = Math.Max(rowH, sz.Height);
        }
        return new Windows.Foundation.Size(finalSize.Width, y + rowH);
    }
}
