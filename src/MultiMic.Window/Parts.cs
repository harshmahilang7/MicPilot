using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;

namespace MultiMic.Window;

/// <summary>The few building blocks every page is made of.</summary>
internal static class Parts
{
    public static T Paint<T>(this T e, DependencyProperty what, string brush) where T : FrameworkElement { e.SetResourceReference(what, brush); return e; }
    public static T With<T>(this T e, Action<T> change) { change(e); return e; }

    public static TextBlock Text(string s, double size = 14, string brush = "Text", bool bold = false) =>
        new TextBlock { Text = s, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal }.Paint(TextBlock.ForegroundProperty, brush);
    public static TextBlock Icon(string glyph, double size = 16, string brush = "Text") =>
        Text(glyph, size, brush).With(t => { t.FontFamily = (FontFamily)Application.Current.Resources["Icons"]; t.VerticalAlignment = VerticalAlignment.Center; });

    public static Button Button(string text, Action click, bool strong = false)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 0, 8, 0) };
        if (strong) b.Paint(Control.BackgroundProperty, "Live").Paint(Control.ForegroundProperty, "OnLive");
        b.Click += (_, _) => click();
        return b;
    }

    public static StackPanel Line(params UIElement[] parts)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (UIElement e in parts) p.Children.Add(e);
        return p;
    }

    /// <summary>A titled group of rows, with a thin line between them.</summary>
    public static StackPanel Group(string title, params UIElement[] rows)
    {
        var inside = new StackPanel();
        for (int i = 0; i < rows.Length; i++)
        {
            if (i > 0) inside.Children.Add(new Rectangle { Height = 1, Margin = new Thickness(18, 0, 18, 0) }.Paint(Shape.FillProperty, "Line"));
            inside.Children.Add(rows[i]);
        }
        var all = new StackPanel { Margin = new Thickness(0, 0, 0, 22) };
        if (title.Length > 0) all.Children.Add(Text(title, 13, "Soft", bold: true).With(t => t.Margin = new Thickness(4, 0, 0, 8)));
        all.Children.Add(new Border { CornerRadius = new CornerRadius(12), Child = inside }.Paint(Border.BackgroundProperty, "Panel"));
        return all;
    }

    public static Grid Row(string title, string about, UIElement? right)
    {
        var g = new Grid { Margin = new Thickness(18, 13, 18, 13) };
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 20, 0) };
        text.Children.Add(Text(title));
        if (about.Length > 0) text.Children.Add(Text(about, 12.5, "Soft").With(t => t.Margin = new Thickness(0, 2, 0, 0)));
        g.Children.Add(text);
        if (right is Button) ((Button)right).Margin = default; // in line with the switches
        if (right is FrameworkElement r) { r.VerticalAlignment = VerticalAlignment.Center; Grid.SetColumn(r, 1); g.Children.Add(r); }
        return g;
    }

    /// <summary>The line under a row's title.</summary>
    public static TextBlock About(this Grid row)
    {
        var text = (StackPanel)row.Children[0];
        if (text.Children.Count == 1) text.Children.Add(Text("", 12.5, "Soft").With(t => t.Margin = new Thickness(0, 2, 0, 0)));
        return (TextBlock)text.Children[1];
    }

    public static ToggleButton Switch(string name, Action<bool> changed)
    {
        var s = new ToggleButton { Style = (Style)Application.Current.Resources["Switch"] };
        System.Windows.Automation.AutomationProperties.SetName(s, name);
        s.Click += (_, _) => changed(s.IsChecked == true);
        return s;
    }

    public static Border Choice(string name, string[] options, Action<int> chosen, out Action<int> show)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        var all = new List<RadioButton>();
        for (int i = 0; i < options.Length; i++)
        {
            int n = i;
            var r = new RadioButton { Content = options[i], Style = (Style)Application.Current.Resources["Segment"], GroupName = name + line.GetHashCode() };
            System.Windows.Automation.AutomationProperties.SetName(r, $"{name}: {options[i]}");
            r.Click += (_, _) => chosen(n);
            all.Add(r);
            line.Children.Add(r);
        }
        show = i => { for (int k = 0; k < all.Count; k++) if (all[k].IsChecked != (k == i)) all[k].IsChecked = k == i; };
        return new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(3), Child = line }.Paint(Border.BackgroundProperty, "Back");
    }

    public static Slider Slide(string name, double most, Action<int> changed)
    {
        var s = new Slider { Maximum = most, Width = 190, SmallChange = 5, LargeChange = 10 };
        System.Windows.Automation.AutomationProperties.SetName(s, name);
        s.ValueChanged += (_, _) => { if (s.IsMouseCaptureWithin || s.IsKeyboardFocusWithin) changed((int)s.Value); };
        return s;
    }
}

/// <summary>A level in small bars, as on a mixing desk.</summary>
internal sealed class Meter : FrameworkElement
{
    private double _shown;
    public string Brush { get; set; } = "Live";

    /// <param name="db">Null when there is nothing to show.</param>
    public void Set(double? db)
    {
        double to = db is { } d ? Math.Clamp((d + 62) / 56, 0, 1) : 0;
        double next = to > _shown ? to : _shown + (to - _shown) * 0.35;
        if (Math.Abs(next - _shown) < 0.004 && next == 0 == (_shown == 0)) return;
        _shown = next < 0.01 ? 0 : next;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext c)
    {
        const double bar = 4, gap = 3;
        int count = (int)((ActualWidth + gap) / (bar + gap)), lit = (int)Math.Round(count * _shown);
        Brush on = (Brush)FindResource(Brush), off = (Brush)FindResource("Line");
        for (int i = 0; i < count; i++) c.DrawRoundedRectangle(i < lit ? on : off, null, new Rect(i * (bar + gap), 0, bar, ActualHeight), 1.5, 1.5);
    }
}
