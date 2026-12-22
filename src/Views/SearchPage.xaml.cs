using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using R18MediaLibrary.Core;
using R18MediaLibrary.Services;

namespace R18MediaLibrary.Views;

/// <summary>搜索结果条目（AS 论坛一个帖子，内联展示其网盘卡片与自动检测状态）。</summary>
public class SearchResultItem : INotifyPropertyChanged
{
    public string Title { get; init; } = "";
    public string Minor { get; init; } = "";
    public string Snippet { get; init; } = "";
    public string Url { get; init; } = "";
    public string ThumbUrl { get; init; } = "";

    // 自动扫描进度标记（非绑定，仅供逻辑判断，避免重复扫描）
    public bool Scanning;
    public bool Scanned;
    /// <summary>已确认下不了的帖子（<see cref="AsDeadPosts"/> 的 reason，空 = 不是）：自动扫描跳过，点击仍可重扫。</summary>
    public string Dead = "";

    /// <summary>本帖子抓取到的网盘卡片（按域名分组）。</summary>
    public ObservableCollection<HostCardItem> Hosts { get; } = [];

    private ImageSource? _thumb;
    public ImageSource? Thumb
    {
        get => _thumb;
        set { _thumb = value; OnPropertyChanged(); }
    }

    private string _scanText = "";
    public string ScanText
    {
        get => _scanText;
        set { _scanText = value; OnPropertyChanged(); }
    }

    private Brush _scanBrush = Brushes.Gray;
    public Brush ScanBrush
    {
        get => _scanBrush;
        set { _scanBrush = value; OnPropertyChanged(); }
    }

    private Visibility _hostsVisibility = Visibility.Collapsed;
    public Visibility HostsVisibility
    {
        get => _hostsVisibility;
        set { _hostsVisibility = value; OnPropertyChanged(); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>网盘卡片下单条链接的检测状态：待检测 → 检测中… → 有效/失效/已暂停，让用户能明确看到具体是哪一条链接失效。</summary>
public class LinkStatusItem : INotifyPropertyChanged
{
    public string Url { get; init; } = "";

    private string _statusText = "";
    public string StatusText
    {
        get => _statusText;
        set { _statusText = value; OnPropertyChanged(); }
    }

    private Brush _statusBrush = Brushes.Gray;
    public Brush StatusBrush
    {
        get => _statusBrush;
        set { _statusBrush = value; OnPropertyChanged(); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>下载网站卡片：host -> 链接组与检测状态。</summary>
public class HostCardItem : INotifyPropertyChanged
{
    public string Host { get; init; } = "";
    public List<string> Urls { get; init; } = [];
    public string CountText { get; init; } = "";

    /// <summary>逐条链接的检测状态，供 UI 显示具体是哪一条失效（与 Urls 同序）。</summary>
    public ObservableCollection<LinkStatusItem> Links { get; } = [];

    /// <summary>null=检测中 / true=全部有效 / false=失效或部分 / "queued"=已加入下载。</summary>
    public object? Status { get; set; }

    private string _statusText = "";
    public string StatusText
    {
        get => _statusText;
        set { _statusText = value; OnPropertyChanged(); }
    }

    private Brush _statusBrush = Brushes.Gray;
    public Brush StatusBrush
    {
        get => _statusBrush;
        set { _statusBrush = value; OnPropertyChanged(); }
    }

    // 检测通过后允许在列表中直接点击下载
    private bool _canDownload;
    public bool CanDownload
    {
        get => _canDownload;
        set { _canDownload = value; OnPropertyChanged(); OnPropertyChanged(nameof(DownloadVisibility)); }
    }

    public Visibility DownloadVisibility => CanDownload ? Visibility.Visible : Visibility.Collapsed;

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>社团作品列表条目（RG 搜索结果）。</summary>
public class MakerWorkItem : INotifyPropertyChanged
{
    public string WorkId { get; init; } = "";
    public string Title { get; init; } = "";
    public string ThumbUrl { get; init; } = "";

    /// <summary>作品类型（右上角角标，Web .badge.type）；空 = 不显示角标。</summary>
    public string TypeText { get; init; } = "";
    public Visibility TypeBadgeVisibility => TypeText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    /// <summary>不喜欢按钮的位置：有类型角标时排在角标下面（Web .dislike.below-type 的 top: 30px）。</summary>
    public Thickness DislikeMargin => TypeText.Length > 0 ? new Thickness(6, 30, 6, 6) : new Thickness(6);

    /// <summary>已在库（works 表已有记录）：卡片置灰降亮。</summary>
    public bool InLib { get; init; }

    /// <summary>在库状态文本（下载中/已下载/已品悦），仅 InLib 时显示。</summary>
    public string StateText { get; init; } = "";

    /// <summary>卡片不透明度：已在库 / 下载中 / 不喜欢 / AS·无（均无需再 AS 搜索）的作品降到 0.5 以示区别（Web .card.dim）。</summary>
    public double CardOpacity => Dimmed ? 0.5 : 1.0;

    /// <summary>置灰：降亮且悬停不描边（Web .card.dim / .card.dim:hover）。</summary>
    public bool Dimmed => InLib || DownActive || Disliked || AsEmpty;

    // AS·无：命中 7 天缓存或本次扫出无结果 → 卡片置灰，角标显示可再扫倒计时
    private bool _asEmpty;
    public bool AsEmpty
    {
        get => _asEmpty;
        set { _asEmpty = value; OnPropertyChanged(); OnPropertyChanged(nameof(CardOpacity)); OnPropertyChanged(nameof(Dimmed)); }
    }
    /// <summary>AS·无 缓存到期（可再次扫描）的时刻，用于倒计时显示。</summary>
    public DateTime AsExpiry { get; set; }

    // 不喜欢：命中的作品跳过 AS 扫描、直接置灰，可随时取消
    private bool _disliked;
    public bool Disliked
    {
        get => _disliked;
        set
        {
            _disliked = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CardOpacity));
            OnPropertyChanged(nameof(Dimmed));
            OnPropertyChanged(nameof(DislikeBg));
            OnPropertyChanged(nameof(DislikeTip));
            OnPropertyChanged(nameof(DislikeIconOpacity));
        }
    }

    /// <summary>不喜欢按钮：仅对未在库且非下载状态的作品显示（在库/下载中本就无需 AS 搜索）。</summary>
    public Visibility DislikeBtnVisibility => !InLib && !DownActive ? Visibility.Visible : Visibility.Collapsed;
    public Brush DislikeBg => Disliked ? new SolidColorBrush(Color.FromArgb(0xEB, 0xDC, 0x3C, 0x3C))
                                       : new SolidColorBrush(Color.FromArgb(0x80, 0, 0, 0));
    public string DislikeTip => Disliked ? I18n.Tr("取消不喜欢") : I18n.Tr("不喜欢");
    public double DislikeIconOpacity => Disliked ? 1.0 : 0.7;

    // 下载状态角标（与下载页同步）：加入下载后展示 待下载 / 下载中 N/M / 解压中 X% / 已完成 …，优先于 AS/在库角标
    private bool _downActive;
    public bool DownActive
    {
        get => _downActive;
        set
        {
            _downActive = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CardOpacity));
            OnPropertyChanged(nameof(Dimmed));
            OnPropertyChanged(nameof(LibBadgeVisibility));
            OnPropertyChanged(nameof(AsBadgeVisibility));
            OnPropertyChanged(nameof(DownBadgeVisibility));
            OnPropertyChanged(nameof(DislikeBtnVisibility));
            OnPropertyChanged(nameof(PickEnabled));
            if (value)
                Picked = false;   // 进了下载列表：移出选择（Web dlLockPick）
        }
    }

    // 多选（Web .mcard-actions button.pick）：已在库 / 下载中不可选；不用等 AS 扫描（批量下载走自动下载，服务端自己搜论坛）
    private bool _picked;
    public bool Picked
    {
        get => _picked;
        set
        {
            if (_picked == value)
                return;
            _picked = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(PickText));
        }
    }
    public bool PickEnabled => !InLib && !DownActive;
    public string PickText => Picked ? "☑" : "☐";

    private string _downText = "";
    public string DownText
    {
        get => _downText;
        set { _downText = value; OnPropertyChanged(); }
    }

    private Brush _downBrush = Brushes.Gray;
    public Brush DownBrush
    {
        get => _downBrush;
        set { _downBrush = value; OnPropertyChanged(); }
    }

    public Visibility LibBadgeVisibility => !DownActive && InLib ? Visibility.Visible : Visibility.Collapsed;
    public Visibility AsBadgeVisibility => !DownActive && !InLib ? Visibility.Visible : Visibility.Collapsed;
    public Visibility DownBadgeVisibility => DownActive ? Visibility.Visible : Visibility.Collapsed;

    private ImageSource? _thumb;
    public ImageSource? Thumb
    {
        get => _thumb;
        set { _thumb = value; OnPropertyChanged(); }
    }

    // AS 扫描状态（仅未在库作品）：待扫描 → 扫描中 → AS·N帖 / AS·无 / AS·失败
    private string _asStatusText = "";
    public string AsStatusText
    {
        get => _asStatusText;
        set { _asStatusText = value; OnPropertyChanged(); }
    }

    private Brush _asStatusBrush = Brushes.Gray;
    public Brush AsStatusBrush
    {
        get => _asStatusBrush;
        set { _asStatusBrush = value; OnPropertyChanged(); OnPropertyChanged(nameof(AsBadgeBg)); }
    }

    // AS 角标底色（Web runMakerScans）：命中帖子 rgba(34,160,80,.88)、失败 rgba(180,60,60,.88)、其余 .badge 默认 rgba(0,0,0,.62)；
    // 文字一律 #f3f3f3。AsStatusBrush 仍是代码里表达状态的那一笔，这里按它的颜色映射成底色
    private static readonly Brush AsOkBg = Frozen(Color.FromArgb(0xE0, 34, 160, 80));
    private static readonly Brush AsFailBg = Frozen(Color.FromArgb(0xE0, 180, 60, 60));
    private static readonly Brush AsIdleBg = Frozen(Color.FromArgb(0x9E, 0, 0, 0));
    public Brush AsBadgeBg => (_asStatusBrush as SolidColorBrush)?.Color switch
    {
        { R: 0x4a, G: 0xde, B: 0x80 } => AsOkBg,     // GreenBrush
        { R: 0xf8, G: 0x71, B: 0x71 } => AsFailBg,   // RedBrush
        _ => AsIdleBg,
    };

    private static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    // 卡内常驻按钮（Web .mk-foot .mcard-actions：[结果列表][自动下载]）：默认禁用，AS 扫出帖子后才可用
    private bool _asHasPosts;
    public bool AsHasPosts
    {
        get => _asHasPosts;
        set { _asHasPosts = value; OnPropertyChanged(); OnPropertyChanged(nameof(AutoEnabled)); }
    }

    private string _autoText = "";
    /// <summary>
    /// 卡内「自动下载」按钮文案：自动下载 → 入队中… → 已入队（入队后保持禁用，避免重复入队）。
    /// 入队交给服务端同一条流水线（WebServer.StartAutoDownloadAsync，即 Web /api/autodownload），由它去找下载源。
    /// </summary>
    public string AutoText
    {
        get => _autoText.Length > 0 ? _autoText : I18n.Tr("自动下载");
        set { _autoText = value; OnPropertyChanged(); OnPropertyChanged(nameof(AutoEnabled)); }
    }

    public bool AutoEnabled => AsHasPosts && _autoText.Length == 0;
    public string ListText => I18n.Tr("结果列表");

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>搜索页（对应 Python 版 select_UI.py）。</summary>
public partial class SearchPage : UserControl
{
    private readonly ObservableCollection<SearchResultItem> _results = [];
    private readonly ObservableCollection<MakerWorkItem> _makerWorks = [];

    private string? _selectId;
    private DlWork? _workData;       // 当前搜索作品的 DL API 数据，加入下载时写入 works 表
    private bool _asmrForCurrent;    // 当前作品是否走 asmr.one：SOU + 优先 asmr + asmr.one 确实有该作品
    private int _searchGeneration;   // 作品（AS 帖子）搜索代际：新一轮作品搜索作废旧缩略图/帖子扫描
    private int _makerGeneration;    // 社团（RG）搜索代际：独立于作品搜索，使社团扫描可在后台持续
    // 用户点击下载后暂停链接校验：已选定下载源，无需再消耗网络去检测其余网盘/帖子。
    // 新搜索或用户手动点击帖子扫描时解除。
    private volatile bool _checksPaused;
    // 与 _checksPaused 配合：取消正在进行中的网络请求（HTTP GET/POST），
    // 让点击下载后校验立即中止，而不是等当前这一条链接的请求超时才停下。
    private CancellationTokenSource _checkCts = new();

    // 社团（RG）搜索状态
    private bool _fromMaker;         // 当前 AS 结果是否来自社团作品列表（决定返回去向）
    private string? _makerId;
    private string? _catalogUrl;     // fsr 搜索/筛选列表页 URL（与社团搜索复用同一作品网格与翻页逻辑）
    private int _makerPage;          // 已加载到第几页（0=未加载）
    private bool _makerHasMore;
    private bool _makerLoading;
    private bool _makerReady;        // 首页作品已取到：之前不显示「自动下载」「监控社团」（Web 等首页返回再显示）
    private string _makerCountText = "";   // 社团网格的计数行「N 个作品」，从帖子列表返回时恢复（Web makerState.countText）
    private DateTime _makerRetryAfter;     // 翻页失败后的退避：这之前不再请求（Web pagedObserver 的 5 秒）

    // 未在库作品的 AS 扫描队列：按 3 秒间隔逐个探测可下载性
    private readonly Queue<MakerWorkItem> _scanQueue = new();
    private bool _makerScanning;

    // 自动下载（社团/目录作品网格）：开启后 AS 扫描命中帖子即交服务端自动下载（同 Web toggleAutoAll），
    // 无需逐个点开。开启时弹窗选定一次媒体库（没有媒体库就落点留空照样开），本次开启期间所有自动下载都进该库。
    private bool _autoDownload;
    private bool _makerWatched;      // 当前社团是否已在 DLsite 社团监控里（工具栏「✓ 已监控」）
    private string? _autoDownFolder;
    private string? _autoDownLib;
    // 自动下载自主翻页单实例守卫：逐页推进（等当前页 AS 扫完再翻页），避免并发翻页循环
    private bool _autoLoadingPages;

    // 当前搜索来源："dlsite"（作品号/社团号/目录页）、"fanbox"（pawchive 作家）、
    // "fanboxcc"（fanbox.cc 官方站，「账号访问」里登录了 FANBOX 才有，下拉里写成「FANBOX（账号名）」）、
    // "ehentai"（画廊）或 "pixiv"（插画/漫画/动图）。
    // 各来源共用同一条搜索栏，结果区互斥显示（对齐 Web 端 renderSearchArea 的来源下拉）。
    private string _source = SourceDlsite;
    // 下拉选项的完整 Tag：多账号的来源写成「种类:账号」（fanboxcc:用户号 / pixiv:用户号），_source 只存种类
    private string _sourceTag = SourceDlsite;
    private const string SourceDlsite = "dlsite";
    private const string SourceFanbox = "fanbox";
    private const string SourceFanboxCc = "fanboxcc";
    private const string SourceEhentai = "ehentai";
    private const string SourcePixiv = "pixiv";
    private const string SourceFantia = "fantia";
    // FANBOX 的两个来源与 Fantia 共用同一个结果区（FanboxView），只是取数的站点不同
    private bool IsFanbox => _source is SourceFanbox or SourceFanboxCc or SourceFantia;
    private bool _buildingSources;   // 重建来源下拉期间不把选中项变化当成用户切来源
    // DLsite 侧最后停在哪个子视图（""=还没搜过 / "results"=帖子结果 / "maker"=社团作品网格），
    // 切到 FANBOX 再切回来时按它原样恢复
    private string _dlsiteLevel = "";

    // FANBOX / E-Hentai / pixiv 结果区：在代码里创建并塞进 XAML 的空容器（见该处注释）
    private readonly FanboxSearchView FanboxView = new();
    private readonly EhentaiSearchView EhentaiView = new();
    private readonly PixivSearchView PixivView = new();

    // 社团卡片与下载页状态同步：每秒把下载列表的聚合状态写回对应卡片角标
    private readonly DispatcherTimer _downSyncTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    // AS·无 倒计时：每秒刷新命中 7 天缓存作品卡片上的可再扫剩余时间
    private readonly DispatcherTimer _asCdTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    public SearchPage()
    {
        InitializeComponent();
        ResultList.ItemsSource = _results;
        MakerList.ItemsSource = _makerWorks;
        _downSyncTimer.Tick += (_, _) => SyncMakerDownloadStates();
        _asCdTimer.Tick += (_, _) => TickAsCountdown();

        FanboxHost.Content = FanboxView;
        EhentaiHost.Content = EhentaiView;
        PixivHost.Content = PixivView;
        // ? 按当前来源打开使用手册对应章节（同 Web help.js 的 helpTopic）
        HelpSlot.Content = HelpPanel.Button(() => _source switch
        {
            SourceFanbox or SourceFanboxCc or SourceFantia => "9",
            SourceEhentai => "10.1",
            SourcePixiv => "10.2",
            _ => "7",
        });

        // FANBOX 结果区的计数与返回按钮由本页的搜索栏统一呈现
        FanboxView.StatusChanged += text =>
        {
            if (IsFanbox)
                SetCount(text);
        };
        FanboxView.BackAvailabilityChanged += available =>
        {
            FanboxBackButton.Content = FanboxView.BackLabel;
            FanboxBackButton.Visibility =
                available && IsFanbox ? Visibility.Visible : Visibility.Collapsed;
        };
        // 详情页的「下载」也在本页的搜索栏上，文案/可用性随作品状态变
        FanboxView.DetailDownloadChanged += SyncFanboxDownloadButton;

        // E-Hentai 结果区的计数与返回按钮同样由本页的搜索栏统一呈现
        EhentaiView.StatusChanged += text =>
        {
            if (_source == SourceEhentai)
                SetCount(text);
        };
        EhentaiView.BackAvailabilityChanged += available =>
        {
            EhentaiBackButton.Content = EhentaiView.BackLabel;
            EhentaiBackButton.Visibility =
                available && _source == SourceEhentai ? Visibility.Visible : Visibility.Collapsed;
        };
        // 详情页的「下载 / 打开」也在本页的搜索栏上，文案/可用性随画廊状态变
        EhentaiView.DetailDownloadChanged += SyncEhentaiDetailButtons;

        // pixiv 结果区的计数与「下载 / 返回」按钮同样由本页的搜索栏统一呈现
        // 详情页点作者 / 标签：填进搜索框并查询（对齐 Web pxGotoQuery）
        PixivView.QueryRequested += async text =>
        {
            InputBox.Text = text;
            await RunSearchAnyAsync();
        };
        PixivView.StatusChanged += text =>
        {
            if (_source == SourcePixiv)
                SetCount(text);
        };
        PixivView.BackAvailabilityChanged += available =>
        {
            PixivBackButton.Content = PixivView.BackLabel;
            PixivBackButton.Visibility =
                available && _source == SourcePixiv ? Visibility.Visible : Visibility.Collapsed;
        };
        PixivView.DetailDownloadChanged += SyncPixivDownloadButton;

        BuildSourceBox();
        RetranslateUi();
        I18n.LanguageChanged += RetranslateUi;
        // 在「账号访问」里登录/退出 FANBOX、或检测到了新的账号名：来源下拉随之增减/改名
        AccountService.Changed += () => Dispatcher.BeginInvoke(new Action(BuildSourceBox));
    }

    /// <summary>
    /// 来源下拉的选项（顺序即显示顺序，对齐 Web 的 SEARCH_SOURCES / searchSources）。
    /// FANBOX：「FANBOX」（pawchive 归档）之后，每个已登录的 FANBOX 账号各一项「FANBOX（账号名）」（多账号并行使用）；
    /// pixiv：有账号时每个账号各一项「pixiv（账号名）」，一个都没有时是匿名的「pixiv」。
    /// 正选着的账号退出了登录，就退回同类的第一项（FANBOX 退回 pawchive）。
    /// </summary>
    private void BuildSourceBox()
    {
        _buildingSources = true;
        SourceBox.Items.Clear();
        SourceBox.Items.Add(new ComboBoxItem { Content = "DLsite", Tag = SourceDlsite });
        SourceBox.Items.Add(new ComboBoxItem { Content = "Pawchive（FANBOX）", Tag = SourceFanbox });
        foreach (var a in FanboxSource.OfficialAccounts)
            SourceBox.Items.Add(new ComboBoxItem { Content = FanboxSource.OfficialLabel(a), Tag = $"{SourceFanboxCc}:{a.UserId}" });
        // Fantia：同 pixiv，有账号时每个账号一项，一个都没有时是匿名的「Fantia」
        var fantiaAccounts = FanboxSource.FantiaAccounts;
        if (fantiaAccounts.Count == 0)
            SourceBox.Items.Add(new ComboBoxItem { Content = "Fantia", Tag = SourceFantia });
        foreach (var a in fantiaAccounts)
            SourceBox.Items.Add(new ComboBoxItem { Content = FanboxSource.FantiaLabel(a), Tag = $"{SourceFantia}:{a.UserId}" });
        SourceBox.Items.Add(new ComboBoxItem { Content = "E-Hentai", Tag = SourceEhentai });
        var pixivAccounts = SiteAccounts.List(AccountService.Pixiv);
        if (pixivAccounts.Count == 0)
            SourceBox.Items.Add(new ComboBoxItem { Content = "Pixiv", Tag = SourcePixiv });
        foreach (var a in pixivAccounts)
            SourceBox.Items.Add(new ComboBoxItem { Content = $"Pixiv（{a.DisplayName}）", Tag = $"{SourcePixiv}:{a.UserId}" });
        _buildingSources = false;
        if (SelectSource(_sourceTag))
            return;
        // 选着的项没了（退出了那个账号）：退回同类第一项，FANBOX 官方站退回 pawchive
        var fallback = _source == SourceFanboxCc ? SourceFanbox : _source;
        foreach (var item in SourceBox.Items)
            if (item is ComboBoxItem { Tag: string tag } && KindOf(tag) == fallback && SelectSource(tag))
                return;
        SelectSource(SourceDlsite);
    }

    /// <summary>下拉 Tag 的种类部分（「pixiv:123」→「pixiv」）。</summary>
    private static string KindOf(string tag) => tag.Split(':')[0];

    /// <summary>下拉 Tag 的账号部分（「pixiv:123」→「123」；没有账号为 ""）。</summary>
    private static string AccountOf(string tag) => tag.Contains(':') ? tag[(tag.IndexOf(':') + 1)..] : "";

    /// <summary>在下拉里选中某个来源（会触发 SelectionChanged）；下拉里没有这一项时返回 false。</summary>
    private bool SelectSource(string key)
    {
        foreach (var item in SourceBox.Items)
            if (item is ComboBoxItem { Tag: string tag } box && tag == key)
            {
                SourceBox.SelectedItem = box;
                return true;
            }
        return false;
    }

    private void SourceBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_buildingSources || SourceBox.SelectedItem is not ComboBoxItem item || item.Tag is not string key)
            return;
        if (key == _sourceTag)
            return;
        _sourceTag = key;
        _source = KindOf(key);
        // FANBOX 各来源共用一个结果区：换了站点/账号就清空（作家键两边不通用，不同账号能看的投稿也不同）
        if (IsFanbox)
            FanboxView.SetOfficial(_source switch
            {
                SourceFanboxCc => AccountOf(key),
                SourceFantia => FanboxSource.FantiaKey(AccountOf(key)),
                _ => null,
            });
        if (_source == SourcePixiv)
            PixivView.SetAccount(AccountOf(key));
        ApplySource();
    }

    /// <summary>
    /// 切来源：换输入框提示，互斥显示两套结果区，并把各来源专属的按钮/横幅归位。
    /// 先把两边的专属控件全部收起，再只恢复当前来源该有的，避免切换后残留另一来源的按钮。
    /// </summary>
    private void ApplySource()
    {
        ApplyInputHint();

        // 全部收起
        WorkPane.Visibility = Visibility.Collapsed;
        MakerPane.Visibility = Visibility.Collapsed;
        FanboxHost.Visibility = Visibility.Collapsed;
        EhentaiHost.Visibility = Visibility.Collapsed;
        PixivHost.Visibility = Visibility.Collapsed;
        AsmrBanner.Visibility = Visibility.Collapsed;
        AutoDownloadButton.Visibility = Visibility.Collapsed;
        DlsiteWatchButton.Visibility = Visibility.Collapsed;
        BackButton.Visibility = Visibility.Collapsed;
        FanboxBackButton.Visibility = Visibility.Collapsed;
        FanboxDownloadButton.Visibility = Visibility.Collapsed;
        EhentaiBackButton.Visibility = Visibility.Collapsed;
        EhentaiDownloadButton.Visibility = Visibility.Collapsed;
        EhentaiOpenButton.Visibility = Visibility.Collapsed;
        PixivBackButton.Visibility = Visibility.Collapsed;
        PixivDownloadButton.Visibility = Visibility.Collapsed;
        CountText.Visibility = Visibility.Collapsed;

        if (_source == SourceDlsite)
        {
            // 恢复上次停留的 DLsite 子视图（ShowResultsPage / ShowMakerPage 会一并处理专属按钮）
            if (_dlsiteLevel == "maker")
                ShowMakerPage();
            else if (_dlsiteLevel == "results")
                ShowResultsPage();
            return;
        }

        if (_source == SourcePixiv)
        {
            PixivHost.Visibility = Visibility.Visible;
            SetCount(PixivView.CurrentStatus);
            PixivBackButton.Content = PixivView.BackLabel;
            PixivBackButton.Visibility = PixivView.CanGoBack ? Visibility.Visible : Visibility.Collapsed;
            SyncPixivDownloadButton();
            return;
        }

        if (_source == SourceEhentai)
        {
            EhentaiHost.Visibility = Visibility.Visible;
            SetCount(EhentaiView.CurrentStatus);
            EhentaiBackButton.Content = EhentaiView.BackLabel;
            EhentaiBackButton.Visibility = EhentaiView.CanGoBack ? Visibility.Visible : Visibility.Collapsed;
            SyncEhentaiDetailButtons();
            return;
        }

        FanboxHost.Visibility = Visibility.Visible;
        SetCount(FanboxView.CurrentStatus);
        FanboxBackButton.Content = FanboxView.BackLabel;
        FanboxBackButton.Visibility = FanboxView.CanGoBack ? Visibility.Visible : Visibility.Collapsed;
        SyncFanboxDownloadButton();
    }

    /// <summary>计数行（Web .count）：只放计数，空时整行收起。</summary>
    private void SetCount(string text)
    {
        CountText.Text = text;
        CountText.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// 详情「下载」三个来源同一套样式（Web：可下载时 .primary，已下载 / 下载中 / 未赞助 / 入队中是普通的禁用按钮，
    /// 不留半透明的蓝底）。
    /// </summary>
    private void ApplyDetailDownloadStyle(Button button, bool enabled) =>
        button.Style = TryFindResource(enabled ? "AccentButton" : typeof(Button)) as Style;

    /// <summary>把 FANBOX 详情页那颗「下载」的文案/可用性/显隐同步到搜索栏（只在详情层、详情取到后出现）。</summary>
    private void SyncFanboxDownloadButton()
    {
        FanboxDownloadButton.Content = FanboxView.DetailDownloadLabel;
        FanboxDownloadButton.IsEnabled = FanboxView.DetailDownloadEnabled;
        ApplyDetailDownloadStyle(FanboxDownloadButton, FanboxView.DetailDownloadEnabled);
        FanboxDownloadButton.Visibility =
            IsFanbox && FanboxView.CanDownloadDetail
                ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>把 Pixiv 详情页那颗「下载」的文案/可用性/显隐同步到搜索栏（只在详情层、详情取到后出现）。</summary>
    private void SyncPixivDownloadButton()
    {
        PixivDownloadButton.Content = PixivView.DetailDownloadLabel;
        PixivDownloadButton.IsEnabled = PixivView.DetailDownloadEnabled;
        ApplyDetailDownloadStyle(PixivDownloadButton, PixivView.DetailDownloadEnabled);
        PixivDownloadButton.Visibility =
            _source == SourcePixiv && PixivView.CanDownloadDetail
                ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>把 E-Hentai 详情页的「下载 / 打开」同步到搜索栏（只在详情层、画廊信息取到后出现）。</summary>
    private void SyncEhentaiDetailButtons()
    {
        var show = _source == SourceEhentai && EhentaiView.CanDownloadDetail;
        EhentaiDownloadButton.Content = EhentaiView.DetailDownloadLabel;
        EhentaiDownloadButton.IsEnabled = EhentaiView.DetailDownloadEnabled;
        ApplyDetailDownloadStyle(EhentaiDownloadButton, EhentaiView.DetailDownloadEnabled);
        EhentaiDownloadButton.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        EhentaiOpenButton.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>各来源的输入框占位提示（对齐 Web 的 SEARCH_SOURCES.placeholder，逐字一致）。</summary>
    private string SourceHint(string source) => source switch
    {
        SourceFanbox => FanboxSearchView.InputHint,
        SourceFanboxCc => FanboxSearchView.OfficialInputHint,
        SourceFantia => AccountOf(_sourceTag).Length > 0
            ? FanboxSearchView.FantiaAccountInputHint : FanboxSearchView.FantiaInputHint,
        SourceEhentai => EhentaiSearchView.InputHint,
        SourcePixiv => PixivSearchView.InputHint,
        _ => I18n.Tr("作品号(RJ/BJ/VJ)、社团号(RG) 或 DLsite 链接"),
    };

    /// <summary>输入框提示：主题把 TextBox 的 Tag 画成水印（Web placeholder），同时留作 ToolTip。</summary>
    private void ApplyInputHint()
    {
        var hint = SourceHint(_source);
        InputBox.Tag = hint;
        InputBox.ToolTip = hint;
    }

    /// <summary>
    /// 开关按钮的激活态外观：on=强调色底+白字（等价 Web 的 .icon-btn.on，同 FANBOX 的「✓ 已监控」）；
    /// off 清掉本地值回到主题按钮样式（保留悬停描边）。
    /// </summary>
    private void ApplyToggleState(Button btn, bool on)
    {
        if (!on)
        {
            btn.ClearValue(BackgroundProperty);
            btn.ClearValue(BorderBrushProperty);
            btn.ClearValue(ForegroundProperty);
            return;
        }
        btn.Background = TryFindResource("AccentBrush") as Brush ?? Brushes.DodgerBlue;
        btn.BorderBrush = TryFindResource("AccentBrush") as Brush;
        btn.Foreground = Brushes.White;
    }

    private void RetranslateUi()
    {
        SearchButton.Content = I18n.Tr("查询");
        FanboxBackButton.Content = FanboxView.BackLabel;
        FanboxDownloadButton.Content = FanboxView.DetailDownloadLabel;
        EhentaiBackButton.Content = EhentaiView.BackLabel;
        EhentaiDownloadButton.Content = EhentaiView.DetailDownloadLabel;
        EhentaiOpenButton.Content = I18n.Tr("打开");
        EhentaiOpenButton.ToolTip = I18n.Tr("在站点打开");
        PixivBackButton.Content = PixivView.BackLabel;
        PixivDownloadButton.Content = PixivView.DetailDownloadLabel;
        BackButton.Content = I18n.Tr("返回");
        SetAutoDownload(_autoDownload);
        if (DlsiteWatchButton.IsEnabled)
            SyncDlsiteWatchButton(DlsiteWatchButton.Visibility == Visibility.Visible);
        ApplyInputHint();
    }

    /// <summary>由下载管理页"重新搜索"触发：填入番号并自动搜索。</summary>
    public async void SearchFor(string workId)
    {
        // 番号重搜固定走 DLsite 来源（下拉同步归位）
        if (_source != SourceDlsite)
        {
            SourceBox.SelectedIndex = 0;   // 触发 SelectionChanged → ApplySource
            _source = _sourceTag = SourceDlsite;
            ApplySource();
        }
        InputBox.Text = workId;
        await RunSearchAsync();
    }

    private async void SearchButton_Click(object sender, RoutedEventArgs e) => await RunSearchAnyAsync();

    private async void InputBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            await RunSearchAnyAsync();
    }

    /// <summary>查询入口：按当前来源分流到 DLsite / FANBOX（含 Fantia）/ E-Hentai / pixiv 的搜索。</summary>
    private Task RunSearchAnyAsync() => _source switch
    {
        SourceFanbox or SourceFanboxCc or SourceFantia => FanboxView.RunSearchAsync(InputBox.Text),
        SourceEhentai => EhentaiView.RunSearchAsync(InputBox.Text),
        SourcePixiv => PixivView.RunSearchAsync(InputBox.Text),
        _ => RunSearchAsync(),
    };

    /// <summary>搜索栏返回按钮：pixiv 从详情回到作品网格。</summary>
    private void PixivBack_Click(object sender, RoutedEventArgs e) => PixivView.GoBack();

    /// <summary>搜索栏「下载」：入队 pixiv 详情页当前这一件。</summary>
    private void PixivDownload_Click(object sender, RoutedEventArgs e) => PixivView.DownloadDetail();

    /// <summary>搜索栏返回按钮：按 FANBOX 当前层级回上一层（详情 → 作品列表 → 作家列表）。</summary>
    private void FanboxBack_Click(object sender, RoutedEventArgs e) => FanboxView.GoBack();

    /// <summary>搜索栏「下载」：入队 FANBOX 详情页当前这一篇。</summary>
    private void FanboxDownload_Click(object sender, RoutedEventArgs e) => FanboxView.DownloadDetail();

    /// <summary>
    /// 由作家监控页的「打开主页」触发：切到 FANBOX 来源并直接进这位作家的主页。
    /// 监控只走 pawchive，故固定切到「FANBOX」那一项（不是官方站）。
    /// </summary>
    public void OpenFanboxArtist(string artistId, string artistName)
    {
        if (_source != SourceFanbox)
            SelectSource(SourceFanbox);   // 触发 SelectionChanged → SetOfficial(false) + ApplySource
        FanboxView.OpenArtist(artistId, artistName);
    }

    /// <summary>
    /// 作品监控 → Pixiv 的「查看收藏」：切到「Pixiv（该账号）」来源、输入框留空查询，即列出该账号的收藏
    /// （对齐 Web watch.js 的 pxGotoFavorites）。账号已不在下拉里时什么也不做。
    /// </summary>
    public void OpenPixivFavorites(string userId)
    {
        var tag = SourcePixiv + ":" + userId;
        if (_sourceTag != tag && !SelectSource(tag))
            return;
        InputBox.Text = "";
        _ = PixivView.RunSearchAsync("");
    }

    /// <summary>搜索栏返回按钮：E-Hentai 的详情回画廊网格。</summary>
    private void EhentaiBack_Click(object sender, RoutedEventArgs e) => EhentaiView.GoBack();

    /// <summary>搜索栏「下载」：入队 E-Hentai 详情页当前这一本。</summary>
    private void EhentaiDownload_Click(object sender, RoutedEventArgs e) => EhentaiView.DownloadDetail();

    /// <summary>搜索栏「打开」：在系统浏览器里打开当前画廊（桌面固有能力，Web 端是普通超链接）。</summary>
    private void EhentaiOpen_Click(object sender, RoutedEventArgs e) => EhentaiView.OpenDetailInBrowser();

    private void BackButton_Click(object sender, RoutedEventArgs e)
    {
        // 结果列表（来自社团）→ 社团作品列表
        if (WorkPane.Visibility == Visibility.Visible && _fromMaker)
            ShowMakerPage();
    }

    /// <summary>切到帖子列表（Web showWorkPane）：计数行留空（同 Web runWorkSearch），从社团/目录点进来的才有「返回」。</summary>
    private void ShowResultsPage()
    {
        _dlsiteLevel = "results";
        WorkPane.Visibility = Visibility.Visible;
        MakerPane.Visibility = Visibility.Collapsed;
        BackButton.Visibility = _fromMaker ? Visibility.Visible : Visibility.Collapsed;
        BackButton.Content = I18n.Tr("返回");   // 所有来源的返回一律「返回」
        // 仅当当前作品确认走 asmr.one 时，结果页顶部展示 asmr.one 直链下载横幅
        AsmrBanner.Visibility = _asmrForCurrent ? Visibility.Visible : Visibility.Collapsed;
        // 自动下载按钮仅在社团/目录作品网格上有意义
        AutoDownloadButton.Visibility = Visibility.Collapsed;
        DlsiteWatchButton.Visibility = Visibility.Collapsed;
        SetCount("");
    }

    /// <summary>
    /// 切到社团/目录作品网格（Web showMakerPane / goBackToMaker）：恢复「N 个作品」计数行；
    /// 「自动下载」「监控社团」只在首页作品取到之后出现。
    /// </summary>
    private void ShowMakerPage()
    {
        _dlsiteLevel = "maker";
        // 搜索框回到网格本来的查询（社团号 / 列表页链接），而不是刚才点进去的作品号（Web goBackToMaker）
        if ((_catalogUrl ?? _makerId) is { } query)
            InputBox.Text = query;
        WorkPane.Visibility = Visibility.Collapsed;
        MakerPane.Visibility = Visibility.Visible;
        BackButton.Visibility = Visibility.Collapsed;
        AsmrBanner.Visibility = Visibility.Collapsed;
        AutoDownloadButton.Visibility = _makerReady ? Visibility.Visible : Visibility.Collapsed;
        SyncDlsiteWatchButton(_makerReady);
        SetCount(_makerCountText);
    }

    // ---------- 社团监控（有新作品自动下载）----------
    // 监控列表、轮询间隔与总开关都在一级导航「作品监控 → DLsite」（WatchPage），这里只留社团网格工具栏上的
    // 「+ 监控社团 / ✓ 已监控」（对齐 Web search.js 的 dlToggleWatch）。数据与轮询在 DlsiteWatchService。

    /// <summary>show=false 一律收起；true 时只在当前网格是社团（不是目录列表）时显示。</summary>
    private void SyncDlsiteWatchButton(bool show)
    {
        if (!show || _makerId == null)
        {
            DlsiteWatchButton.Visibility = Visibility.Collapsed;
            return;
        }
        DlsiteWatchButton.Visibility = Visibility.Visible;
        DlsiteWatchButton.Content = _makerWatched ? I18n.Tr("✓ 已监控") : I18n.Tr("+ 监控社团");
        DlsiteWatchButton.ToolTip = _makerWatched
            ? I18n.Tr("点击取消监控这个社团")
            : I18n.Tr("添加后按设定的间隔轮询，这个社团发新作品时自动下载");
        ApplyToggleState(DlsiteWatchButton, _makerWatched);   // 已监控 = 强调色填充 + 白字（Web .icon-btn.on）
    }

    private async void DlsiteWatch_Click(object sender, RoutedEventArgs e)
    {
        if (_makerId is not { } makerId)
            return;
        if (_makerWatched)
        {
            if (!InAppDialog.Confirm(this,
                    I18n.Format(I18n.Tr("不再监控社团「{name}」？\n已经下载的作品不受影响。"), ("name", makerId)),
                    I18n.Tr("确认"), danger: true))
                return;
            DlsiteWatchService.Remove(makerId);
            _makerWatched = false;
            SyncDlsiteWatchButton(true);
            return;
        }

        // 自动下载要有个落点：和手动下载一样先选媒体库，之后每次自动入队都往这里放
        string? folder = null, lib = null;
        if (AppConfig.ReadMediaLibs().Count > 0)
        {
            var dialog = new DownTargetDialog(label: makerId);
            if (!dialog.Show(this))
                return;
            folder = dialog.SelectedFolder;
            lib = dialog.SelectedLib;
        }
        // 现有作品下不下：两张选项卡片（同 Web uiChoice，「只要新作品」在前）；Esc / 点空白 = 取消整个操作
        var how = InAppDialog.Pick(this, I18n.Tr("监控社团"),
            I18n.Format(I18n.Tr("监控社团「{name}」，发布新作品时自动查找下载源并下载。社团现有的作品要一并下载吗？"), ("name", makerId)),
            ("new", "🆕", I18n.Tr("只要新作品"),
                I18n.Tr("从现在起，只下载今后新发布的作品；论坛暂时没有资源的会在之后每轮再找")),
            ("all", "🗂", I18n.Tr("全部下载"),
                I18n.Tr("现有作品也逐个查找下载源并加入下载队列（已在库的跳过，数量多时要跑很久）")));
        if (how is null)
            return;

        DlsiteWatchButton.IsEnabled = false;
        DlsiteWatchButton.Content = I18n.Tr("添加中…");
        var (ok, message) = await DlsiteWatchService.AddAsync(makerId, 0, how == "all", lib, folder);
        DlsiteWatchButton.IsEnabled = true;
        if (_makerId != makerId)
            return;   // 等待期间换了社团
        _makerWatched = ok;
        SyncDlsiteWatchButton(DlsiteWatchButton.Visibility == Visibility.Visible);
        if (ok)
            InAppDialog.Info(this, message, I18n.Tr("提示"));
        else
            InAppDialog.Warn(this, string.IsNullOrEmpty(message) ? I18n.Tr("添加监控失败") : message, I18n.Tr("提示"));
    }

    /// <summary>
    /// 作品监控 → DLsite 的「打开社团」：切到 DLsite 来源并查这个社团的作品网格（对齐 Web dlGotoMaker）。
    /// </summary>
    public async void OpenDlsiteMaker(string makerId)
    {
        if (_source != SourceDlsite)
            SelectSource(SourceDlsite);
        InputBox.Text = makerId;
        await RunSearchAsync();
    }

    /// <summary>搜索入口：识别输入是作品号还是社团号，分流到对应流程。</summary>
    private async Task RunSearchAsync()
    {
        var (kind, id) = DlsiteApi.ParseSearchInput(InputBox.Text);
        switch (kind)
        {
            case SearchKind.Maker:
                await RunMakerSearchAsync(id);
                break;
            case SearchKind.Catalog:
                await RunCatalogSearchAsync(id);
                break;
            case SearchKind.Work:
                _fromMaker = false;
                await RunWorkSearchAsync(id);
                break;
            default:
                // 认不出的输入：提示画在结果区（Web runSearch 的 .empty），不弹窗
                _searchGeneration++;
                _fromMaker = false;
                _results.Clear();
                _asmrForCurrent = false;
                ShowResultsPage();
                SearchEmpty.Show(WorkEmpty, new EmptyState(I18n.Tr("请输入作品号(RJ/BJ/VJ)、社团号(RG) 或 DLsite 链接")));
                break;
        }
    }

    // ---------- 作品搜索（AS 论坛）----------

    /// <summary>
    /// 按作品号搜索 Anime-sharing 论坛并展示结果。
    /// 注意：只递增 _searchGeneration、不触碰 _makerGeneration / _scanQueue，
    /// 使来自社团的后台 AS 扫描能在查看本帖子列表时继续进行。
    /// </summary>
    private async Task RunWorkSearchAsync(string workId)
    {
        _searchGeneration++;   // 作废旧的作品缩略图加载与帖子扫描
        _checksPaused = false;  // 新搜索：解除上次点击下载造成的校验暂停
        var checkToken = RestartCheckCts();
        var generation = _searchGeneration;
        _results.Clear();
        _selectId = workId;
        _asmrForCurrent = false;

        // 先切到帖子列表并画上「正在查询…」（Web runWorkSearch：空态 / 加载 / 报错一律画在结果区，不弹窗）
        ShowResultsPage();
        SearchEmpty.Show(WorkEmpty, new EmptyState(I18n.Tr("正在查询…"), Loading: true));

        // 已下载过的作品提示用户（DB 查询放后台线程，点击搜索后按钮即时响应）
        var existed = await Task.Run(() => Db.Select(
            "SELECT \"work_name\", \"down_time\" FROM \"works\" WHERE \"work_id\" = @w", ("@w", workId)));
        if (generation != _searchGeneration)
            return;
        if (existed is { Count: > 0 })
        {
            var workName = existed[0][0] as string ?? "";
            var downTime = existed[0][1]?.ToString() ?? "";
            if (!InAppDialog.Confirm(this,
                    I18n.Format(I18n.Tr("{id} {name}\n该作品已于 {time} 加入过下载，是否继续？"),
                        ("id", workId), ("name", workName),
                        ("time", downTime.Length > 19 ? downTime[..19] : downTime)),
                    I18n.Tr("确认")))
            {
                SearchEmpty.Show(WorkEmpty, null);
                if (_fromMaker) ShowMakerPage();
                return;
            }
        }

        List<AsSearchResult> results;
        string? failure = null;
        try
        {
            // 先取 DL API 作品数据判定类型；音声(SOU)作品判断是否走 asmr.one
            _workData = await DlsiteApi.GetWorkDataAsync(workId);
            if (generation != _searchGeneration)
                return;
            var isSou = string.Equals(_workData?.WorkType, "SOU", StringComparison.OrdinalIgnoreCase);

            // SOU 且优先来源为 asmr.one：先校验 asmr.one 是否真的有该作品
            if (isSou && AppConfig.SouUsesAsmr)
            {
                // 未配置 asmr 账号：仍显示横幅（点下载时会提示配置），不做可用性校验也不回退论坛
                if (string.IsNullOrEmpty(AppConfig.AsmrUsername) || string.IsNullOrEmpty(AppConfig.AsmrPassword))
                {
                    _asmrForCurrent = true;
                    ResetAsmrBanner();
                    SearchEmpty.Show(WorkEmpty, null);
                    ShowResultsPage();
                    return;
                }
                SearchEmpty.Show(WorkEmpty, new EmptyState(I18n.Tr("正在检查 asmr.one…"), Loading: true));
                var detail = await AsmrApi.GetWorkDetailAsync(AsmrApi.RjToId(workId));
                if (generation != _searchGeneration)
                    return;
                if (detail is { Files.Count: > 0 })
                {
                    // asmr.one 有该作品：直接走直链，不再请求 AS 论坛列表
                    _asmrForCurrent = true;
                    ResetAsmrBanner();
                    SearchEmpty.Show(WorkEmpty, null);
                    ShowResultsPage();   // 空结果列表 + asmr.one 横幅
                    return;
                }
                // asmr.one 查无此作品：自动回退到 Anime-sharing 论坛
                Logger.Info($"{workId} asmr.one 无此作品，回退到 Anime-sharing 搜索");
                SearchEmpty.Show(WorkEmpty, new EmptyState(I18n.Tr("正在查询…"), Loading: true));
            }

            // 请求失败与「没搜到」分开提示（失败时 TrySearchWorkAsync 回 null；文案同 Web /api/search 的 error）
            var found = await AnimeSharing.TrySearchWorkAsync(workId);
            if (found == null)
                failure = I18n.Tr("AS 论坛搜索失败（网络或站点异常），请稍后重试");
            results = found ?? [];
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            results = [];
            failure = I18n.Format(I18n.Tr("查询失败：{error}"), ("error", e.Message));
        }
        if (generation != _searchGeneration)
            return;   // 期间又发起了新搜索

        ResetAsmrBanner();   // 非 asmr 路径：横幅按"是否 SOU 且优先 asmr"决定显隐（此处为隐藏）

        // 出错 / 没搜到：画在结果区（Web showEmpty），停在帖子列表这一层（从社团点进来的照样有「返回」）
        if (failure != null)
        {
            SearchEmpty.Show(WorkEmpty, new EmptyState(failure));
            return;
        }
        if (results.Count == 0)
        {
            SearchEmpty.Show(WorkEmpty, new EmptyState(I18n.Tr("无匹配数据")));
            return;
        }
        SearchEmpty.Show(WorkEmpty, null);

        // 已确认下不了的帖子照样列出（Web /api/search 的 dead），全是这种帖子即记成「AS · 无」
        var dead = await Task.Run(() =>
        {
            var marks = AsDeadPosts.Lookup(results.Select(r => r.Url));
            AsScanCache.Store(workId, results.Count(r => !marks.ContainsKey(r.Url)));
            return marks;
        });
        if (generation != _searchGeneration)
            return;
        foreach (var res in results)
        {
            var item = new SearchResultItem
            {
                Title = res.Title,
                Minor = res.Minor,
                Snippet = TrimSnippet(res.Snippet),
                Url = res.Url,
                ThumbUrl = res.Thumb,
                ScanText = I18n.Tr("待扫描"),
                ScanBrush = (Brush)FindResource("CaptionBrush"),
                Dead = dead.GetValueOrDefault(res.Url, ""),
            };
            if (item.Dead.Length > 0)
                ShowDeadStatus(item);
            _results.Add(item);
        }
        ShowResultsPage();
        _ = LoadThumbnailsAsync(generation);
        _ = AutoScanPostsAsync(workId, generation, checkToken);   // 自动逐帖抓链接 + 检测，命中有效下载即止
    }

    /// <summary>死帖的状态文字（Web：无下载链接 / 链接已失效）。</summary>
    private void ShowDeadStatus(SearchResultItem post)
    {
        var invalid = post.Dead == AsDeadPosts.Invalid;
        post.ScanText = invalid ? I18n.Tr("链接已失效") : I18n.Tr("无下载链接");
        post.ScanBrush = (Brush)FindResource(invalid ? "RedBrush" : "CaptionBrush");
    }

    /// <summary>自动从上到下扫描帖子：抓取网盘链接并检测，命中一个含有效下载的帖子即停止；已确认下不了的帖子跳过。</summary>
    private async Task AutoScanPostsAsync(string workId, int generation, CancellationToken ct)
    {
        var posts = _results.ToList();
        foreach (var post in posts)
        {
            if (ChecksStopped(generation))
                return;
            if (post.Scanned || post.Scanning || post.Dead.Length > 0)
                continue;
            var hasValid = await ScanPostAsync(post, generation, ct);
            if (ChecksStopped(generation))
                return;
            if (hasValid)
                return;   // 已找到含有效下载网盘的帖子，停止继续测试后续帖子
        }
        // 帖子全是死帖：作品记成「AS · 无」，社团网格里的卡片角标随之更新
        if (posts.Count > 0 && posts.All(p => p.Dead.Length > 0))
        {
            await Task.Run(() => AsScanCache.Store(workId, 0));
            var makerItem = _makerWorks.FirstOrDefault(m => m.WorkId == workId);
            if (makerItem is { DownActive: false, InLib: false })
                MarkAsEmpty(makerItem);
        }
    }

    /// <summary>扫描单个帖子：抓取其网盘链接、按域名分组内联展示并逐组检测。返回是否存在全部有效的网盘组。</summary>
    private async Task<bool> ScanPostAsync(SearchResultItem post, int generation, CancellationToken ct)
    {
        post.Scanning = true;
        post.HostsVisibility = Visibility.Collapsed;
        post.Hosts.Clear();
        post.ScanText = I18n.Tr("扫描中…");
        post.ScanBrush = (Brush)FindResource("CaptionBrush");

        // 取帖失败回 null（不算没链接）；真没链接时 TryGetWorkDownUrlsAsync 已把帖子记成死帖
        List<string>? urls;
        try
        {
            urls = (await AnimeSharing.TryGetWorkDownUrlsAsync(post.Url))?.Urls;
        }
        catch (Exception)
        {
            urls = null;
        }
        if (ChecksStopped(generation))
        {
            post.Scanning = false;
            return false;
        }
        if (urls is not { Count: > 0 })
        {
            if (urls != null)
                post.Dead = AsDeadPosts.NoLink;
            post.ScanText = I18n.Tr("无下载链接");
            post.ScanBrush = (Brush)FindResource("CaptionBrush");
            post.Scanning = false;
            post.Scanned = true;
            return false;
        }
        post.Dead = "";

        // 按域名分组，保持链接出现顺序
        var groups = new Dictionary<string, List<string>>();
        foreach (var url in urls)
        {
            var host = HostOf(url);
            if (!groups.TryGetValue(host, out var list))
                groups[host] = list = [];
            list.Add(url);
        }
        var cards = new List<HostCardItem>();
        foreach (var (host, hostUrls) in groups)
        {
            var card = new HostCardItem
            {
                Host = host,
                Urls = hostUrls,
                CountText = I18n.Format(I18n.Tr("{count} 个文件"), ("count", hostUrls.Count)),
                StatusText = I18n.Tr("检测中…"),
                StatusBrush = (Brush)FindResource("CaptionBrush"),
            };
            foreach (var u in hostUrls)
                card.Links.Add(new LinkStatusItem
                {
                    Url = u,
                    StatusText = I18n.Tr("待检测"),
                    StatusBrush = (Brush)FindResource("CaptionBrush"),
                });
            post.Hosts.Add(card);
            cards.Add(card);
        }
        post.HostsVisibility = Visibility.Visible;
        post.ScanText = I18n.Tr("检测中…");
        post.ScanBrush = (Brush)FindResource("CaptionBrush");

        var anyValid = false;
        var checks = new Dictionary<string, bool>();
        foreach (var card in cards)
        {
            if (ChecksStopped(generation))
            {
                if (_checksPaused)
                    foreach (var c in cards)
                        MarkCardPaused(c);   // 把本帖剩余未检测的网盘组标为已暂停
                post.Scanning = false;
                return false;
            }
            await CheckHostAsync(card, generation, ct, checks);
            if (ChecksStopped(generation))
            {
                if (_checksPaused)
                    foreach (var c in cards)
                        MarkCardPaused(c);
                post.Scanning = false;
                return false;
            }
            if (card.Status is true)
                anyValid = true;
        }
        // 记下整帖结论：链接全部检测失效 → 死帖（下次计帖子数、自动扫描都跳过它）；有有效链接 → 撤销
        AsDeadPosts.NoteChecks(post.Url, urls, checks);
        if (urls.All(u => checks.TryGetValue(u, out var ok) && !ok))
            post.Dead = AsDeadPosts.Invalid;
        if (post.Dead.Length > 0)
            ShowDeadStatus(post);
        else
        {
            post.ScanText = anyValid ? I18n.Tr("有有效下载") : I18n.Tr("无有效下载");
            post.ScanBrush = (Brush)FindResource(anyValid ? "GreenBrush" : "YellowBrush");
        }
        post.Scanning = false;
        post.Scanned = true;
        return anyValid;
    }

    // ---------- 社团搜索（DLsite 作品列表）----------

    /// <summary>按社团号（RG）拉取该社团作品列表，展示供用户点选。</summary>
    private async Task RunMakerSearchAsync(string makerId)
    {
        ResetMakerGrid(makerId, null);
        await LoadMakerPageAsync();
    }

    /// <summary>按 DLsite 搜索/筛选列表页（fsr URL）拉取作品列表，复用社团作品网格展示供用户点选。</summary>
    private async Task RunCatalogSearchAsync(string searchUrl)
    {
        ResetMakerGrid(null, searchUrl);
        await LoadMakerPageAsync();
    }

    /// <summary>
    /// 新开一个社团 / 目录作品网格（Web runGridSearch）：清空上一格的状态，结果区画「正在获取作品…」；
    /// 「自动下载」复位为关、「监控社团」先收起，等首页作品回来再按新社团的状态显示。
    /// </summary>
    private void ResetMakerGrid(string? makerId, string? catalogUrl)
    {
        _searchGeneration++;
        _makerGeneration++;
        _results.Clear();
        _makerWorks.Clear();
        _scanQueue.Clear();
        _makerId = makerId;
        _catalogUrl = catalogUrl;
        _makerWatched = false;
        _makerReady = false;
        _makerCountText = "";
        _makerPage = 0;
        _makerHasMore = true;
        _makerLoading = false;   // 旧网格还在途的那一页回来时按代际丢弃，不能挡住新网格的首页
        _makerRetryAfter = default;
        _fromMaker = false;
        SetAutoDownload(false);   // 本次网格默认关
        MakerSelBar.Visibility = Visibility.Collapsed;   // 首页作品回来才出现
        UpdateMakerSelInfo();
        SearchEmpty.Show(MakerEmpty, new EmptyState(I18n.Tr("正在获取作品…"), Loading: true));
        ShowMakerPage();
    }

    /// <summary>
    /// 加载作品列表的下一页（社团或 fsr 搜索）。首页取不到 / 没有作品：结果区换成提示、工具栏按钮收起；
    /// 后续页取不到：停在已加载的部分，5 秒后可再试（Web pagedObserver 的退避）。
    /// </summary>
    private async Task LoadMakerPageAsync()
    {
        if ((_makerId == null && _catalogUrl == null) || _makerLoading || !_makerHasMore)
            return;
        _makerLoading = true;
        var gen = _makerGeneration;
        var firstPage = _makerPage == 0;
        // 请求失败回 null，与「这页没作品」分开
        var page = _catalogUrl != null
            ? await DlsiteApi.TryGetCatalogWorksAsync(_catalogUrl, _makerPage + 1)
            : await DlsiteApi.TryGetMakerWorksAsync(_makerId!, _makerPage + 1);
        if (gen != _makerGeneration)   // 期间发起了新搜索（_makerLoading 已由 ResetMakerGrid 复位），丢弃本次结果
            return;
        _makerLoading = false;
        if (page is null)
        {
            if (firstPage)
            {
                _makerHasMore = false;
                SearchEmpty.Show(MakerEmpty, new EmptyState(I18n.Tr("加载失败，请重试")));
            }
            else
            {
                _makerRetryAfter = DateTime.Now + SearchEmpty.PagingRetry;
                _ = RetryMakerPagingAsync(gen);
            }
            return;
        }
        var (works, hasMore) = page.Value;
        if (works.Count == 0)
        {
            if (firstPage)
                SearchEmpty.Show(MakerEmpty, new EmptyState(
                    _catalogUrl != null ? I18n.Tr("未找到作品") : I18n.Tr("未找到该社团的作品")));
            _makerHasMore = false;
            return;
        }
        if (firstPage)
        {
            // 首页回来了：「自动下载」「监控社团」这才出现，已监控以监控表为准（Web 取 /api/maker 的 watched）
            SearchEmpty.Show(MakerEmpty, null);
            _makerReady = true;
            MakerSelBar.Visibility = Visibility.Visible;
            _makerWatched = _makerId != null && DlsiteWatchService.IsWatched(_makerId);
            if (MakerPane.Visibility == Visibility.Visible)
            {
                AutoDownloadButton.Visibility = Visibility.Visible;
                SyncDlsiteWatchButton(true);
            }
        }
        _makerPage++;
        _makerHasMore = hasMore;
        // 校验后台：本页作品号在 works 表中的状态。
        // 下载中 → 下载状态角标（实时同步下载页）；已下载/已品悦 → 置灰在库角标；无记录 → 排入 AS 扫描。
        var states = LookupWorkStates(works.Select(w => w.WorkId));
        var disliked = Dislikes.Lookup(works.Select(w => w.WorkId));
        var added = new List<MakerWorkItem>();
        var hasDownloading = false;
        foreach (var w in works)
        {
            var state = states.GetValueOrDefault(w.WorkId);
            var inLib = state is "已品悦" or "已下载";
            var downloading = state == "下载中";
            var isDisliked = disliked.Contains(w.WorkId);
            var item = new MakerWorkItem
            {
                WorkId = w.WorkId, Title = w.Title, ThumbUrl = w.Thumb, TypeText = w.TypeDisplay,
                InLib = inLib, StateText = inLib ? state ?? "" : "",
                DownActive = downloading,
                DownText = downloading ? I18n.Tr("下载中") : "",
                DownBrush = (Brush)FindResource("BlueBrush"),
                Disliked = isDisliked,
                AsStatusText = inLib || downloading ? "" : (isDisliked ? I18n.Tr("不喜欢") : I18n.Tr("待扫描")),
                AsStatusBrush = (Brush)FindResource("CaptionBrush"),
            };
            item.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(MakerWorkItem.Picked))
                    UpdateMakerSelInfo();
            };
            _makerWorks.Add(item);
            added.Add(item);
            if (downloading)
                hasDownloading = true;
            else if (!inLib && !isDisliked)
                _scanQueue.Enqueue(item);   // 无记录且未被标记不喜欢 → 排入 AS 扫描队列
        }
        // 计数行「N 个作品」（Web loadMakerPage）：正看着帖子列表时只记下，返回社团网格再恢复
        _makerCountText = I18n.Format(I18n.Tr("{n} 个作品"), ("n", _makerWorks.Count));
        if (MakerPane.Visibility == Visibility.Visible)
            SetCount(_makerCountText);
        _ = LoadMakerThumbnailsAsync(added, gen);
        _ = RunMakerScansAsync(gen);
        if (hasDownloading)
            StartDownSync();
    }

    /// <summary>翻页失败后隔 5 秒，若仍停在网格底部附近就再取一次（Web pagedObserver 的退避重试）。</summary>
    private async Task RetryMakerPagingAsync(int generation)
    {
        await Task.Delay(SearchEmpty.PagingRetry);
        if (generation == _makerGeneration && MakerPane.Visibility == Visibility.Visible
            && SearchEmpty.NearBottom(MakerList))
            await LoadMakerPageAsync();
    }

    /// <summary>启动下载状态同步定时器（已运行则忽略；无活动下载时会自行停止）。</summary>
    private void StartDownSync()
    {
        if (!_downSyncTimer.IsEnabled)
            _downSyncTimer.Start();
    }

    /// <summary>每秒把下载列表聚合状态写回社团卡片角标（镜像下载页 AggregateStatus），无活动下载时停表。</summary>
    private void SyncMakerDownloadStates()
    {
        if (_makerWorks.Count == 0)
        {
            _downSyncTimer.Stop();
            return;
        }
        var rows = Db.Select("SELECT \"work_id\", \"status\", \"error\", \"url\" FROM \"download_list\"");
        var groups = new Dictionary<string, List<(string Status, string? Error)>>();
        var waiting = new Dictionary<string, List<string>>();   // 等待中的分卷链接：判是否全在等免费间隔 / 额度重置
        foreach (var row in rows ?? [])
        {
            var wid = row[0] as string ?? "";
            if (!groups.TryGetValue(wid, out var list))
                groups[wid] = list = [];
            list.Add((row[1] as string ?? "", row[2] as string));
            if (row[1] as string != "0")
                continue;
            if (!waiting.TryGetValue(wid, out var urls))
                waiting[wid] = urls = [];
            urls.Add(row[3] as string ?? "");
        }
        // 已不在下载列表、但此前处于活动角标的作品需回查 works 最终状态：
        // 先收集全部再一次性批量 IN 查询，避免逐作品 Db.Scalar 的 N+1。
        var states = LookupWorkStates(
            _makerWorks.Where(it => it.DownActive && !groups.ContainsKey(it.WorkId))
                       .Select(it => it.WorkId));
        foreach (var item in _makerWorks)
        {
            if (groups.TryGetValue(item.WorkId, out var items))
            {
                var (text, color) = AggregateStatus(item.WorkId, items,
                    waiting.TryGetValue(item.WorkId, out var urls) ? DownloadWait.ForAll(urls) : null);
                item.DownText = text;
                item.DownBrush = BrushOf(color);
                item.DownActive = true;
            }
            else if (item.DownActive)
            {
                // 已不在下载列表：显示 works 最终状态（已下载/已品悦），否则回到原角标
                var state = states.GetValueOrDefault(item.WorkId);
                if (state is "已下载" or "已品悦")
                {
                    item.DownText = state;
                    item.DownBrush = BrushOf(state == "已品悦" ? "#4ade80" : "#60a5fa");
                }
                else
                {
                    item.DownActive = false;
                }
            }
        }
        if (groups.Count == 0)
            _downSyncTimer.Stop();   // 无活动下载，最终状态已固化在卡片上
    }

    /// <summary>下载列表按番号聚合出一行显示状态（镜像下载页 DownloadPage.AggregateStatus）。</summary>
    private static (string Text, string Color) AggregateStatus(
        string workId, List<(string Status, string? Error)> items, DownloadWait? wait = null)
    {
        var statuses = items.Select(i => i.Status).ToList();
        var done = statuses.Count(s => s == "1");
        if (statuses.Contains("3"))
            return (I18n.Format(I18n.Tr("下载中 {done}/{total}"), ("done", done), ("total", statuses.Count)), "#60a5fa");
        // 自动下载的占位行：'5' 正在找下载源、'6' 没找到（同下载页的聚合状态）
        if (statuses.Contains("5"))
            return (I18n.Tr("搜索可用下载连接"), "#facc15");
        if (statuses.Contains("0") && wait is { } wt)
            return ($"{DownloadPage.WaitText(wt)} {done}/{statuses.Count}", "#facc15");
        if (statuses.Contains("0"))
            return (I18n.Format(I18n.Tr("等待下载 {done}/{total}"), ("done", done), ("total", statuses.Count)), "#facc15");
        if (statuses.Contains("4"))
            return (I18n.Format(I18n.Tr("已暂停 {done}/{total}"), ("done", done), ("total", statuses.Count)), "#9aa4b2");
        if (statuses.Contains("2"))
        {
            var fails = items.Where(i => i.Status == "2").ToList();
            // 失败原因一致 → 显示该原因（如"文件失效"/"流量用尽"，对齐下载页）；原因不一 → 显示失败数
            var labels = fails.Select(f => DownloadPage.ParseErrorLabel(f.Error)).Distinct().ToList();
            if (labels.Count == 1)
                return (labels[0], "#f87171");
            return (I18n.Format(I18n.Tr("{n} 个解析失败"), ("n", fails.Count)), "#f87171");
        }
        if (statuses.Contains("6"))
            return (I18n.Tr("无可用下载连接"), "#f87171");
        if (DownloadEngine.UnzipProgress.TryGetValue(workId, out var unzip))
        {
            if (unzip.State == "pending")
                return (I18n.Tr("待解压"), "#facc15");
            if (unzip.State == "moving")
                return (I18n.Format(I18n.Tr("移动中 {pct}%"), ("pct", unzip.Pct)), "#a78bfa");
            return (I18n.Format(I18n.Tr("解压中 {pct}%"), ("pct", unzip.Pct)), "#60a5fa");
        }
        return (I18n.Tr("已完成"), "#4ade80");
    }

    // 角标颜色只有固定几种，冻结并按 hex 缓存复用，避免每秒每卡片重复分配画刷。
    private static readonly Dictionary<string, Brush> BrushCache = new();
    private static Brush BrushOf(string hex)
    {
        if (BrushCache.TryGetValue(hex, out var cached))
            return cached;
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        BrushCache[hex] = brush;
        return brush;
    }

    /// <summary>批量查询作品号在 works 表中的状态（不存在则不在结果里），用于标记"已在库"。</summary>
    private static Dictionary<string, string> LookupWorkStates(IEnumerable<string> ids)
    {
        var list = ids.Where(s => !string.IsNullOrEmpty(s))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (list.Count == 0)
            return result;
        var names = new List<string>();
        var args = new List<(string, object?)>();
        for (var i = 0; i < list.Count; i++)
        {
            names.Add($"@w{i}");
            args.Add(($"@w{i}", list[i]));
        }
        var rows = Db.Select(
            $"SELECT \"work_id\", \"state\" FROM \"works\" WHERE \"work_id\" IN ({string.Join(",", names)})",
            args.ToArray());
        foreach (var row in rows ?? [])
            result[row[0] as string ?? ""] = row[1] as string ?? "";
        return result;
    }

    /// <summary>
    /// 对未在库作品按 3 秒间隔逐个扫描 AS 论坛，把匹配帖子数写回卡片角标。
    /// 单实例运行（_makerScanning 守卫）；翻页追加的新作品会被同一队列消费。
    /// 守卫 _makerGeneration：点击作品进入帖子列表（递增 _searchGeneration）不会中断本扫描，
    /// 仅当发起新的社团搜索（递增 _makerGeneration）时停止。
    /// </summary>
    private async Task RunMakerScansAsync(int generation)
    {
        if (_makerScanning)
            return;
        _makerScanning = true;
        try
        {
            while (_scanQueue.Count > 0)
            {
                if (generation != _makerGeneration)
                    return;
                var item = _scanQueue.Dequeue();
                if (item.InLib || item.DownActive || item.Disliked)
                    continue;   // 扫描排队期间已入队 / 标了不喜欢：无需再扫（不占用 3 秒节流）
                // 7 天内已扫出"无结果"的作品直接判为 AS·无（置灰 + 倒计时），不再请求 AS
                if (AsScanCache.HasFreshEmpty(item.WorkId))
                {
                    MarkAsEmpty(item);
                    continue;
                }
                item.AsStatusText = I18n.Tr("扫描中…");
                item.AsStatusBrush = (Brush)FindResource("CaptionBrush");
                int count;
                try
                {
                    // 请求失败记 -1（失败），不能当成 0（会进 7 天无结果缓存）。
                    // 只数还能下的帖子：已确认没链接 / 链接全失效的帖子不算（全是这种即「AS · 无」）
                    var found = await AnimeSharing.TrySearchWorkAsync(item.WorkId);
                    count = found == null ? -1 : await Task.Run(() => AsDeadPosts.Usable(found).Count);
                }
                catch (Exception)
                {
                    count = -1;
                }
                AsScanCache.Store(item.WorkId, count);   // 结果与 UI 代际无关，完成即缓存
                if (generation != _makerGeneration)
                    return;
                if (count > 0)
                {
                    item.AsStatusText = I18n.Format(I18n.Tr("AS · {count} 帖"), ("count", count));
                    item.AsStatusBrush = (Brush)FindResource("GreenBrush");
                    item.AsHasPosts = true;   // 有帖子 → 卡内 [结果列表][自动下载] 可用
                    // 全局自动下载已开启：命中即用预选的媒体库自动入队（同 Web runMakerScans）
                    if (_autoDownload)
                        _ = AutoDownloadAsync(item, _autoDownLib, _autoDownFolder);
                }
                else if (count == 0)
                {
                    MarkAsEmpty(item);   // 扫出无结果 → 置灰 + 7 天倒计时
                }
                else
                {
                    item.AsStatusText = I18n.Tr("AS · 失败");
                    item.AsStatusBrush = (Brush)FindResource("RedBrush");
                }
                if (_scanQueue.Count > 0)   // 仅在还有待扫描项时按 3 秒间隔
                    await Task.Delay(3000);
            }
        }
        finally
        {
            _makerScanning = false;
        }
    }

    /// <summary>把作品标记为 AS·无：置灰、记录到期时刻，并显示/启动可再扫倒计时。</summary>
    private void MarkAsEmpty(MakerWorkItem item)
    {
        item.AsExpiry = DateTime.Now.AddSeconds(AsScanCache.RemainSeconds(item.WorkId));
        item.AsEmpty = true;
        item.AsStatusBrush = (Brush)FindResource("CaptionBrush");
        UpdateAsCountdown(item);
        if (!_asCdTimer.IsEnabled)
            _asCdTimer.Start();
    }

    /// <summary>每秒刷新所有 AS·无 卡片的倒计时；全部到期或已无此类卡片时停表。</summary>
    private void TickAsCountdown()
    {
        var any = false;
        foreach (var it in _makerWorks)
            if (it.AsEmpty)
            {
                UpdateAsCountdown(it);
                any = true;
            }
        if (!any)
            _asCdTimer.Stop();
    }

    private static void UpdateAsCountdown(MakerWorkItem item)
    {
        var remain = item.AsExpiry - DateTime.Now;
        item.AsStatusText = I18n.Tr("AS · 无") + " " + FormatRemain(remain);
    }

    /// <summary>倒计时格式：≥1 天显示"N天H时"，不足 1 天显示"HH:MM:SS"，到期显示"可重扫"。</summary>
    private static string FormatRemain(TimeSpan t)
    {
        if (t.TotalSeconds <= 0)
            return I18n.Tr("可重扫");
        return t.TotalDays >= 1
            ? $"{(int)t.TotalDays}天{t.Hours}时"
            : $"{t.Hours:D2}:{t.Minutes:D2}:{t.Seconds:D2}";
    }

    private void MakerList_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        // 下拉到离底 800 以内时自动加载下一页（同 Web pagedObserver，与其它来源的网格一致）
        if (!_makerHasMore || _makerLoading || DateTime.Now < _makerRetryAfter)
            return;
        if (SearchEmpty.NearBottom(e))
            _ = LoadMakerPageAsync();
    }

    private async void MakerList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // 点击社团作品 → 自动用其 RJ 号搜索 AS（社团页扫描在后台继续）
        if (MakerList.SelectedItem is not MakerWorkItem item)
            return;
        MakerList.SelectedItem = null;
        InputBox.Text = item.WorkId;
        _fromMaker = true;
        await RunWorkSearchAsync(item.WorkId);
    }

    // ---------- 自动下载（社团/目录作品网格）----------

    /// <summary>
    /// 点击"自动下载"按钮（Web toggleAutoAll）：关闭→直接关；开启→有媒体库时先弹窗选一次（取消则保持关闭），
    /// 没有媒体库就落点留空照样开启；随后把已命中 AS 的作品立刻交出去，未扫描的由 AS 扫描命中后自动交出。
    /// </summary>
    private void AutoDownloadToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_autoDownload)
        {
            SetAutoDownload(false);
            return;
        }
        _autoDownFolder = _autoDownLib = null;
        if (AppConfig.ReadMediaLibs().Count > 0)
        {
            var dialog = new DownTargetDialog();
            if (!dialog.Show(this))
                return;   // 用户取消选择媒体库 → 保持关闭
            _autoDownFolder = dialog.SelectedFolder;
            _autoDownLib = dialog.SelectedLib;
        }
        SetAutoDownload(true);
        // 已命中 AS、按钮还可点（尚未入队）的作品：用预选媒体库直接入队（Web autoDownloadAll）
        foreach (var item in _makerWorks.Where(w => w.AutoEnabled).ToList())
            _ = AutoDownloadAsync(item, _autoDownLib, _autoDownFolder);
        _ = RunMakerScansAsync(_makerGeneration);   // 确保 AS 扫描在跑：未扫描的作品命中后会自动下载
        _ = AutoLoadPagesAsync(_makerGeneration);   // 自主翻页：等当前页 AS 扫完再加载下一页
    }

    /// <summary>
    /// 自动下载开启期间自主翻页：逐页推进而非一次性全部加载。
    /// 必须等当前页 AS 扫描队列清空（当前页作品全部扫描/自动下载完）再加载下一页，
    /// 否则页加载（无节流）会远快于 AS 扫描（3s/作品），一开始就把所有页拉完（对齐 Web autoLoadPages）。
    /// </summary>
    private async Task AutoLoadPagesAsync(int generation)
    {
        if (_autoLoadingPages)
            return;
        _autoLoadingPages = true;
        try
        {
            while (_autoDownload && _makerHasMore && generation == _makerGeneration)
            {
                if (_makerLoading || DateTime.Now < _makerRetryAfter)
                {
                    await Task.Delay(300);
                    continue;
                }
                // 当前页仍有待扫描项或正在扫描 → 等其扫完再翻页
                if (_scanQueue.Count > 0 || _makerScanning)
                {
                    await Task.Delay(500);
                    continue;
                }
                await LoadMakerPageAsync();   // 追加下一页作品并重新排入 AS 扫描队列
                await Task.Delay(500);        // 页间稍作停顿，避免连发请求
            }
        }
        finally
        {
            _autoLoadingPages = false;
        }
    }

    /// <summary>切换自动下载开关的内部状态与按钮外观（开 = 强调色填充 + 白字，Web .icon-btn.on）。</summary>
    private void SetAutoDownload(bool on)
    {
        _autoDownload = on;
        AutoDownloadButton.Content = on ? I18n.Tr("自动下载：开") : I18n.Tr("自动下载：关");
        AutoDownloadButton.ToolTip = I18n.Tr("开启后自动检测网盘并加入下载，无需逐个点击");
        ApplyToggleState(AutoDownloadButton, on);
    }

    /// <summary>
    /// 自动下载一部作品（Web autoDownload）：直接交给 Web /api/autodownload 背后的同一实现
    /// （<see cref="WebServer.StartAutoDownloadAsync"/>）——以「搜索可用下载连接」占位入队，由服务端串行找源、
    /// 挑最优网盘，命中转正常下载、全无则置「无可用下载连接」。卡片角标立即转「搜索连接中」，之后随下载列表同步。
    /// 本地不再做 asmr 检查 / 论坛搜索 / 链接检测。
    /// </summary>
    /// force：不看按钮是否可用（下载选中时还没扫出帖子的作品照样入队，Web autoDownload 的 force）；返回是否入队成功。
    private async Task<bool> AutoDownloadAsync(MakerWorkItem item, string? lib, string? folder, bool force = false)
    {
        if (!item.AutoEnabled && !force)
            return false;
        item.AutoText = I18n.Tr("入队中…");
        try
        {
            await WebServer.StartAutoDownloadAsync(item.WorkId, lib ?? "", folder ?? "");
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Logger.Error(e, $"{item.WorkId} 自动下载入队");
            item.AutoText = "";   // 没能入队：恢复可点
            if (!force)
                InAppDialog.Warn(this, I18n.Tr("自动下载失败：") + e.Message, I18n.Tr("提示"));
            return false;
        }
        item.AutoText = I18n.Tr("已入队");   // 保持禁用，避免重复入队
        item.DownText = I18n.Tr("搜索连接中");
        item.DownBrush = (Brush)FindResource("YellowBrush");
        item.DownActive = true;   // 已入队、无需 AS 搜索 → 置灰
        StartDownSync();
        return true;
    }

    // ---------- 社团 / 目录网格的多选下载（Web dlTogglePick / dlSelectAll / dlDownloadSelected）----------

    private void MakerCardPick_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if ((sender as FrameworkElement)?.DataContext is MakerWorkItem { PickEnabled: true } item)
            item.Picked = !item.Picked;
    }

    /// <summary>全选只选还能下的（置灰的——不喜欢 / AS·无 / 已在库 / 下载中——跳过，手动选上的保持原样）。</summary>
    private void MakerSelAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in _makerWorks)
            if (item.PickEnabled && !item.Dimmed)
                item.Picked = true;
    }

    private void MakerSelNone_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in _makerWorks)
            item.Picked = false;
    }

    private bool _makerSelBusy;

    private void UpdateMakerSelInfo()
    {
        var n = _makerWorks.Count(m => m.Picked);
        MakerSelInfo.Text = I18n.Format(I18n.Tr("已选 {count} 个"), ("count", n));
        if (!_makerSelBusy)
            MakerSelDownloadButton.IsEnabled = n > 0;
    }

    /// <summary>下载选中：选一次媒体库，逐个走「自动下载」入队（服务端串行搜论坛、挑最优源）。</summary>
    private async void MakerSelDownload_Click(object sender, RoutedEventArgs e)
    {
        var picked = _makerWorks.Where(m => m.Picked).ToList();
        if (picked.Count == 0 || _makerSelBusy)
            return;
        string? folder = null, lib = null;
        if (AppConfig.ReadMediaLibs().Count > 0)
        {
            var dialog = new DownTargetDialog(label: I18n.Format(I18n.Tr("{count} 个作品"), ("count", picked.Count)));
            if (!dialog.Show(this))
                return;
            folder = dialog.SelectedFolder;
            lib = dialog.SelectedLib;
        }
        var generation = _makerGeneration;
        _makerSelBusy = true;
        MakerSelDownloadButton.IsEnabled = false;
        int ok = 0, fail = 0;
        try
        {
            foreach (var item in picked)
            {
                if (generation != _makerGeneration)
                    break;
                MakerSelDownloadButton.Content = I18n.Format(I18n.Tr("入队中 {done}/{total}"),
                    ("done", ok + fail + 1), ("total", picked.Count));
                if (await AutoDownloadAsync(item, lib, folder, force: true))
                    ok++;
                else
                    fail++;
            }
        }
        finally
        {
            _makerSelBusy = false;
            MakerSelDownloadButton.Content = I18n.Tr("下载选中");
            UpdateMakerSelInfo();
        }
        if (fail > 0)
            InAppDialog.Warn(this, I18n.Format(I18n.Tr("已加入下载 {ok} 个，失败 {fail} 个（失败的仍保持选中，可再试一次）"),
                ("ok", ok), ("fail", fail)), I18n.Tr("提示"));
    }

    /// <summary>卡内「结果列表」：同点击卡片本体——用该作品号搜索 AS 帖子。按钮自己吞掉点击，不再触发卡片选中。</summary>
    private async void MakerCardList_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if ((sender as FrameworkElement)?.DataContext is not MakerWorkItem item)
            return;
        InputBox.Text = item.WorkId;
        _fromMaker = true;
        await RunWorkSearchAsync(item.WorkId);
    }

    /// <summary>
    /// 卡内「自动下载」（Web autoDownload）：先为这部作品选一次媒体库（标题写作品号），再交服务端自动下载；
    /// 入队成功后按钮转「已入队」并保持禁用。
    /// </summary>
    private async void MakerCardAuto_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if ((sender as FrameworkElement)?.DataContext is not MakerWorkItem item || !item.AutoEnabled)
            return;
        string? folder = null, lib = null;
        if (AppConfig.ReadMediaLibs().Count > 0)
        {
            var dialog = new DownTargetDialog(label: item.WorkId);
            if (!dialog.Show(this))
                return;   // 取消选库
            folder = dialog.SelectedFolder;
            lib = dialog.SelectedLib;
        }
        await AutoDownloadAsync(item, lib, folder);
    }

    /// <summary>点击卡片右下角"不喜欢"按钮：切换标记。用 PreviewMouseLeftButtonDown 并吞掉事件，避免冒泡触发 ListBoxItem 选中导航。</summary>
    private void DislikeButton_MouseDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (sender is FrameworkElement { DataContext: MakerWorkItem item })
            ToggleDislike(item);
    }

    /// <summary>切换某作品的"不喜欢"：记录入库；命中则移出 AS 扫描队列并置灰，取消则重新排入扫描。</summary>
    private void ToggleDislike(MakerWorkItem item)
    {
        var next = !item.Disliked;
        Dislikes.Set(item.WorkId, next);
        item.Disliked = next;
        if (next)
        {
            RemoveFromScanQueue(item);
            item.AsStatusText = I18n.Tr("不喜欢");
            item.AsStatusBrush = (Brush)FindResource("CaptionBrush");
        }
        else
        {
            item.AsStatusText = I18n.Tr("待扫描");
            item.AsStatusBrush = (Brush)FindResource("CaptionBrush");
            if (!_scanQueue.Contains(item))
                _scanQueue.Enqueue(item);
            _ = RunMakerScansAsync(_makerGeneration);   // 取消不喜欢 → 立即排入 AS 扫描
        }
    }

    /// <summary>从 AS 扫描队列移除某作品（Queue 不支持随机删除，原地重建）。</summary>
    private void RemoveFromScanQueue(MakerWorkItem item)
    {
        if (_scanQueue.Count == 0)
            return;
        var kept = _scanQueue.Where(it => it != item).ToList();
        _scanQueue.Clear();
        foreach (var it in kept)
            _scanQueue.Enqueue(it);
    }

    /// <summary>后台加载社团作品缩略图。</summary>
    private async Task LoadMakerThumbnailsAsync(List<MakerWorkItem> items, int generation)
    {
        using var client = Http.CreateClient(TimeSpan.FromSeconds(15));
        foreach (var item in items)
        {
            if (generation != _makerGeneration)
                return;
            if (string.IsNullOrEmpty(item.ThumbUrl))
                continue;
            try
            {
                var bytes = await client.GetByteArrayAsync(item.ThumbUrl);
                if (generation != _makerGeneration)
                    return;
                var image = new BitmapImage();
                using (var ms = new MemoryStream(bytes))
                {
                    image.BeginInit();
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.StreamSource = ms;
                    image.EndInit();
                }
                image.Freeze();
                item.Thumb = image;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or NotSupportedException)
            {
                // 单张缩略图失败不影响其它
            }
        }
    }

    /// <summary>整理帖子摘要：去掉空行和多余空白，最多保留 6 行。</summary>
    private static string TrimSnippet(string snippet)
    {
        var lines = snippet.Split('\n')
            .Select(l => string.Join(' ', l.Split(' ', StringSplitOptions.RemoveEmptyEntries)))
            .Where(l => l.Length > 0)
            .Take(6);
        return string.Join('\n', lines);
    }

    /// <summary>后台下载搜索结果缩略图（对应 Python 版 ThumbLoader 线程）。</summary>
    private async Task LoadThumbnailsAsync(int generation)
    {
        using var client = Http.CreateClient(TimeSpan.FromSeconds(15));
        foreach (var item in _results.ToList())
        {
            if (generation != _searchGeneration)
                return;  // 新一轮搜索已开始，停止旧缩略图加载
            if (string.IsNullOrEmpty(item.ThumbUrl))
                continue;
            try
            {
                var bytes = await client.GetByteArrayAsync(item.ThumbUrl);
                if (generation != _searchGeneration)
                    return;
                var image = new BitmapImage();
                using (var ms = new MemoryStream(bytes))
                {
                    image.BeginInit();
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.StreamSource = ms;
                    image.EndInit();
                }
                image.Freeze();
                item.Thumb = image;
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or NotSupportedException)
            {
                // 单张缩略图失败不影响其它
            }
        }
    }

    /// <summary>点击未扫描的帖子可手动触发其扫描（自动扫描已命中并停止后，仍可补扫后续帖子）。</summary>
    private async void ResultList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ResultList.SelectedItem is not SearchResultItem post)
            return;
        ResultList.SelectedItem = null;
        if (post.Scanning || post.Scanned)
            return;   // 已扫描/扫描中的帖子不重复处理（下载按钮点击也会落到这里，需放行）
        // 手动点击未扫描的帖子：用户主动要校验该帖，解除之前点击下载造成的暂停
        _checksPaused = false;
        var checkToken = RestartCheckCts();
        await ScanPostAsync(post, _searchGeneration, checkToken);
    }

    private static string HostOf(string url)
    {
        try
        {
            var host = new Uri(url).Host.ToLowerInvariant();
            return host.StartsWith("www.") ? host[4..] : host;
        }
        catch (UriFormatException)
        {
            return url;
        }
    }

    /// <summary>校验应否中止：发起了新搜索（代际变化），或用户点击下载后暂停了链接校验。</summary>
    private bool ChecksStopped(int generation) => generation != _searchGeneration || _checksPaused;

    /// <summary>
    /// 开启新一轮校验前调用：取消上一轮仍在进行的网络请求并换发新的取消令牌。
    /// 用于新搜索、用户手动点击帖子恢复扫描等"确实要继续检测"的场景。
    /// </summary>
    private CancellationToken RestartCheckCts()
    {
        _checkCts.Cancel();
        _checkCts = new CancellationTokenSource();
        return _checkCts.Token;
    }

    /// <summary>把仍处于"检测中"的网盘卡片标为已暂停校验（已判定有效/失效/已加入下载的卡片不动）。</summary>
    private void MarkCardPaused(HostCardItem card)
    {
        if (card.Status is not null)
            return;
        card.StatusText = I18n.Tr("已暂停校验");
        card.StatusBrush = (Brush)FindResource("CaptionBrush");
        // 未出结果（待检测/检测中…）的链接一并标为已暂停，让用户清楚哪些链接根本没检测完
        var pending = I18n.Tr("待检测");
        var checking = I18n.Tr("检测中…");
        foreach (var link in card.Links)
            if (link.StatusText.Length == 0 || link.StatusText == pending || link.StatusText == checking)
            {
                link.StatusText = I18n.Tr("已暂停");
                link.StatusBrush = (Brush)FindResource("CaptionBrush");
            }
    }

    /// <summary>
    /// 检测某网盘组下所有链接是否直连有效（不经过中转站）；全部有效则允许下载。
    /// 逐条更新 card.Links 中对应链接的状态，让用户在检测过程中就能明确看到具体是哪一条链接失效；
    /// 用户点击下载后 ct 会被取消，正在进行的网络请求随之立即中止（而非等到超时）。
    /// </summary>
    private async Task CheckHostAsync(HostCardItem card, int generation, CancellationToken ct,
        Dictionary<string, bool>? checks = null)
    {
        using var client = LinkChecker.MakeClient();
        int valid = 0, checkedCount = 0;
        for (var i = 0; i < card.Urls.Count; i++)
        {
            var url = card.Urls[i];
            var link = i < card.Links.Count ? card.Links[i] : null;
            if (ChecksStopped(generation))
            {
                if (_checksPaused)
                    MarkCardPaused(card);
                return;
            }
            if (link != null)
            {
                link.StatusText = I18n.Tr("检测中…");
                link.StatusBrush = (Brush)FindResource("CaptionBrush");
            }
            bool ok;
            try
            {
                ok = await LinkChecker.CheckUrlAsync(url, client, ct);
            }
            catch (OperationCanceledException)
            {
                // 用户点击下载中断了本次检测：不判定该链接失效，仅标记为已暂停
                if (_checksPaused)
                    MarkCardPaused(card);
                return;
            }
            checkedCount++;
            if (ok)
                valid++;
            if (checks != null)
                checks[url] = ok;
            if (link != null)
            {
                link.StatusText = ok ? I18n.Tr("有效") : I18n.Tr("失效");
                link.StatusBrush = (Brush)FindResource(ok ? "GreenBrush" : "RedBrush");
            }
            if (ChecksStopped(generation))
            {
                if (_checksPaused)
                    MarkCardPaused(card);
                return;
            }
            if (checkedCount < card.Urls.Count)
                card.StatusText = I18n.Format(I18n.Tr("检测中… {checked}/{total}"),
                    ("checked", checkedCount), ("total", card.Urls.Count));
        }
        if (generation != _searchGeneration)
            return;
        if (valid == card.Urls.Count)
        {
            card.Status = true;
            card.StatusText = I18n.Tr("点击下载");
            card.StatusBrush = (Brush)FindResource("GreenBrush");
            card.CanDownload = true;
        }
        else if (valid == 0)
        {
            card.Status = false;
            card.StatusText = I18n.Tr("失效");
            card.StatusBrush = (Brush)FindResource("RedBrush");
        }
        else
        {
            // 分卷不全等于不可用，不允许加入下载
            card.Status = false;
            card.StatusText = I18n.Format(I18n.Tr("部分有效 {valid}/{total}"),
                ("valid", valid), ("total", card.Urls.Count));
            card.StatusBrush = (Brush)FindResource("YellowBrush");
        }
    }

    /// <summary>列表内点击"下载"：该网站全部链接通过 debrid-link 中转站下载。</summary>
    private void HostCard_MouseUp(object sender, MouseButtonEventArgs e) => HostDownload_Click(sender, e);

    private void HostDownload_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not HostCardItem card || !card.CanDownload)
            return;

        // 用户已选定下载源：暂停其余网盘/帖子的链接校验，并立即中断所有正在进行中的检测请求
        _checksPaused = true;
        _checkCts.Cancel();

        // 有媒体库配置时弹窗选择下载目标
        string? targetFolder = null, targetLib = null;
        if (AppConfig.ReadMediaLibs().Count > 0)
        {
            var dialog = new DownTargetDialog();
            if (!dialog.Show(this))
                return;
            targetFolder = dialog.SelectedFolder;
            targetLib = dialog.SelectedLib;
        }

        foreach (var downUrl in card.Urls)
            // url 为主键：重复加入同一作品时覆盖旧记录并重置为待下载（用户已在搜索时确认过）
            Db.Execute(
                "INSERT OR REPLACE INTO \"download_list\" (\"UUID\", \"work_id\", \"url\", \"status\", \"long\", \"delete\") " +
                "VALUES (@uuid, @w, @url, '0', '0', '1')",
                ("@uuid", Guid.NewGuid().ToString()), ("@w", _selectId), ("@url", downUrl));
        RecordWork();
        // 须在 RecordWork 建好 works 行之后落库目标目录，重启后仍可恢复
        if (!string.IsNullOrEmpty(targetFolder))
            DownloadEngine.SetWorkTargetPath(_selectId!, targetFolder, targetLib);
        DownloadEngine.Start();

        card.Status = "queued";
        card.CanDownload = false;
        card.StatusText = I18n.Tr("已加入下载");
        card.StatusBrush = (Brush)FindResource("AccentLightBrush");

        // 同步社团卡片：该作品（若在社团网格中）立即转为"待下载"，并启动与下载页的状态同步
        var makerItem = _makerWorks.FirstOrDefault(m => m.WorkId == _selectId);
        if (makerItem != null)
        {
            makerItem.DownText = I18n.Tr("待下载");
            makerItem.DownBrush = (Brush)FindResource("YellowBrush");
            makerItem.DownActive = true;
        }
        StartDownSync();
    }

    /// <summary>帖子「组合下载」：对该帖按 rapidgator 优先、跨网盘同名分卷补齐失效者，组合出完整分卷集入队。
    /// 组不齐完整档案（某分卷在所有网盘都失效）则不入队并提示缺口。对齐 Web 端 combineDownload / /api/combine。</summary>
    private async void CombineDownload_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.DataContext is not SearchResultItem post || string.IsNullOrEmpty(_selectId))
            return;
        if (!btn.IsEnabled)
            return;

        // 用户已选定下载源：暂停其余网盘/帖子的链接校验，并立即中断所有正在进行中的检测请求
        _checksPaused = true;
        _checkCts.Cancel();

        // 有媒体库配置时弹窗选择下载目标（标题写作品号，同 Web combineDownload 的 pickTarget(libs, id)）
        string? targetFolder = null, targetLib = null;
        if (AppConfig.ReadMediaLibs().Count > 0)
        {
            var dialog = new DownTargetDialog(label: _selectId);
            if (!dialog.Show(this))
                return;
            targetFolder = dialog.SelectedFolder;
            targetLib = dialog.SelectedLib;
        }

        btn.IsEnabled = false;
        var orig = btn.Content;
        btn.Content = I18n.Tr("组合中…");

        // 抓取该帖全部网盘链接
        List<string> urls;
        try { (urls, _) = await AnimeSharing.GetWorkDownUrlsAsync(post.Url); }
        catch (Exception) { urls = []; }
        if (urls.Count == 0)
        {
            InAppDialog.Warn(this, I18n.Tr("该帖未找到可用网盘链接"), I18n.Tr("提示"));
            btn.Content = orig; btn.IsEnabled = true;
            return;
        }

        // 组合：rapidgator 优先、跨网盘同名分卷补齐失效者（与 WebServer /api/combine 同一实现）
        PostCombiner.PostAssembly? asm;
        try
        {
            using var client = LinkChecker.MakeClient();
            var checks = new Dictionary<string, bool>();
            asm = await PostCombiner.AssembleAsync(urls, client, checks: checks);
            AsDeadPosts.NoteChecks(post.Url, urls, checks);
        }
        catch (Exception) { asm = null; }
        if (asm == null || asm.Urls.Count == 0)
        {
            InAppDialog.Warn(this, I18n.Tr("所有网盘分卷均失效，无可用下载"), I18n.Tr("提示"));
            btn.Content = orig; btn.IsEnabled = true;
            return;
        }
        if (!asm.Complete)
        {
            InAppDialog.Warn(this, I18n.Format(
                I18n.Tr("仅凑齐 {have}/{total} 个分卷（部分分卷在所有网盘均失效），无法组合完整下载"),
                ("have", asm.Urls.Count), ("total", asm.TotalParts)), I18n.Tr("提示"));
            btn.Content = orig; btn.IsEnabled = true;
            return;
        }

        // 完整：入队真实分卷（url 为主键，重复入队时覆盖并重置为待下载）
        foreach (var downUrl in asm.Urls)
            Db.Execute(
                "INSERT OR REPLACE INTO \"download_list\" (\"UUID\", \"work_id\", \"url\", \"status\", \"long\", \"delete\") " +
                "VALUES (@uuid, @w, @url, '0', '0', '1')",
                ("@uuid", Guid.NewGuid().ToString()), ("@w", _selectId), ("@url", downUrl));
        RecordWork();
        if (!string.IsNullOrEmpty(targetFolder))
            DownloadEngine.SetWorkTargetPath(_selectId!, targetFolder, targetLib);
        if (asm.RapidgatorParts < asm.TotalParts)
            Logger.Info($"{_selectId} 手动组合下载：rapidgator {asm.RapidgatorParts}/{asm.TotalParts} 分卷有效，其余分卷用其它网盘同名分卷补齐");
        DownloadEngine.Start();

        btn.Content = I18n.Tr("已加入下载");   // 保持禁用，避免重复入队

        // 同步社团卡片：该作品（若在社团网格中）立即转为"待下载"，并启动与下载页的状态同步
        var makerItem = _makerWorks.FirstOrDefault(m => m.WorkId == _selectId);
        if (makerItem != null)
        {
            makerItem.DownText = I18n.Tr("待下载");
            makerItem.DownBrush = (Brush)FindResource("YellowBrush");
            makerItem.DownActive = true;
        }
        StartDownSync();
    }

    /// <summary>重置 asmr.one 横幅状态（每次新搜索时调用）：清空状态文案、恢复下载按钮。</summary>
    private void ResetAsmrBanner()
    {
        AsmrBannerStatus.Text = "";
        AsmrDownloadButton.IsEnabled = true;
    }

    /// <summary>横幅点击"asmr.one 下载"：用当前 RJ 号通过 asmr.one 直链下载该 SOU 作品。</summary>
    private async void AsmrDownload_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_selectId))
            return;
        if (string.IsNullOrEmpty(AppConfig.AsmrUsername) || string.IsNullOrEmpty(AppConfig.AsmrPassword))
        {
            InAppDialog.Warn(this, I18n.Tr("请先在设置中填写 ASMR.ONE 账号"), I18n.Tr("提示"));
            return;
        }

        // 用户已选定下载源：暂停并立即中断所有正在进行中的链接校验请求
        _checksPaused = true;
        _checkCts.Cancel();

        // 有媒体库配置时弹窗选择下载目标
        string? targetFolder = null, targetLib = null;
        if (AppConfig.ReadMediaLibs().Count > 0)
        {
            var dialog = new DownTargetDialog(label: _selectId);
            if (!dialog.Show(Window.GetWindow(this)))
                return;
            targetFolder = dialog.SelectedFolder;
            targetLib = dialog.SelectedLib;
        }

        AsmrDownloadButton.IsEnabled = false;
        AsmrBannerStatus.Text = I18n.Tr("入队中…");
        AsmrBannerStatus.Foreground = (Brush)FindResource("CaptionBrush");

        var result = await AsmrService.EnqueueByRjAsync(
            _selectId, _workData?.WorkName ?? "", targetFolder, targetLib);

        if (result.Ok)
        {
            AsmrBannerStatus.Text = I18n.Format(I18n.Tr("已加入下载：{count} 个文件"), ("count", result.FileCount));
            AsmrBannerStatus.Foreground = (Brush)FindResource("AccentLightBrush");
            // 同步社团卡片（若来自社团网格）：立即转为"待下载"并启动与下载页的状态同步
            var makerItem = _makerWorks.FirstOrDefault(m => m.WorkId == _selectId);
            if (makerItem != null)
            {
                makerItem.DownText = I18n.Tr("待下载");
                makerItem.DownBrush = (Brush)FindResource("YellowBrush");
                makerItem.DownActive = true;
            }
            StartDownSync();
        }
        else
        {
            AsmrBannerStatus.Text = result.Error ?? I18n.Tr("入队失败");
            AsmrBannerStatus.Foreground = (Brush)FindResource("RedBrush");
            AsmrDownloadButton.IsEnabled = true;
        }
    }

    /// <summary>
    /// 把 DL API 返回的作品数据写入 works 表，状态为下载中。
    /// UPSERT：重复入队时只刷新本次下载相关的列，保留已有元数据；
    /// folder/target/target_lib/cover/meta_scanned 重置，重新下载后重新获取。
    /// </summary>
    private void RecordWork() => RecordWorkRow(_selectId!, _workData);

    private static void RecordWorkRow(string workId, DlWork? work)
    {
        Db.Execute(
            "INSERT INTO \"works\" (\"work_id\", \"work_name\", \"maker_id\", \"maker_name\", \"work_type\", " +
            "\"intro_s\", \"age_category\", \"is_ana\", \"state\", \"down_time\") VALUES " +
            "(@w, @n, @mi, @mn, @t, @s, @a, @ana, '下载中', @time) " +
            "ON CONFLICT(\"work_id\") DO UPDATE SET " +
            "\"work_name\" = excluded.\"work_name\", \"maker_id\" = excluded.\"maker_id\", " +
            "\"maker_name\" = excluded.\"maker_name\", \"work_type\" = excluded.\"work_type\", " +
            "\"intro_s\" = excluded.\"intro_s\", \"age_category\" = excluded.\"age_category\", " +
            "\"is_ana\" = excluded.\"is_ana\", \"state\" = excluded.\"state\", \"down_time\" = excluded.\"down_time\", " +
            "\"folder\" = NULL, \"target\" = NULL, \"target_lib\" = NULL, " +
            "\"cover\" = NULL, \"meta_scanned\" = NULL",
            ("@w", workId), ("@n", work?.WorkName ?? ""), ("@mi", work?.MakerId ?? ""),
            ("@mn", work?.MakerName ?? ""), ("@t", work?.WorkType ?? ""), ("@s", work?.IntroS ?? ""),
            ("@a", work?.AgeCategory ?? ""), ("@ana", work?.IsAna ?? ""),
            ("@time", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.ffffff")));
    }
}
