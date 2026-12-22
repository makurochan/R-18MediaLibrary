using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace R18MediaLibrary.Views;

/// <summary>结果区的一条空态 / 加载 / 报错提示（Web .empty；Loading = 前面带转圈）。</summary>
public readonly record struct EmptyState(string Text, bool Loading = false);

/// <summary>
/// 「作品搜索」各来源（DLsite / FANBOX 系 / E-Hentai / Pixiv）结果区共用的两件小事：
/// <list type="bullet">
/// <item>空态 / 加载 / 报错一律画在结果区（对齐 Web 的 <c>.empty</c>：灰字居中、上下留 50，加载中前面带转圈），
/// 不弹窗、不写进计数行、不用整块遮罩——计数行只放计数。</item>
/// <item>下拉翻页的触发距离与失败退避（对齐 Web core.js 的 pagedObserver：离底 800px 取下一页，取失败隔 5 秒再试）。</item>
/// </list>
/// </summary>
internal static class SearchEmpty
{
    /// <summary>下拉翻页的触发距离：离底部这么近就取下一页（Web pagedObserver 的 rootMargin 800px）。</summary>
    public const double PagingMargin = 800;

    /// <summary>翻页失败后的退避：隔这么久再试（Web pagedObserver 取失败后 5 秒再观察）。</summary>
    public static readonly TimeSpan PagingRetry = TimeSpan.FromSeconds(5);

    /// <summary>把空态画进 host（null = 收起）。host 一般是叠在结果列表上方的空 ContentControl。</summary>
    public static void Show(ContentControl host, EmptyState? state)
    {
        host.Content = state is { } s ? Build(s.Text, s.Loading) : null;
        host.Visibility = state is null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Web .empty：muted、居中、上下 50；加载中前面一个 16px 的转圈（.spin）。</summary>
    public static FrameworkElement Build(string text, bool loading)
    {
        var block = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(16, 50, 16, 50),
            Foreground = Res("CaptionBrush", Brushes.Gray),
        };
        if (loading)
        {
            block.Inlines.Add(new InlineUIContainer(Spinner()) { BaselineAlignment = BaselineAlignment.Center });
            block.Inlines.Add(new Run(" "));
        }
        block.Inlines.Add(new Run(text));
        return block;
    }

    /// <summary>Web .spin：16px 圆环、底色描边 + 一段强调色，0.7 秒转一圈。</summary>
    private static FrameworkElement Spinner()
    {
        var ring = new Ellipse { Width = 16, Height = 16, StrokeThickness = 2, Stroke = Res("BorderBrush", Brushes.DimGray) };
        var arc = new System.Windows.Shapes.Path   // 全名：隐式 using 里还有 System.IO.Path
        {
            Data = Geometry.Parse("M 8,1 A 7,7 0 0 1 15,8"),
            Stroke = Res("AccentLightBrush", Brushes.DodgerBlue),
            StrokeThickness = 2,
        };
        var rotate = new RotateTransform(0, 8, 8);
        var grid = new Grid { Width = 16, Height = 16, RenderTransform = rotate };
        grid.Children.Add(ring);
        grid.Children.Add(arc);
        rotate.BeginAnimation(RotateTransform.AngleProperty,
            new DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.7)) { RepeatBehavior = RepeatBehavior.Forever });
        return grid;
    }

    /// <summary>列表（ListBox 等）的滚动区是否已到离底 <see cref="PagingMargin"/> 以内。</summary>
    public static bool NearBottom(DependencyObject list)
    {
        var sv = FindScrollViewer(list);
        return sv is { ExtentHeight: > 0 } &&
               sv.VerticalOffset + sv.ViewportHeight >= sv.ExtentHeight - PagingMargin;
    }

    /// <summary>ScrollChanged 事件里判断是否到了翻页距离。</summary>
    public static bool NearBottom(ScrollChangedEventArgs e) =>
        e.ExtentHeight > 0 && e.VerticalOffset + e.ViewportHeight >= e.ExtentHeight - PagingMargin;

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer sv)
            return sv;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindScrollViewer(VisualTreeHelper.GetChild(root, i)) is { } hit)
                return hit;
        return null;
    }

    private static Brush Res(string key, Brush fallback) =>
        Application.Current?.TryFindResource(key) as Brush ?? fallback;
}
