using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using R18MediaLibrary.Services;

namespace R18MediaLibrary.Views;

/// <summary>
/// 详情页图片区：大图 + 缩略图切换条（对齐 Web library.js 的 .gallery：img.main + .thumbs）。
/// 点缩略图换大图；点大图打开看图（<see cref="ImageClicked"/>，Web main.onclick → LB.open(imgs, i)）。
/// Web 的缩略图条两侧没有 ‹ › 按钮，这里也不放。
/// </summary>
public class ImageSliderControl : UserControl
{
    private const double ThumbW = 72, ThumbH = 54;   // Web .thumbs img { height: 54px }
    // 大图解码宽：详情页图栏最宽也就几百 px，1200 够高 DPI 用，且不超 ThumbnailCache 的缓存上限（宽于 1200 不进缓存）
    private const int MainDecodeWidth = 1200;
    private const int ThumbDecodeWidth = 160;

    private readonly List<string> _paths;
    private readonly Image _mainImage = new() { Stretch = Stretch.Uniform };
    private readonly List<Border> _thumbBorders = [];
    private int _index;
    private int _mainGen;

    /// <summary>点大图：参数为全部图片与当前这张的序号，由宿主打开看图。</summary>
    public event Action<List<string>, int>? ImageClicked;

    public ImageSliderControl(List<string> paths)
    {
        _paths = paths;
        var layout = new StackPanel();

        var mainBorder = new Border
        {
            // Web .gallery img.main：圆角 8；双列布局下不垫底色（.dtop > .gallery img.main { background: none }）
            Background = Brushes.Transparent,
            CornerRadius = new CornerRadius(8),
            MinHeight = 240,
            Cursor = Cursors.Hand,   // Web img.main { cursor: zoom-in }
            Child = _mainImage,
        };
        mainBorder.MouseLeftButtonUp += (_, _) =>
        {
            if (_paths.Count > 0)
                ImageClicked?.Invoke(_paths, _index);
        };
        layout.Children.Add(mainBorder);

        if (paths.Count > 1)
        {
            var thumbs = new StackPanel { Orientation = Orientation.Horizontal };
            for (var i = 0; i < paths.Count; i++)
            {
                var border = new Border
                {
                    Width = ThumbW, Height = ThumbH,
                    Margin = new Thickness(0, 0, 6, 0),   // Web .thumbs { gap: 6px }
                    BorderThickness = new Thickness(2),
                    CornerRadius = new CornerRadius(5),
                    BorderBrush = Brushes.Transparent,
                    Cursor = Cursors.Hand,
                };
                var image = new Image { Stretch = Stretch.Uniform };
                border.Child = image;
                LoadInto(image, paths[i], ThumbDecodeWidth, null);   // 后台解码，不在 UI 线程打盘
                var captured = i;
                border.MouseLeftButtonUp += (_, _) => SetIndex(captured);
                _thumbBorders.Add(border);
                thumbs.Children.Add(border);
            }
            layout.Children.Add(new ScrollViewer
            {
                Margin = new Thickness(0, 8, 0, 0),
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Height = ThumbH + 12,
                Content = thumbs,
            });
        }

        Content = layout;
        SetIndex(0);
    }

    /// <summary>后台解码（经 ThumbnailCache：进程级缓存 + 并发上限，stat 也在后台做）后贴图；gen 不符即丢弃过期结果。</summary>
    private async void LoadInto(Image target, string path, int width, int? gen)
    {
        var bmp = await ThumbnailCache.LoadAsync(path, width);
        if (bmp == null || gen != null && gen != _mainGen)
            return;
        target.Source = bmp;
    }

    private void SetIndex(int index)
    {
        if (_paths.Count == 0)
            return;
        _index = Math.Clamp(index, 0, _paths.Count - 1);
        LoadInto(_mainImage, _paths[_index], MainDecodeWidth, ++_mainGen);
        var accent = (Brush)Application.Current.Resources["AccentLightBrush"];
        // Web .thumbs img：未选 .65 透明度、无描边；选中全亮 + 2px accent 描边
        for (var i = 0; i < _thumbBorders.Count; i++)
        {
            _thumbBorders[i].BorderBrush = i == _index ? accent : Brushes.Transparent;
            _thumbBorders[i].Opacity = i == _index ? 1.0 : 0.65;
        }
    }
}
