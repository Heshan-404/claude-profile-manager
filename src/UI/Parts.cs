using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ClaudeProfileManager.UI
{
    /// <summary>A button that shows what is chosen and opens a menu with the others.</summary>
    internal static class Picker
    {
        /// <summary>Icon may be null.</summary>
        public static void Fill(Button b, FrameworkElement icon, string text, string spoken)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var name = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            var arrow = new TextBlock { Style = (Style)b.FindResource("Glyph"), Text = "\uE70D", FontSize = 10, Margin = new Thickness(8, 1, 0, 0) };
            arrow.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            Grid.SetColumn(name, 1);
            Grid.SetColumn(arrow, 2);
            if (icon != null) { icon.Margin = new Thickness(0, 0, 8, 0); g.Children.Add(icon); }
            g.Children.Add(name);
            g.Children.Add(arrow);
            b.Content = g;
            AutomationProperties.SetName(b, spoken);
        }
    }

    /// <summary>The small line that moves to and fro while something works.</summary>
    internal static class MovingLine
    {
        public static void Set(FrameworkElement line, bool on, double way)
        {
            if (on == (line.Visibility == Visibility.Visible)) return;
            line.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            var shift = (TranslateTransform)line.RenderTransform;
            if (!on || !SystemParameters.ClientAreaAnimation) { shift.BeginAnimation(TranslateTransform.XProperty, null); return; }
            shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, Math.Max(80, way), TimeSpan.FromSeconds(1.1))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            });
        }
    }
}
