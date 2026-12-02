using System.Windows;
using System.Windows.Controls;

namespace ModderLords.App.Controls;

/// <summary>
/// Lays children out in up to <see cref="MaxColumns"/> columns, each child in a fixed column (its index modulo the
/// column count) and stacked under the one before it in that column. Unlike a grid, a child that grows (an expanded
/// card) pushes down only its own column, so the other column keeps no gap; unlike a masonry layout, nothing changes
/// column when something grows. Falls back to fewer columns when each would be narrower than <see cref="MinColumnWidth"/>.
/// With <see cref="FillColumnsFirst"/> the children are instead split into runs, the first run down the first column, so
/// a list reads top to bottom.
/// </summary>
public sealed class ColumnsPanel : Panel
{
    public static readonly DependencyProperty MaxColumnsProperty = DependencyProperty.Register(
        nameof(MaxColumns), typeof(int), typeof(ColumnsPanel),
        new FrameworkPropertyMetadata(2, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty MinColumnWidthProperty = DependencyProperty.Register(
        nameof(MinColumnWidth), typeof(double), typeof(ColumnsPanel),
        new FrameworkPropertyMetadata(420.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty ColumnSpacingProperty = DependencyProperty.Register(
        nameof(ColumnSpacing), typeof(double), typeof(ColumnsPanel),
        new FrameworkPropertyMetadata(10.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty FillColumnsFirstProperty = DependencyProperty.Register(
        nameof(FillColumnsFirst), typeof(bool), typeof(ColumnsPanel),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public bool FillColumnsFirst { get => (bool)GetValue(FillColumnsFirstProperty); set => SetValue(FillColumnsFirstProperty, value); }
    public int MaxColumns { get => (int)GetValue(MaxColumnsProperty); set => SetValue(MaxColumnsProperty, value); }
    public double MinColumnWidth { get => (double)GetValue(MinColumnWidthProperty); set => SetValue(MinColumnWidthProperty, value); }
    public double ColumnSpacing { get => (double)GetValue(ColumnSpacingProperty); set => SetValue(ColumnSpacingProperty, value); }

    /// <summary>How many columns fit in <paramref name="width"/>: at least one, at most <see cref="MaxColumns"/>.</summary>
    internal static int ColumnsFor(double width, int max, double minWidth, double spacing)
    {
        if (double.IsInfinity(width) || double.IsNaN(width)) return 1;
        var n = Math.Max(1, max);
        while (n > 1 && (width - spacing * (n - 1)) / n < minWidth) n--;
        return n;
    }

    /// <summary>The column of the <paramref name="index"/>th shown child of <paramref name="count"/>.</summary>
    internal static int ColumnOf(int index, int count, int columns, bool fillColumnsFirst) =>
        fillColumnsFirst ? index / Math.Max(1, (count + columns - 1) / columns) : index % columns;

    private int ShownCount()
    {
        var n = 0;
        foreach (UIElement child in InternalChildren) if (child.Visibility != Visibility.Collapsed) n++;
        return n;
    }

    private (int Count, double Width) Layout(double width)
    {
        var n = ColumnsFor(width, MaxColumns, MinColumnWidth, ColumnSpacing);
        var w = double.IsInfinity(width) ? double.PositiveInfinity : Math.Max(0, (width - ColumnSpacing * (n - 1)) / n);
        return (n, w);
    }

    protected override Size MeasureOverride(Size available)
    {
        var (n, w) = Layout(available.Width);
        var heights = new double[n];
        double widest = 0;
        var i = 0;
        var shown = ShownCount();
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(new Size(w, double.PositiveInfinity));
            if (child.Visibility == Visibility.Collapsed) continue;
            heights[ColumnOf(i++, shown, n, FillColumnsFirst)] += child.DesiredSize.Height;
            widest = Math.Max(widest, child.DesiredSize.Width);
        }
        var width = double.IsInfinity(available.Width) ? widest * n + ColumnSpacing * (n - 1) : available.Width;
        return new Size(width, heights.Length == 0 ? 0 : heights.Max());
    }

    protected override Size ArrangeOverride(Size final)
    {
        var (n, w) = Layout(final.Width);
        var tops = new double[n];
        var i = 0;
        var shown = ShownCount();
        foreach (UIElement child in InternalChildren)
        {
            if (child.Visibility == Visibility.Collapsed) { child.Arrange(new Rect()); continue; }
            var col = ColumnOf(i++, shown, n, FillColumnsFirst);
            var h = child.DesiredSize.Height;
            child.Arrange(new Rect(col * (w + ColumnSpacing), tops[col], w, h));
            tops[col] += h;
        }
        return final;
    }
}
