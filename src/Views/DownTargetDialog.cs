using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using R18MediaLibrary.Core;

namespace R18MediaLibrary.Views;

/// <summary>
/// 下载目标 / 移动目标选择对话框（程序内覆盖层，对齐 Web pickTarget）：媒体库卡片一行最多 5 张（按库数定列数），
/// 点卡即选；多文件夹的库再进一页选具体文件夹。点遮罩 / Esc / 底部「取消」= 取消。
/// excludeLib 非空时排除该媒体库（移动场景排除当前所在库）；label 非空时标题为「将「label」下载到哪个媒体库」。
/// </summary>
public class DownTargetDialog
{
    public string? SelectedLib { get; private set; }
    public string? SelectedFolder { get; private set; }

    private readonly string? _excludeLib;
    private readonly bool _moveMode;
    private readonly string? _label;

    private Action<bool> _close = _ => { };
    private Action _onBottom = () => { };
    private TextBlock _titleText = null!;
    private UniformGrid _grid = null!;
    private Button _bottomButton = null!;

    public DownTargetDialog(string? excludeLib = null, bool moveMode = false, string? label = null)
    {
        _excludeLib = excludeLib;
        _moveMode = moveMode;
        _label = string.IsNullOrWhiteSpace(label) ? null : label;
    }

    /// <summary>程序内模态显示，返回是否选定了目标（owner 用于定位所属窗口）。</summary>
    public bool Show(DependencyObject? owner)
    {
        var r = OverlayHost.ShowModal(owner, close =>
        {
            _close = close;
            return BuildShell();
        });
        return r == true;
    }

    private FrameworkElement BuildShell()
    {
        var dim = new Grid
        {
            Background = new SolidColorBrush(Color.FromArgb(0x8C, 0, 0, 0)),
            Focusable = true,
        };
        var card = new Border
        {
            Background = Res("CardBrush", Brushes.Black),
            BorderBrush = Res("BorderBrush", Brushes.Gray),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(20),
            MinWidth = 360,
            MaxWidth = 760,
            MaxHeight = 640,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var layout = new DockPanel();

        _titleText = new TextBlock
        {
            FontWeight = FontWeights.SemiBold,
            FontSize = 16,
            Foreground = Res("TextBrush", Brushes.White),
            Margin = new Thickness(0, 0, 0, 8),
        };
        DockPanel.SetDock(_titleText, Dock.Top);
        layout.Children.Add(_titleText);

        _bottomButton = new Button
        {
            Margin = new Thickness(0, 16, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        _bottomButton.Click += (_, _) => _onBottom();
        DockPanel.SetDock(_bottomButton, Dock.Bottom);
        layout.Children.Add(_bottomButton);

        _grid = new UniformGrid { Columns = 3 };
        layout.Children.Add(new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _grid,
        });

        card.Child = layout;
        dim.Children.Add(card);
        dim.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                _close(false);
                e.Handled = true;
            }
        };

        BuildLibPage();
        return dim;
    }

    private void BuildLibPage()
    {
        _titleText.Text = _moveMode ? I18n.Tr("选择要移动到的媒体库")
            : _label != null ? I18n.Format(I18n.Tr("将「{name}」下载到哪个媒体库"), ("name", _label))
            : I18n.Tr("选择下载到哪个媒体库");
        _grid.Children.Clear();
        var hasTarget = false;
        foreach (var lib in AppConfig.ReadMediaLibs())
        {
            if (_excludeLib != null && lib.Name == _excludeLib)
                continue;  // 排除当前所在媒体库
            var folders = lib.Folders.Where(f => f.Length > 0).ToList();
            if (folders.Count == 0)
                continue;
            hasTarget = true;
            var caption = folders.Count > 1
                ? I18n.Format(I18n.Tr("{n} 个文件夹"), ("n", folders.Count))
                : "";
            var libName = lib.Name;
            _grid.Children.Add(InAppDialog.PickCard(null, lib.Name, caption, folders.Count > 1 ? null : folders[0], () =>
            {
                SelectedLib = libName;
                if (folders.Count == 1)
                {
                    SelectedFolder = folders[0];
                    _close(true);
                }
                else
                {
                    BuildFolderPage(folders);
                }
            }));
        }
        _grid.Columns = Math.Clamp(_grid.Children.Count, 1, 5);
        if (_moveMode && !hasTarget)
            _grid.Children.Add(new TextBlock
            {
                Text = I18n.Tr("没有可移动到的其它媒体库"),
                Foreground = Res("CaptionBrush", Brushes.Gray),
                Margin = new Thickness(2, 6, 0, 0),
            });

        _bottomButton.Content = I18n.Tr("取消");
        _onBottom = () => _close(false);
    }

    private void BuildFolderPage(List<string> folders)
    {
        _titleText.Text = I18n.Tr(_moveMode ? "选择目标文件夹" : "选择下载文件夹");
        _grid.Children.Clear();
        _grid.Columns = 1;
        foreach (var folder in folders)
        {
            var f = folder;
            var button = new Button
            {
                Content = new TextBlock { Text = folder, TextWrapping = TextWrapping.Wrap },
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 8, 0, 0),
            };
            button.Click += (_, _) =>
            {
                SelectedFolder = f;
                _close(true);
            };
            _grid.Children.Add(button);
        }
        _bottomButton.Content = I18n.Tr("← 返回");
        _onBottom = BuildLibPage;
    }

    private static Brush Res(string key, Brush fallback) =>
        Application.Current?.TryFindResource(key) as Brush ?? fallback;
}
