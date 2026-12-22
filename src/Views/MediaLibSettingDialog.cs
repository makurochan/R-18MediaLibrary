using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using R18MediaLibrary.Core;
using R18MediaLibrary.Services;
using Microsoft.Win32;

namespace R18MediaLibrary.Views;

/// <summary>
/// 媒体库管理（内联到系统设置页的「媒体库」分区，对齐 Web 设置页 renderMediaLibSection）：
/// 新建/删除媒体库、管理文件夹、触发扫描。
/// 扫描一律走共用的 <see cref="MediaLibScanner"/>（与 ⚙ 单库设置 LibSettingsDialog、Web /api/lib/scan 同一实现、
/// 同一队列与状态），这里只每 1.5 秒轮询一次状态显示（「⏳ / ✓」前缀，同 Web pollScan）。
/// </summary>
public class MediaLibSettingDialog
{
    /// <summary>媒体库增删 / 文件夹增删。</summary>
    public event Action? LibsChanged;

    /// <summary>一次扫描结束（作品数据有更新；轮询看到扫描由进行中转为结束时触发）。</summary>
    public event Action? ScanDone;

    private List<MediaLib> _libs;
    private readonly DispatcherTimer _scanTimer = new() { Interval = TimeSpan.FromMilliseconds(1500) };
    private bool _wasScanning;

    // 内联区块的实时 UI 引用（区块随设置页存活；扫描跨线程时切回 UI 线程更新）
    private TextBlock? _statusBlock;
    private StackPanel? _cardsPanel;
    private DependencyObject? _owner;

    public MediaLibSettingDialog()
    {
        _libs = AppConfig.ReadMediaLibs();
        _scanTimer.Tick += (_, _) => PollScan();
    }

    /// <summary>构建可内联到设置页的媒体库管理区块（工具栏 + 扫描状态 + 媒体库卡片 + 说明，对齐 Web）。</summary>
    public FrameworkElement BuildSection(DependencyObject? owner)
    {
        _owner = owner;
        _libs = AppConfig.ReadMediaLibs();

        var panel = new StackPanel();

        // 工具栏：新建媒体库 / 扫描全部（顺序对齐 Web renderMediaLibSection）
        var bar = new StackPanel { Orientation = Orientation.Horizontal };
        var createButton = new Button { Content = I18n.Tr("新建媒体库") };
        createButton.Click += (_, _) => CreateLib();
        bar.Children.Add(createButton);
        var scanAllButton = new Button { Content = I18n.Tr("扫描全部数据源"), Margin = new Thickness(8, 0, 0, 0) };
        scanAllButton.Click += (_, _) => ScanAll();
        bar.Children.Add(scanAllButton);
        panel.Children.Add(bar);

        // 扫描状态（无扫描时隐藏）
        _statusBlock = new TextBlock
        {
            Margin = new Thickness(0, 8, 0, 0),
            FontSize = 12.5,
            Foreground = Res("CaptionBrush", Brushes.Gray),
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };
        panel.Children.Add(_statusBlock);

        // 媒体库卡片列表
        _cardsPanel = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        panel.Children.Add(_cardsPanel);

        RebuildCards();
        PollScan();   // 可能有扫描正在进行（Web 端 / ⚙ 弹窗触发的）
        return panel;
    }

    /// <summary>设置页每次显示时刷新媒体库列表（拾取外部改动）与扫描状态。</summary>
    public void RefreshLibs()
    {
        _libs = AppConfig.ReadMediaLibs();
        RebuildCards();
        PollScan();
    }

    private void SaveLibs()
    {
        AppConfig.WriteMediaLibs(_libs);
        RebuildCards();
        LibsChanged?.Invoke();
    }

    private void RebuildCards()
    {
        if (_cardsPanel == null)
            return;
        _cardsPanel.Children.Clear();
        if (_libs.Count == 0)
        {
            _cardsPanel.Children.Add(new TextBlock
            {
                Text = I18n.Tr("还没有媒体库，点击\"新建媒体库\"创建。"),
                FontSize = 13,
                Margin = new Thickness(0, 8, 0, 0),
                Foreground = Res("CaptionBrush", Brushes.Gray),
            });
            return;
        }
        foreach (var lib in _libs)
            _cardsPanel.Children.Add(BuildLibCard(lib));
    }

    private Border BuildLibCard(MediaLib lib)
    {
        var card = new Border
        {
            Background = Res("ButtonBrush", Brushes.Black),
            BorderBrush = Res("BorderBrush", Brushes.Gray),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 8, 0, 0),
        };
        var panel = new StackPanel();

        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var headerText = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        headerText.Children.Add(new TextBlock
        {
            Text = lib.Name, FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        });
        headerText.Children.Add(new TextBlock
        {
            Text = I18n.Format(I18n.Tr("{n} 个文件夹"), ("n", lib.Folders.Count)),
            Foreground = Res("CaptionBrush", Brushes.Gray),
            FontSize = 12.5,
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        header.Children.Add(headerText);

        var headerActions = new StackPanel { Orientation = Orientation.Horizontal };
        var addButton = new Button { Content = I18n.Tr("添加文件夹"), Style = (Style)Application.Current.Resources["MiniButton"] };
        addButton.Click += (_, _) => AddFolder(lib.Name);
        headerActions.Children.Add(addButton);
        var scanButton = new Button { Content = I18n.Tr("扫描元数据"), Margin = new Thickness(8, 0, 0, 0), Style = (Style)Application.Current.Resources["MiniButton"] };
        scanButton.Click += (_, _) => ScanLib(lib.Name, force: false);
        headerActions.Children.Add(scanButton);
        var rescanButton = new Button { Content = I18n.Tr("重新扫描元数据"), Margin = new Thickness(8, 0, 0, 0), Style = (Style)Application.Current.Resources["MiniButton"] };
        rescanButton.Click += (_, _) =>
        {
            // 同 Web libCard：强制重扫较慢，先二次确认
            if (InAppDialog.Confirm(_owner,
                    I18n.Format(I18n.Tr("重新扫描\"{name}\"会强制重新抓取全部元数据，较慢。继续？"), ("name", lib.Name)),
                    I18n.Tr("确认")))
                ScanLib(lib.Name, force: true);
        };
        headerActions.Children.Add(rescanButton);
        var deleteButton = new Button { Content = I18n.Tr("删除"), Margin = new Thickness(8, 0, 0, 0), Style = (Style)Application.Current.Resources["MiniDangerButton"] };
        deleteButton.Click += (_, _) => DeleteLib(lib.Name);
        headerActions.Children.Add(deleteButton);
        Grid.SetColumn(headerActions, 1);
        header.Children.Add(headerActions);
        panel.Children.Add(header);

        foreach (var folder in lib.Folders)
        {
            var row = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock
            {
                Text = folder,
                FontSize = 13,
                Foreground = Res("CaptionBrush", Brushes.Gray),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            var editButton = new Button
            {
                Content = I18n.Tr("编辑"), Margin = new Thickness(8, 0, 0, 0), Style = (Style)Application.Current.Resources["MiniButton"],
            };
            var removeButton = new Button
            {
                Content = I18n.Tr("移除"), Margin = new Thickness(8, 0, 0, 0), Style = (Style)Application.Current.Resources["MiniDangerButton"],
            };
            var libName = lib.Name;
            var captured = folder;
            editButton.Click += (_, _) => EditFolder(libName, captured);
            removeButton.Click += (_, _) => RemoveFolder(libName, captured);
            var rowActions = new StackPanel { Orientation = Orientation.Horizontal };
            rowActions.Children.Add(editButton);
            rowActions.Children.Add(removeButton);
            Grid.SetColumn(rowActions, 1);
            row.Children.Add(rowActions);
            panel.Children.Add(row);
        }
        card.Child = panel;
        return card;
    }

    private MediaLib? FindLib(string name) => _libs.FirstOrDefault(l => l.Name == name);

    private Window? OwnerWindow() =>
        (_owner != null ? Window.GetWindow(_owner) : null) ?? Application.Current?.MainWindow;

    private void CreateLib()
    {
        var name = InAppDialog.Prompt(_owner, I18n.Tr("媒体库名称："), I18n.Tr("新建媒体库"))?.Trim();
        if (string.IsNullOrEmpty(name))
            return;
        if (FindLib(name) != null)
        {
            InAppDialog.Info(_owner, I18n.Tr("已存在同名媒体库。"), I18n.Tr("媒体库"));
            return;
        }
        _libs.Add(new MediaLib { Name = name });
        SaveLibs();
    }

    private void AddFolder(string libName)
    {
        var lib = FindLib(libName);
        if (lib == null)
            return;
        var dialog = new OpenFolderDialog { Title = I18n.Tr("选择媒体库文件夹") };
        var win = OwnerWindow();
        var picked = win != null ? dialog.ShowDialog(win) : dialog.ShowDialog();
        if (picked != true)
            return;
        var path = Path.GetFullPath(dialog.FolderName);
        foreach (var other in _libs)
            if (other.Folders.Contains(path))
            {
                InAppDialog.Info(_owner,
                    I18n.Format(I18n.Tr("该文件夹已在媒体库\"{name}\"中。"), ("name", other.Name)),
                    I18n.Tr("媒体库"));
                return;
            }
        // 只登记文件夹，扫描由"扫描元数据"按钮触发
        lib.Folders.Add(path);
        SaveLibs();
    }

    /// <summary>改路径（同 Web libCard 的「编辑」）：只改记录不搬文件，旧路径下的作品记录一并改到新路径。</summary>
    private void EditFolder(string libName, string folder)
    {
        var dialog = new OpenFolderDialog { Title = I18n.Tr("选择媒体库文件夹") };
        if (Directory.Exists(folder))
            dialog.InitialDirectory = folder;
        var win = OwnerWindow();
        if ((win != null ? dialog.ShowDialog(win) : dialog.ShowDialog()) != true)
            return;
        if (MediaLibraryService.ChangeLibraryFolder(libName, folder, dialog.FolderName) is { } err)
            InAppDialog.Info(_owner, I18n.Tr(err), I18n.Tr("媒体库"));
        _libs = AppConfig.ReadMediaLibs();
        RebuildCards();
        LibsChanged?.Invoke();
    }

    private void RemoveFolder(string libName, string folder)
    {
        var lib = FindLib(libName);
        if (lib == null || !lib.Folders.Contains(folder))
            return;
        if (!InAppDialog.Confirm(_owner,
                I18n.Format(I18n.Tr("从媒体库「{name}」移除文件夹？\n{folder}\n\n只是不再把它算进这个媒体库，盘上的文件不会删除。"),
                    ("name", libName), ("folder", folder)),
                I18n.Tr("确认"), danger: true, okText: I18n.Tr("移除")))
            return;
        lib.Folders.Remove(folder);
        SaveLibs();
    }

    private void DeleteLib(string libName)
    {
        var lib = FindLib(libName);
        if (lib == null)
            return;
        if (!InAppDialog.Confirm(_owner,
                I18n.Format(I18n.Tr("确定删除媒体库\"{name}\"吗？\n不会删除本地文件，已导入的作品记录保留。"),
                    ("name", libName)),
                I18n.Tr("确认"), danger: true))
            return;
        _libs.Remove(lib);
        SaveLibs();
        Db.Execute("UPDATE \"works\" SET \"library\" = NULL WHERE \"library\" = @l", ("@l", libName));
    }

    /// <summary>对所有媒体库依次触发数据源扫描（同 Web /api/lib/scanall）。</summary>
    private void ScanAll()
    {
        MediaLibScanner.ScanAll();
        PollScan();
    }

    /// <summary>扫描媒体库下的全部文件夹；force 为 True 时强制重新获取全部元数据。正在扫描时由扫描器排队。</summary>
    private void ScanLib(string libName, bool force)
    {
        MediaLibScanner.Scan(libName, force);
        PollScan();
    }

    /// <summary>刷新扫描状态行（同 Web pollScan：进行中「⏳」、结束「✓」），进行中每 1.5 秒再看一次，结束即停。</summary>
    private void PollScan()
    {
        var (scanning, status) = MediaLibScanner.State();
        if (_statusBlock != null)
        {
            _statusBlock.Text = status.Length == 0 ? "" : (scanning ? "⏳ " : "✓ ") + status;
            _statusBlock.Visibility = status.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
        if (_wasScanning && !scanning)
            ScanDone?.Invoke();
        _wasScanning = scanning;
        if (scanning)
            _scanTimer.Start();
        else
            _scanTimer.Stop();
    }

    private static Brush Res(string key, Brush fallback) =>
        Application.Current?.TryFindResource(key) as Brush ?? fallback;
}

/// <summary>简单文本输入对话框（系统窗口兜底；正常走 InAppDialog.Prompt 程序内覆盖层）。</summary>
public class InputDialog : Window
{
    public string Value { get; private set; } = "";

    public InputDialog(string title, string prompt)
    {
        Title = title;
        Width = 380;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = (Brush)Application.Current.Resources["WindowBrush"];
        ResizeMode = ResizeMode.NoResize;

        var panel = new StackPanel { Margin = new Thickness(20, 16, 20, 16) };
        panel.Children.Add(new TextBlock { Text = prompt, Margin = new Thickness(0, 0, 0, 8) });
        var input = new TextBox();
        panel.Children.Add(input);
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0),
        };
        // 同 Web .modal-btns：取消在左、确定在右
        var cancel = new Button { Content = I18n.Tr("取消"), MinWidth = 80, IsCancel = true };
        var ok = new Button
        {
            Content = I18n.Tr("确定"), MinWidth = 80, Margin = new Thickness(8, 0, 0, 0), IsDefault = true,
        };
        if (Application.Current?.TryFindResource("AccentButton") is Style accent)
            ok.Style = accent;
        ok.Click += (_, _) =>
        {
            Value = input.Text;
            DialogResult = true;
        };
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        panel.Children.Add(buttons);
        Content = panel;
        Loaded += (_, _) => input.Focus();
    }
}
