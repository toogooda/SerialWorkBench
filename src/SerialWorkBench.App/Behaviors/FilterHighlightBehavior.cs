using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using SerialWorkBench.Core.Models;
using SerialWorkBench.Core.Terminal;

namespace SerialWorkBench.App.Behaviors;

/// <summary>
/// Virtualization-safe attached behavior for TextBlock that highlights occurrences of
/// the active terminal filter query using the reserved System color (#949BA8).
/// </summary>
public static class FilterHighlightBehavior
{
    private static readonly SolidColorBrush HighlightForegroundBrush = CreateFrozenBrush(PortColorPalette.SystemMessageColorHex);
    private static readonly SolidColorBrush HighlightBackgroundBrush = CreateFrozenBrush("#2A303E");

    public static readonly DependencyProperty SourceTextProperty =
        DependencyProperty.RegisterAttached(
            "SourceText",
            typeof(string),
            typeof(FilterHighlightBehavior),
            new PropertyMetadata(string.Empty, OnHighlightInputsChanged));

    public static readonly DependencyProperty HighlightQueryProperty =
        DependencyProperty.RegisterAttached(
            "HighlightQuery",
            typeof(string),
            typeof(FilterHighlightBehavior),
            new PropertyMetadata(string.Empty, OnHighlightInputsChanged));

    private static readonly DependencyProperty HasStyledRunsProperty =
        DependencyProperty.RegisterAttached(
            "HasStyledRuns",
            typeof(bool),
            typeof(FilterHighlightBehavior),
            new PropertyMetadata(false));

    public static string GetSourceText(DependencyObject obj) => (string)obj.GetValue(SourceTextProperty);
    public static void SetSourceText(DependencyObject obj, string value) => obj.SetValue(SourceTextProperty, value);

    public static string GetHighlightQuery(DependencyObject obj) => (string)obj.GetValue(HighlightQueryProperty);
    public static void SetHighlightQuery(DependencyObject obj, string value) => obj.SetValue(HighlightQueryProperty, value);

    private static bool GetHasStyledRuns(DependencyObject obj) => (bool)obj.GetValue(HasStyledRunsProperty);
    private static void SetHasStyledRuns(DependencyObject obj, bool value) => obj.SetValue(HasStyledRunsProperty, value);

    private static void OnHighlightInputsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock textBlock)
        {
            return;
        }

        var source = GetSourceText(textBlock) ?? string.Empty;
        var query = GetHighlightQuery(textBlock) ?? string.Empty;

        if (string.IsNullOrWhiteSpace(query) || source.Length == 0)
        {
            ApplyPlainText(textBlock, source);
            return;
        }

        var segments = TextHighlightSplitter.Split(source, query);
        if (segments.Count == 0 || (segments.Count == 1 && !segments[0].IsMatch))
        {
            ApplyPlainText(textBlock, source);
            return;
        }

        textBlock.Inlines.Clear();
        foreach (var segment in segments)
        {
            if (segment.IsMatch)
            {
                textBlock.Inlines.Add(new Run(segment.Text)
                {
                    Foreground = HighlightForegroundBrush,
                    Background = HighlightBackgroundBrush,
                    FontWeight = FontWeights.Bold
                });
            }
            else
            {
                textBlock.Inlines.Add(new Run(segment.Text));
            }
        }

        SetHasStyledRuns(textBlock, true);
    }

    private static void ApplyPlainText(TextBlock textBlock, string text)
    {
        if (GetHasStyledRuns(textBlock))
        {
            textBlock.Inlines.Clear();
            SetHasStyledRuns(textBlock, false);
        }

        if (!string.Equals(textBlock.Text, text, StringComparison.Ordinal))
        {
            textBlock.Text = text;
        }
    }

    private static SolidColorBrush CreateFrozenBrush(string hex)
    {
        var color = (Color)ColorConverter.ConvertFromString(hex);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
