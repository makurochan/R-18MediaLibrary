using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using R18MediaLibrary.Core;
using R18MediaLibrary.Services;

namespace R18MediaLibrary.Views;

/// <summary>画廊详情网格里的一页：该页真图（站点显示图）+ 落到临时目录的本地副本（看图覆盖层直接读，不再重取）。</summary>
public class EhImageItem : ObservableBase
{
    public int Index { get; init; }
    public string Name { get; init; } = "";
    /// <summary>图片页地址（/s/&lt;key&gt;/&lt;gid&gt;-&lt;n&gt;），真图直链要从它现解析。</summary>
    public string PageUrl { get; init; } = "";
    /// <summary>格子尺寸（Web .ehthumb 的 width/height，按站点给的单格尺寸）。</summary>
    public double W { get; init; } = 200;
    public double H { get; init; } = 283;
    public string IndexText => Index.ToString();
    /// <summary>该页站点显示图在临时目录里的本地副本路径，空表示还没下下来。</summary>
    public string LocalPath { get; set; } = "";
    /// <summary>该页原图（fullimg）的本地副本路径：看图覆盖层按 ehentai.original 取原图时才有。</summary>
    public string OriginalPath { get; set; } = "";

    /// <summary>加载状态：idle / loading / done / failed（Web ehLoadPage 的 c.state）。</summary>
    public string State { get; set; } = "idle";

    private ImageSource? _thumb;
    public ImageSource? Thumb { get => _thumb; set => Set(ref _thumb, value); }

    /// <summary>格子中央的状态字：加载中「…」、失败「✕」（Web .ehthumb.loading / .failed）。</summary>
    private string _mark = "";
    public string Mark { get => _mark; set => Set(ref _mark, value); }
}

/// <summary>E-Hentai 搜索结果里的一张画廊卡。</summary>
public class EhCardItem : ObservableBase
{
    public long Gid { get; init; }
    public string Token { get; init; } = "";
    public string Title { get; init; } = "";
    public string ThumbUrl { get; init; } = "";
    /// <summary>右上角小标：分类（Doujinshi / Manga …，Web .badge.type）。</summary>
    public string TagText { get; init; } = "";
    /// <summary>左上角小标：页数（Web .badge.rj）。</summary>
    public string MetaText { get; init; } = "";
    /// <summary>本地状态（已品悦 / 下载中 / 已下载），空表示站上画廊尚未下载过。</summary>
    public string State { get; init; } = "";
    /// <summary>可选中下载（未入库且不在下载队列中）。</summary>
    public bool Selectable { get; init; }

    /// <summary>选择集合里的键；站点用 (gid, token) 二元组定位画廊，两者缺一不可。</summary>
    public string Key => $"{Gid}:{Token}";

    public Visibility TagVisibility => TagText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility MetaVisibility => MetaText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>状态文案：已品悦在界面上一律显示为「已下载」。</summary>
    public string StateText => State == "已品悦" ? I18n.Tr("已下载") : State;
    public Visibility StateVisibility => State.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    // 卡内按钮行二选一：未下载的可 选择/下载；已下载或下载中则是禁用的状态按钮
    public Visibility SelectVisibility => Selectable ? Visibility.Visible : Visibility.Collapsed;
    public Visibility BusyVisibility => Selectable ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>已入库/下载中的降亮，与 Web 的 .card.dim 等价。</summary>
    public double CardOpacity => Selectable ? 1.0 : 0.5;   // Web .card.dim

    /// <summary>置灰：降亮且悬停不描边（Web .card.dim:hover）。</summary>
    public bool Dimmed => !Selectable;

    private bool _isPicked;
    public bool IsPicked
    {
        get => _isPicked;
        set
        {
            if (!Set(ref _isPicked, value))
                return;
            Raise(nameof(PickText));
            Raise(nameof(PickBackground));
            Raise(nameof(PickBorder));
            Raise(nameof(PickForeground));
        }
    }

    /// <summary>已选时描边也转强调色（.primary 的底与描边同色），未选是普通描边。</summary>
    public Brush PickBorder => IsPicked
        ? Application.Current?.TryFindResource("AccentBrush") as Brush ?? Brushes.DodgerBlue
        : Application.Current?.TryFindResource("BorderBrush") as Brush ?? Brushes.DimGray;

    /// <summary>选择按钮文案：未选「选择」，已选「已选」（对齐 Web 的 .mcard-actions 按钮）。</summary>
    public string PickText => IsPicked ? I18n.Tr("已选") : I18n.Tr("选择");

    /// <summary>已选时按钮转强调色底（等价 Web 的 .mcard-actions button.primary）。</summary>
    public Brush PickBackground => IsPicked
        ? Application.Current?.TryFindResource("AccentBrush") as Brush ?? Brushes.DodgerBlue
        : Application.Current?.TryFindResource("ButtonBrush") as Brush ?? Brushes.DimGray;   // .mcard-actions button：surface2

    /// <summary>强调色底上用白字，未选时用常规文字色。</summary>
    public Brush PickForeground => IsPicked
        ? Brushes.White
        : Application.Current?.TryFindResource("TextBrush") as Brush ?? Brushes.White;

    private ImageSource? _thumb;
    public ImageSource? Thumb { get => _thumb; set => Set(ref _thumb, value); }
}

/// <summary>
/// 「作品搜索」分区中 E-Hentai 来源的结果区：搜画廊 → 选本子 → 批量/单本下载。
/// 与 FANBOX 一样只做搜索与下载，不含媒体库浏览——下好的画廊落在磁盘的媒体库目录里。
///
/// 交互与样式以 Web 端 src/Web/js/ehentai.js 为基准：卡内按钮选择、下拉到底自动翻页、
/// 已下载/下载中的置灰且不可选、点卡片本体进详情看内容；空态 / 加载 / 报错画在结果区（<see cref="SearchEmpty"/>）。
/// 工具栏（返回 · 来源下拉 · 输入框 · 查询 · 详情页的下载 / 打开）由宿主 <see cref="SearchPage"/> 提供。
/// 层级（_level）：results（画廊网格）/ detail（单本画廊内容）——站点搜索直接出画廊，没有中间层。
/// </summary>
public partial class EhentaiSearchView : UserControl
{
    private readonly ObservableCollection<EhCardItem> _cards = [];
    /// <summary>已加载的画廊元数据（入队时按 gid 回查，不必重新请求站点）。</summary>
    private readonly List<EhGallery> _galleries = [];

    private string _level = "results";
    private int _generation;        // 请求代际：新一轮搜索即作废在途请求与缩略图加载

    // 搜索与翻页（站点是游标翻页，没有页号）
    private string _keyword = "";
    private string _next = "";
    private bool _hasMore;
    private bool _loadingMore;
    private DateTime _retryAfter;   // 翻页失败后的退避：这之前不再请求（Web pagedObserver 的 5 秒）
    private bool _enqueuing;        // 同一时刻只入队一批（Web once('ehEnqueue')）

    // 两层各自的空态 / 加载 / 报错（null = 正常显示内容），同 Web 两个 pane 各自保留内容
    private EmptyState? _resultsEmpty;
    private EmptyState? _detailEmpty;

    // 画廊详情
    private readonly ObservableCollection<EhImageItem> _detailImages = [];
    // 整本图片网格的分页（Web ehDetail：列表页 p 从 0 起，每页 20 张，下拉到底再取下一页）
    private EhGalleryRef? _detailRef;
    private int _detailPage;
    private bool _detailHasMore;
    private bool _detailLoadingMore;
    private DateTime _detailRetryAfter;   // 详情网格翻页失败后的退避（同上）
    // 逐张取真图（Web ehPumpPages）：同时最多 EhPageParallel 张，额度用尽即停
    private const int EhPageParallel = 2;
    private int _detailActive;
    private bool _detailHalted;
    private EhGallery? _detailGallery;
    private string _detailState = "";
    private bool _detailReady;  // 本本画廊信息已取到并渲染（之前不亮搜索栏上的下载 / 打开）
    private bool _detailBusy;   // 搜索栏上的「下载」正在入队（显示「入队中…」）
    private int _detailGen;     // 详情请求代际：与 _generation 分开，看详情不该作废网格的分页

    // 看图覆盖层（Lightbox）：当前看的是 _detailImages 的第几格（-1 = 没开）；每翻一页 +1 代际，取图回来时已翻走就丢掉
    private int _lbIndex = -1;
    private int _lbGen;

    /// <summary>真图的本地临时副本目录：看图覆盖层直接读，不再为同一页重取（重取要再耗看图额度）。</summary>
    private static string PreviewCacheDir =>
        Path.Combine(Path.GetTempPath(), "R-18MediaLibrary", "ehentai-preview");

    /// <summary>计数行文案变化（宿主显示在搜索栏下方；只放计数，空态与报错画在结果区）。</summary>
    public event Action<string>? StatusChanged;

    /// <summary>搜索栏上的「返回」按钮是否应该显示。</summary>
    public event Action<bool>? BackAvailabilityChanged;

    /// <summary>当前是否可返回上一层（宿主切回本来源时用它恢复返回按钮）。</summary>
    public bool CanGoBack => _level == "detail";

    /// <summary>返回按钮文案：所有来源一律「返回」（对齐 Web ehUpdateToolbarBtns）。</summary>
    public string BackLabel => I18n.Tr("返回");

    /// <summary>详情页「下载 / 打开」的显隐、文案或可用性变了（宿主据此刷新搜索栏上那两颗按钮）。</summary>
    public event Action? DetailDownloadChanged;

    /// <summary>搜索栏上的「下载 / 打开」是否该显示：只在详情层、画廊信息取到之后。</summary>
    public bool CanDownloadDetail => _level == "detail" && _detailGallery != null && _detailReady;

    /// <summary>「下载」按钮文案：已入库/下载中时显示状态（Web ehUpdateToolbarBtns）；入队途中「入队中…」。</summary>
    public string DetailDownloadLabel => _detailBusy ? I18n.Tr("入队中…") : _detailState switch
    {
        "已品悦" => I18n.Tr("已下载"),
        "下载中" or "已下载" => I18n.Tr(_detailState),
        _ => I18n.Tr("下载"),
    };

    /// <summary>「下载」是否可点：已入库/下载中的不能再下，入队途中不能再点。</summary>
    public bool DetailDownloadEnabled => !_detailBusy && _detailState is not ("已品悦" or "下载中" or "已下载");

    /// <summary>宿主搜索栏的「下载」：只入队当前详情这一本。</summary>
    public void DownloadDetail()
    {
        if (_detailGallery is { } g && DetailDownloadEnabled)
            _ = EnqueueAsync([$"{g.Gid}:{g.Token}"], null, fromDetail: true);
    }

    /// <summary>宿主搜索栏的「打开」：交给系统默认浏览器（桌面固有能力，Web 端是普通超链接）。</summary>
    public void OpenDetailInBrowser()
    {
        if (_detailGallery is null)
            return;
        try
        {
            Process.Start(new ProcessStartInfo(_detailGallery.PageUrl) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "打开画廊页");
        }
    }

    /// <summary>宿主的返回按钮：从详情回到画廊网格（网格与已翻页数据都还在，恢复计数行即可）。</summary>
    public void GoBack()
    {
        if (_level != "detail")
            return;
        ShowLevel("results");
        SetStatus(CountText());
    }

    public EhentaiSearchView()
    {
        InitializeComponent();
        CardList.ItemsSource = _cards;
        DetailPages.ItemsSource = _detailImages;
        RetranslateUi();
        I18n.LanguageChanged += RetranslateUi;
        // 切走来源 / 分区时关掉看图层：它只盖在本视图上，留着的话切回来还开着（同 Web 换分区关灯箱）
        IsVisibleChanged += (_, e) => { if (!(bool)e.NewValue) CloseLightbox(); };
    }

    private void RetranslateUi()
    {
        SelectAllButton.Content = I18n.Tr("全选");
        SelectNoneButton.Content = I18n.Tr("清空");
        if (!_enqueuing)
            DownloadSelectedButton.Content = I18n.Tr("下载选中");
        LightboxBackButton.Content = "← " + I18n.Tr("返回");
        UpdateSelectInfo();
    }

    /// <summary>输入框的占位提示（宿主切到本来源时取用，同 Web 的 SEARCH_SOURCES.ehentai.placeholder）。</summary>
    public static string InputHint =>
        I18n.Tr("关键字 / 标签（如 artist:xxx），或 E-Hentai 画廊链接");

    /// <summary>当前结果计数/提示文案；宿主切回本来源时用它恢复计数行。</summary>
    public string CurrentStatus { get; private set; } = "";

    private void SetStatus(string text)
    {
        CurrentStatus = text;
        StatusChanged?.Invoke(text);
    }

    private void ShowLevel(string level)
    {
        _level = level;
        if (level != "detail")
            CloseLightbox();
        ApplyPane();
        BackAvailabilityChanged?.Invoke(CanGoBack);
        DetailDownloadChanged?.Invoke();
    }

    /// <summary>
    /// 按当前层级摆结果区：该层有空态 / 加载 / 报错就只画它（Web 的 .empty 占满那个 pane），否则显示内容。
    /// 选择条只在画廊网格有结果时才出现（空结果、出错时收起）。
    /// </summary>
    private void ApplyPane()
    {
        var empty = _level == "results" ? _resultsEmpty : _detailEmpty;
        SelectBar.Visibility = _level == "results" && _resultsEmpty is null && _cards.Count > 0
            ? Visibility.Visible : Visibility.Collapsed;
        CardList.Visibility = _level == "results" ? Visibility.Visible : Visibility.Collapsed;
        DetailPane.Visibility = _level == "detail" && empty is null ? Visibility.Visible : Visibility.Collapsed;
        SearchEmpty.Show(EmptyHost, empty);
    }

    // ---------- 搜索 ----------

    /// <summary>
    /// 由宿主的「查询」触发。输入可以是关键字/标签，也可以直接粘贴画廊链接
    /// （粘链接时跳过搜索，径直把那一本列出来）。
    /// </summary>
    public async Task RunSearchAsync(string raw)
    {
        raw = (raw ?? "").Trim();
        if (raw.Length == 0)
            return;

        var generation = ++_generation;
        _keyword = raw;
        _next = "";
        _hasMore = false;
        _loadingMore = false;
        _retryAfter = default;
        _cards.Clear();
        _galleries.Clear();
        _resultsEmpty = new EmptyState(I18n.Tr("正在搜索画廊…"), Loading: true);
        ShowLevel("results");
        UpdateSelectInfo();
        SetStatus("");

        EhSearchResult result;
        try
        {
            // 贴的是画廊链接：跳过搜索，直接取这一本的元数据
            if (EhentaiApi.ParseGalleryInput(raw) is { } direct)
            {
                var one = await EhentaiApi.GetGalleryAsync(direct);
                result = one is null
                    ? new EhSearchResult { Error = I18n.Tr("未找到该画廊（可能已下架，或里站需要登录 cookie）") }
                    : new EhSearchResult { Items = [one] };
            }
            else
            {
                result = await EhentaiApi.SearchAsync(raw);
            }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException)
        {
            result = new EhSearchResult { Error = I18n.Tr("加载失败，请重试") };
        }
        if (generation != _generation)
            return;

        // 空结果与出错都画在结果区（Web .empty），计数行留空、选择条不出现
        if (result.Error is { Length: > 0 } error)
        {
            _resultsEmpty = new EmptyState(error);
            ApplyPane();
            return;
        }
        if (result.Items.Count == 0)
        {
            _resultsEmpty = new EmptyState(I18n.Tr("没有匹配的画廊"));
            ApplyPane();
            return;
        }
        _resultsEmpty = null;
        _next = result.Next;
        _hasMore = result.HasMore;
        AppendGalleries(result.Items);
        ApplyPane();
        SetStatus(CountText());
        _ = LoadThumbnailsAsync(generation);
    }

    /// <summary>
    /// 取下一页并追加到网格（站点是游标翻页，带上一页返回的游标）。
    /// 取不到就停在已加载的部分，5 秒后可再试（Web pagedObserver 的退避）。
    /// </summary>
    private async Task LoadMoreAsync(int generation)
    {
        if (_loadingMore || !_hasMore)
            return;
        _loadingMore = true;
        try
        {
            EhSearchResult result;
            try
            {
                result = await EhentaiApi.SearchAsync(_keyword, _next);
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException)
            {
                result = new EhSearchResult { Error = e.Message };
            }
            if (generation != _generation)
                return;
            if (result.Error is { Length: > 0 })
            {
                _retryAfter = DateTime.Now + SearchEmpty.PagingRetry;
                _ = RetryPagingAsync(generation);
                return;
            }
            if (result.Items.Count == 0)
            {
                _hasMore = false;
                SetStatus(CountText());
                return;
            }
            _next = result.Next;
            _hasMore = result.HasMore;
            AppendGalleries(result.Items);
            SetStatus(CountText());
            _ = LoadThumbnailsAsync(generation);
        }
        finally
        {
            _loadingMore = false;
        }
    }

    /// <summary>把一页画廊转成卡片追加进网格，并记下元数据供入队复用。</summary>
    private void AppendGalleries(IReadOnlyList<EhGallery> items)
    {
        var states = EhentaiService.GalleryStates(items.Select(g => g.Gid));
        foreach (var g in items)
        {
            _galleries.Add(g);
            var state = states.GetValueOrDefault(g.Gid.ToString(), "");
            _cards.Add(new EhCardItem
            {
                Gid = g.Gid,
                Token = g.Token,
                Title = g.DisplayTitle.Length > 0 ? g.DisplayTitle : g.Gid.ToString(),
                ThumbUrl = g.Thumb,
                TagText = g.Category,
                MetaText = g.FileCount > 0 ? I18n.Format(I18n.Tr("{n} 页"), ("n", g.FileCount)) : "",
                State = state,
                Selectable = state.Length == 0,
            });
        }
    }

    /// <summary>网格的计数行文案（加载完与从详情返回时共用同一处；没有画廊时留空，同 Web ehUpdateCount）。</summary>
    private string CountText() => _cards.Count == 0 ? "" :
        I18n.Format(I18n.Tr("已加载 {n} 本画廊"), ("n", _cards.Count)) +
        (_hasMore ? I18n.Tr("（下拉加载更多）") : "");

    /// <summary>翻页失败后隔 5 秒，若仍停在底部附近就再取一次（Web pagedObserver 的退避重试）。</summary>
    private async Task RetryPagingAsync(int generation)
    {
        await Task.Delay(SearchEmpty.PagingRetry);
        if (generation == _generation && _level == "results" && SearchEmpty.NearBottom(CardList))
            await LoadMoreAsync(generation);
    }

    /// <summary>滚动到离底 800 以内时自动加载下一页（同 Web pagedObserver，与其它来源的网格一致）。</summary>
    private void CardList_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_level != "results" || !_hasMore || _loadingMore || DateTime.Now < _retryAfter)
            return;
        if (SearchEmpty.NearBottom(e))
            _ = LoadMoreAsync(_generation);
    }

    /// <summary>点卡片本体进入画廊详情（选择仍由卡内「选择」按钮负责）。</summary>
    private void CardList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CardList.SelectedItem is not EhCardItem item)
            return;
        CardList.SelectedItem = null;
        _ = OpenGalleryAsync(item);
    }

    // ---------- 画廊详情 ----------

    /// <summary>
    /// 点画廊卡进入（对齐 Web ehOpenGallery / ehRenderGallery）：上半封面 + 字段，
    /// 下半「全部图片（N 页）」整本图片网格，下拉到底再翻下一列表页。
    ///
    /// 网格每格是该页真图（站点显示图，不取原图），按页码顺序、只取视口附近的格子逐张加载：
    /// 站点的缩略图是 20 张一拼的雪碧图，整张下完才裁得出任何一格，一批只能同时冒出来。
    /// 真图消耗看图额度，所以滚到哪取到哪、额度用尽即停。
    /// </summary>
    private async Task OpenGalleryAsync(EhCardItem card)
    {
        var generation = ++_detailGen;
        _detailState = card.State;
        _detailGallery = _galleries.FirstOrDefault(g => g.Gid == card.Gid);
        _detailReady = false;
        _detailBusy = false;
        _detailEmpty = new EmptyState(I18n.Tr("正在获取画廊内容…"), Loading: true);
        ShowLevel("detail");
        // 标题已写在详情页里，计数行不再重复（Web ehOpenGallery 同）
        SetStatus("");

        // 先清空上一本的内容，免得新旧混显
        DetailTitle.Text = card.Title;
        DetailMainImage.Source = null;
        _detailImages.Clear();
        _detailActive = 0;
        _detailHalted = false;
        DetailFields.Children.Clear();
        DetailPagesHeader.Visibility = Visibility.Collapsed;
        DetailNotice.Visibility = Visibility.Collapsed;
        DetailMore.Text = "";
        DetailNoImage.Visibility = Visibility.Collapsed;
        DetailPane.ScrollToTop();

        var gref = new EhGalleryRef(card.Gid, card.Token);
        _detailRef = gref;
        _detailPage = 0;
        _detailHasMore = false;
        _detailLoadingMore = false;
        _detailRetryAfter = default;
        EhGallery? gallery;
        IReadOnlyList<EhImagePage>? first;
        try
        {
            gallery = _detailGallery ?? await EhentaiApi.GetGalleryAsync(gref);
            first = gallery is null ? null : await EhentaiApi.GetListingPageAsync(gref, 0);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException)
        {
            gallery = null;
            first = null;
        }
        if (generation != _detailGen || _level != "detail")
            return;
        if (gallery is null)
        {
            // 出错画在结果区（Web .empty），「下载 / 打开」不出现
            _detailEmpty = new EmptyState(I18n.Tr("获取画廊信息失败"));
            ApplyPane();
            return;
        }
        _detailEmpty = null;
        _detailGallery = gallery;
        RenderDetail(gallery);
        ApplyPane();
        _detailReady = true;
        DetailDownloadChanged?.Invoke();
        _ = LoadCoverAsync(card.ThumbUrl.Length > 0 ? card.ThumbUrl : gallery.Thumb, generation);

        if (first is null)
        {
            DetailMore.Text = I18n.Tr("获取画廊图片列表失败");
            return;
        }
        _detailHasMore = first.Count >= EhentaiApi.ListingPageSize;
        AppendPages(first, generation);
    }

    /// <summary>渲染详情：标题 + 字段 + 「全部图片」小标题（网格随后分批填充）。</summary>
    private void RenderDetail(EhGallery gallery)
    {
        var done = _detailState == "已品悦";

        DetailTitle.Text = gallery.DisplayTitle;

        if (gallery.Title.Length > 0 && gallery.Title != gallery.DisplayTitle)
            AddDetailField(I18n.Tr("原名"), gallery.Title);
        AddDetailField(I18n.Tr("社团/作者"), EhentaiService.MakerNameOf(gallery));
        AddDetailField(I18n.Tr("分类"), gallery.Category);
        AddDetailField(I18n.Tr("投稿者"), gallery.Uploader);
        AddDetailField(I18n.Tr("投稿"),
            gallery.PostedUnix > 0 ? gallery.Posted.ToString("yyyy-MM-dd") : "");   // 同 Web：只到日期
        AddDetailField(I18n.Tr("评分"), gallery.Rating);
        AddDetailField(I18n.Tr("页数"),
            gallery.FileCount > 0 ? I18n.Format(I18n.Tr("{n} 页"), ("n", gallery.FileCount)) : "");
        if (gallery.Tags.Count > 0)
            AddDetailField(I18n.Tr("标签"), TagPanel(gallery.Tags));
        AddDetailField(I18n.Tr("状态"), done ? I18n.Tr("已下载")
            : _detailState.Length > 0 ? _detailState : I18n.Tr("未下载"));
        if (gallery.Expunged)
            AddDetailField(I18n.Tr("提示"), I18n.Tr("该画廊已在站点被删除，内容可能不全"));

        DetailPagesHeader.Text = I18n.Format(I18n.Tr("全部图片（{n} 页）"),
            ("n", gallery.FileCount > 0 ? gallery.FileCount.ToString() : "?"));
        DetailPagesHeader.Visibility = Visibility.Visible;
    }

    private void AddDetailField(string key, string value)
    {
        if (value.Length == 0)
            return;
        AddDetailField(key, new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap });
    }

    /// <summary>标签一个个排成小块（Web .tag：强调色字、右 8 下 4 的间距、自动换行），不再连成一串纯文本。</summary>
    private WrapPanel TagPanel(IEnumerable<string> tags)
    {
        var panel = new WrapPanel();
        foreach (var tag in tags)
            panel.Children.Add(new TextBlock
            {
                Text = tag,
                Foreground = TryFindResource("AccentLightBrush") as Brush,
                Margin = new Thickness(0, 0, 8, 4),
            });
        return panel;
    }

    /// <summary>Web .fields：两列栅格「键 | 值」，键 muted 13px，行距 6、列距 14（键列靠 SharedSizeGroup 对齐）。</summary>
    private void AddDetailField(string key, FrameworkElement value)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, SharedSizeGroup = "ehk" });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.Children.Add(new TextBlock
        {
            Text = key,
            FontSize = 13,
            Foreground = TryFindResource("CaptionBrush") as Brush,
            Margin = new Thickness(0, 1, 14, 0),
        });
        Grid.SetColumn(value, 1);
        row.Children.Add(value);
        DetailFields.Children.Add(row);
    }

    /// <summary>详情上半的封面（Web .gallery img.main：只是张封面，点不开东西）。</summary>
    private async Task LoadCoverAsync(string url, int generation)
    {
        if (url.Length == 0)
        {
            DetailNoImage.Text = I18n.Tr("取不到封面");
            DetailNoImage.Visibility = Visibility.Visible;
            return;
        }
        try
        {
            using var client = Http.CreateClient(TimeSpan.FromSeconds(20));
            var bytes = await EhentaiApi.GetImageBytesAsync(client, url);
            if (generation != _detailGen)
                return;
            DetailMainImage.Source = Decode(bytes);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException
                                      or NotSupportedException or ArgumentException)
        {
            if (generation != _detailGen)
                return;
            DetailNoImage.Text = I18n.Tr("取不到封面");
            DetailNoImage.Visibility = Visibility.Visible;
        }
    }

    /// <summary>
    /// 滚动时补取视口附近的图；滚到离底部 800 以内时取下一列表页（同 Web ehSetupDetailPaging 用的 pagedObserver）。
    /// </summary>
    private void DetailPane_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_level == "detail")
            PumpDetailPages(_detailGen);
        if (_level != "detail" || !_detailHasMore || _detailLoadingMore || _detailRef is not { } gref
            || DateTime.Now < _detailRetryAfter)
            return;
        if (SearchEmpty.NearBottom(e))
            _ = LoadMorePagesAsync(gref, _detailGen);
    }

    /// <summary>
    /// 取下一列表页（每页 20 张）。取不到不再永久停住：清掉提示、5 秒后若仍在底部附近就再试（Web pagedObserver 的退避）。
    /// </summary>
    private async Task LoadMorePagesAsync(EhGalleryRef gref, int generation)
    {
        _detailLoadingMore = true;
        DetailMore.Text = I18n.Tr("正在加载更多…");
        IReadOnlyList<EhImagePage>? pages;
        try
        {
            pages = await EhentaiApi.GetListingPageAsync(gref, _detailPage + 1);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException)
        {
            pages = null;
        }
        if (generation != _detailGen || _level != "detail")
        {
            _detailLoadingMore = false;
            return;
        }
        if (pages is null)
        {
            DetailMore.Text = "";
            _detailLoadingMore = false;
            _detailRetryAfter = DateTime.Now + SearchEmpty.PagingRetry;
            _ = RetryDetailPagingAsync(gref, generation);
            return;
        }
        _detailPage++;
        _detailHasMore = pages.Count >= EhentaiApi.ListingPageSize;
        DetailMore.Text = "";
        AppendPages(pages, generation);
        _detailLoadingMore = false;
    }

    private async Task RetryDetailPagingAsync(EhGalleryRef gref, int generation)
    {
        await Task.Delay(SearchEmpty.PagingRetry);
        if (generation != _detailGen || _level != "detail" || !_detailHasMore || _detailLoadingMore)
            return;
        if (DetailPane.VerticalOffset + DetailPane.ViewportHeight >= DetailPane.ExtentHeight - SearchEmpty.PagingMargin)
            await LoadMorePagesAsync(gref, generation);
    }

    /// <summary>把一列表页（≤20 张）加进网格；图由 <see cref="PumpDetailPages"/> 按页码、按可见性逐张取。</summary>
    private void AppendPages(IReadOnlyList<EhImagePage> pages, int generation)
    {
        foreach (var p in pages.Where(x => x.HasThumb))
            _detailImages.Add(new EhImageItem
            {
                Index = p.Index,
                Name = p.FileName,
                PageUrl = p.Url,
                W = p.TileW > 0 ? p.TileW : 200,
                H = p.TileH > 0 ? p.TileH : 283,
            });
        if (_detailImages.Count == 0 && !_detailHasMore)
            DetailMore.Text = I18n.Tr("取不到预览图");
        // 格子要等一轮布局才生成，布局完再按可见性开取
        Dispatcher.BeginInvoke(new Action(() => PumpDetailPages(generation)),
            System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>
    /// 取下一张：视口上下各一屏内、还没取过的格子里页码最小的那张（Web ehPumpPages + rootMargin 600），
    /// 同时最多 <see cref="EhPageParallel"/> 张。滚动、每张取完、新一列表页加进来时各调一次。
    /// </summary>
    private void PumpDetailPages(int generation)
    {
        if (generation != _detailGen || _level != "detail" || _detailHalted)
            return;
        var viewport = DetailPane.ViewportHeight;
        if (viewport <= 0)
            return;
        for (var i = 0; i < _detailImages.Count && _detailActive < EhPageParallel; i++)
        {
            var item = _detailImages[i];
            if (item.State != "idle")
                continue;
            if (DetailPages.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement cell)
                continue;
            double y;
            try
            {
                y = cell.TransformToAncestor(DetailPane).Transform(default).Y;
            }
            catch (InvalidOperationException)
            {
                continue;   // 这一格还没排完版，等下一次滚动/布局再说
            }
            if (y > viewport * 2 || y + cell.ActualHeight < -viewport)
                continue;
            _detailActive++;
            _ = LoadDetailPageAsync(item, generation);
        }
    }

    private async Task LoadDetailPageAsync(EhImageItem item, int generation)
    {
        item.State = "loading";
        item.Mark = "…";
        try
        {
            // 网格只要站点显示图，不按设置取原图：格子才两三百像素宽，原图更耗额度
            var link = await EhentaiApi.ResolveImageAsync(item.PageUrl, original: false);
            if (generation != _detailGen)
                return;
            if (!link.Ok)
            {
                if (link.Throttled)
                {
                    item.State = "idle";
                    item.Mark = "";
                    _detailHalted = true;
                    DetailNotice.Text = I18n.Tr("E-Hentai 看图额度已用尽，已暂停加载图片（额度恢复后重新打开本篇即可；点格子仍可单独查看）");
                    DetailNotice.Visibility = Visibility.Visible;
                    return;
                }
                throw new HttpRequestException(link.Error);
            }
            var bytes = await EhentaiApi.GetImageBytesAsync(Http.Shared(TimeSpan.FromSeconds(60)), link.Url);
            if (generation != _detailGen)
                return;
            // 格子里按两倍格宽解码就够清楚，整张留给看图覆盖层（读本地副本）
            item.Thumb = Decode(bytes, (int)(item.W * 2));
            item.State = "done";
            item.Mark = "";
            item.LocalPath = await SaveLocalCopyAsync(item, bytes, original: false);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // 单张失败不影响其它（取不到 / 解不开，例如没装 WebP 解码器时的 WebP 图）
            if (generation != _detailGen)
                return;
            item.State = "failed";
            item.Mark = "✕";
        }
        finally
        {
            if (generation == _detailGen)
            {
                _detailActive--;
                PumpDetailPages(generation);
            }
        }
    }

    /// <summary>
    /// 原样落一份到临时目录（扩展名按文件头定），返回路径；落不下返回空串。
    /// 看图覆盖层直接读这份，不再为同一页重取（每取一次都要耗看图额度）。原图与显示图分开存。
    /// </summary>
    private async Task<string> SaveLocalCopyAsync(EhImageItem item, byte[] bytes, bool original)
    {
        if (_detailGallery is null)
            return "";
        try
        {
            var dir = Path.Combine(PreviewCacheDir, _detailGallery.Gid.ToString());
            Directory.CreateDirectory(dir);
            var local = Path.Combine(dir, item.Index.ToString("D4") + (original ? "_orig" : "")
                + ImageHostService.SniffImageExtension(bytes));
            await File.WriteAllBytesAsync(local, bytes);
            return local;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    private static BitmapImage Decode(byte[] bytes, int decodeWidth = 0)
    {
        var image = new BitmapImage();
        using (var ms = new MemoryStream(bytes))
        {
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            if (decodeWidth > 0)
                image.DecodePixelWidth = decodeWidth;
            image.StreamSource = ms;
            image.EndInit();
        }
        image.Freeze();
        return image;
    }

    // ---------- 看图覆盖层（对齐 Web 的灯箱 LB.open(urls, idx)）----------
    //
    // 页内覆盖层，不再开独立窗口：点任意一格都从那一页打开（还没取到的页在覆盖层里现取），
    // 左右翻遍整本已列出的页（不循环，到头禁用），Esc / 点空白 / 「← 返回」关闭。
    // 画质同 Web：配置为原图（ehentai.original）且已登录时取原图，否则用站点显示图——
    // 显示图网格里多半已经取过，直接读本地副本，不再多耗一次看图额度。

    /// <summary>点网格里的一页：从这一页打开看图覆盖层。</summary>
    private void DetailPage_Click(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not EhImageItem item)
            return;
        var index = _detailImages.IndexOf(item);
        if (index < 0)
            return;
        _lbIndex = index;
        Lightbox.Visibility = Visibility.Visible;
        Lightbox.Focus();
        Keyboard.Focus(Lightbox);
        _ = ShowLightboxPageAsync();
    }

    private void CloseLightbox()
    {
        if (_lbIndex < 0)
            return;
        _lbIndex = -1;
        _lbGen++;
        Lightbox.Visibility = Visibility.Collapsed;
        LightboxImage.Source = null;
        SearchEmpty.Show(LightboxStatus, null);
    }

    /// <summary>翻页：不循环，到头即止（两侧按钮此时已禁用）。</summary>
    private void StepLightbox(int delta)
    {
        var next = _lbIndex + delta;
        if (_lbIndex < 0 || next < 0 || next >= _detailImages.Count)
            return;
        _lbIndex = next;
        _ = ShowLightboxPageAsync();
    }

    private async Task ShowLightboxPageAsync()
    {
        if (_lbIndex < 0 || _lbIndex >= _detailImages.Count)
            return;
        var gen = ++_lbGen;
        var detailGen = _detailGen;
        var item = _detailImages[_lbIndex];
        var total = Math.Max(_detailImages.Count, _detailGallery?.FileCount ?? 0);
        var name = item.Name.Length > 0 ? item.Name : I18n.Format(I18n.Tr("第 {n} 页"), ("n", item.Index));
        LightboxTitle.Text = $"{name}　{_lbIndex + 1} / {total}";
        LightboxPrevButton.IsEnabled = _lbIndex > 0;
        LightboxNextButton.IsEnabled = _lbIndex < _detailImages.Count - 1;
        LightboxImage.Source = null;
        SearchEmpty.Show(LightboxStatus, new EmptyState(I18n.Tr("正在加载…"), Loading: true));

        var original = AppConfig.EhentaiOriginal && EhentaiApi.HasCookie;
        try
        {
            var path = original ? item.OriginalPath : item.LocalPath;
            byte[]? bytes = null;
            if (path.Length == 0 || !File.Exists(path))
            {
                var link = await EhentaiApi.ResolveImageAsync(item.PageUrl, original);
                if (gen != _lbGen || detailGen != _detailGen)
                    return;
                if (!link.Ok)
                {
                    SearchEmpty.Show(LightboxStatus, new EmptyState(link.Throttled
                        ? I18n.Tr("E-Hentai 看图额度已用尽，额度恢复后再看")
                        : I18n.Tr("取不到这一页的图片")));
                    return;
                }
                bytes = await EhentaiApi.GetImageBytesAsync(Http.Shared(TimeSpan.FromSeconds(60)), link.Url);
                if (gen != _lbGen || detailGen != _detailGen)
                    return;
                path = await SaveLocalCopyAsync(item, bytes, original);
                if (original)
                    item.OriginalPath = path;
                else
                {
                    item.LocalPath = path;
                    // 显示图顺带补上网格里那一格，省得网格再为它耗一次额度
                    if (item.State != "done")
                    {
                        item.Thumb = Decode(bytes, (int)(item.W * 2));
                        item.State = "done";
                        item.Mark = "";
                    }
                }
            }
            var image = path.Length > 0 && File.Exists(path) ? DecodeFile(path) : Decode(bytes ?? []);
            if (gen != _lbGen)
                return;
            LightboxImage.Source = image;
            SearchEmpty.Show(LightboxStatus, null);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // 取不到 / 解不开（例如没装 WebP 解码器时的 WebP 图）
            if (gen == _lbGen)
                SearchEmpty.Show(LightboxStatus, new EmptyState(I18n.Tr("取不到这一页的图片")));
        }
    }

    private static BitmapImage DecodeFile(string path)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.UriSource = new Uri(path);
        image.EndInit();
        image.Freeze();
        return image;
    }

    private void LightboxClose_Click(object sender, RoutedEventArgs e) => CloseLightbox();

    private void LightboxPrev_Click(object sender, RoutedEventArgs e) => StepLightbox(-1);

    private void LightboxNext_Click(object sender, RoutedEventArgs e) => StepLightbox(1);

    /// <summary>点空白处（不是图、不是按钮）关闭（Web：点灯箱背景关闭）。</summary>
    private void Lightbox_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, Lightbox))
            CloseLightbox();
    }

    /// <summary>Esc 关闭，← → 翻页（Web 灯箱的键盘操作）。</summary>
    private void Lightbox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                CloseLightbox();
                e.Handled = true;
                break;
            case Key.Left:
                StepLightbox(-1);
                e.Handled = true;
                break;
            case Key.Right:
                StepLightbox(1);
                e.Handled = true;
                break;
        }
    }

    // ---------- 选择与下载 ----------

    /// <summary>卡内「选择/已选」：翻转该卡片的选中态。</summary>
    private void PickButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;   // 不让点击冒泡成 ListBoxItem 选中，否则会顺带进详情
        if ((sender as FrameworkElement)?.DataContext is not EhCardItem card)
            return;
        card.IsPicked = !card.IsPicked;
        UpdateSelectInfo();
    }

    /// <summary>卡内「下载」：只入队这一本（入队途中这颗按钮显示「入队中…」）。</summary>
    private void DownloadOne_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if ((sender as FrameworkElement)?.DataContext is EhCardItem card)
            _ = EnqueueAsync([card.Key], sender as Button);
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e) => SetAllPicked(true);

    private void SelectNone_Click(object sender, RoutedEventArgs e) => SetAllPicked(false);

    private void SetAllPicked(bool picked)
    {
        foreach (var card in _cards.Where(c => c.Selectable))
            card.IsPicked = picked;
        UpdateSelectInfo();
    }

    private void UpdateSelectInfo()
    {
        var count = _cards.Count(c => c.Selectable && c.IsPicked);
        SelectInfo.Text = I18n.Format(I18n.Tr("已选 {n} 本"), ("n", count));
        DownloadSelectedButton.IsEnabled = count > 0;
    }

    /// <summary>操作条「下载选中」：批量入队当前选中的画廊。</summary>
    private void DownloadSelected_Click(object sender, RoutedEventArgs e) =>
        _ = EnqueueAsync(_cards.Where(c => c.Selectable && c.IsPicked).Select(c => c.Key).ToList(),
            DownloadSelectedButton);

    /// <summary>
    /// 选媒体库 → 入队 → 提示 → 把入队成功的画廊就地转为"下载中"（对齐 Web ehEnqueue：无需重新搜索）。
    /// 入队要现抓每本的图片页清单（一本几百张图要翻十几页），期间被点的那颗按钮显示「入队中…」并禁用
    /// （button 为 null 时是搜索栏上的详情「下载」，经 fromDetail 由宿主重画），不再用整块遮罩。
    /// </summary>
    private async Task EnqueueAsync(IReadOnlyList<string> keys, Button? button, bool fromDetail = false)
    {
        var wanted = keys.ToHashSet();
        var picked = _cards.Where(c => wanted.Contains(c.Key)).ToList();
        var galleries = _galleries
            .Where(g => picked.Any(c => c.Gid == g.Gid))
            .ToList();
        // 详情页直接粘链接进来的画廊可能不在网格里：用详情那份
        if (galleries.Count == 0 && fromDetail && _detailGallery is { } only)
            galleries.Add(only);
        if (galleries.Count == 0 || _enqueuing)
            return;
        _enqueuing = true;
        try
        {
            // 有媒体库配置时先选下载目标（标题同 Web pickTarget(libs, 'E-Hentai')）
            string? targetFolder = null, targetLib = null;
            if (AppConfig.ReadMediaLibs().Count > 0)
            {
                var dialog = new DownTargetDialog(label: "E-Hentai");
                if (!dialog.Show(Window.GetWindow(this)))
                    return;
                targetFolder = dialog.SelectedFolder;
                targetLib = dialog.SelectedLib;
            }

            var original = button?.Content;
            if (button != null)
            {
                button.IsEnabled = false;
                button.Content = I18n.Tr("入队中…");
            }
            if (fromDetail)
            {
                _detailBusy = true;
                DetailDownloadChanged?.Invoke();
            }

            EhentaiEnqueueResult result;
            try
            {
                result = await EhentaiService.EnqueueGalleriesAsync(galleries, targetFolder, targetLib, null);
            }
            finally
            {
                if (button != null)
                {
                    button.Content = original;
                    button.IsEnabled = true;
                }
                _detailBusy = false;
            }

            if (!result.Ok)
            {
                UpdateSelectInfo();
                DetailDownloadChanged?.Invoke();
                InAppDialog.Warn(this, result.Error ?? I18n.Tr("加入下载失败"), I18n.Tr("提示"));
                return;
            }

            for (var i = 0; i < _cards.Count; i++)
            {
                var old = _cards[i];
                if (!wanted.Contains(old.Key))
                    continue;
                _cards[i] = new EhCardItem
                {
                    Gid = old.Gid, Token = old.Token, Title = old.Title,
                    ThumbUrl = old.ThumbUrl, TagText = old.TagText,
                    MetaText = old.MetaText, State = "下载中", Selectable = false,
                    Thumb = old.Thumb,
                };
            }
            // 正停在被入队画廊的详情页时，搜索栏上的「下载」同步转为禁用的状态按钮
            if (_level == "detail" && _detailGallery is { } dg && wanted.Contains($"{dg.Gid}:{dg.Token}"))
                _detailState = "下载中";
            DetailDownloadChanged?.Invoke();
            UpdateSelectInfo();
            InAppDialog.Info(this,
                I18n.Format(I18n.Tr("已加入下载：{galleries} 本画廊 / {files} 张图片"),
                    ("galleries", result.GalleryCount), ("files", result.FileCount)) +
                (result.Skipped > 0
                    ? I18n.Format(I18n.Tr("，跳过 {n} 本"), ("n", result.Skipped))
                    : ""),
                I18n.Tr("提示"));
        }
        finally
        {
            _enqueuing = false;
        }
    }

    // ---------- 站上缩略图 ----------

    /// <summary>后台下载卡片封面，新一轮请求即作废旧加载。</summary>
    private async Task LoadThumbnailsAsync(int generation)
    {
        using var client = Http.CreateClient(TimeSpan.FromSeconds(20));
        foreach (var card in _cards.ToList())
        {
            if (generation != _generation)
                return;
            if (card.Thumb != null || card.ThumbUrl.Length == 0)
                continue;
            try
            {
                var bytes = await EhentaiApi.GetImageBytesAsync(client, card.ThumbUrl);
                if (generation != _generation)
                    return;
                var image = new BitmapImage();
                using (var ms = new MemoryStream(bytes))
                {
                    image.BeginInit();
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    // 卡片宽随窗口浮动，解码宽取固定一档 400（同媒体库作品卡的封面档位）
                    image.DecodePixelWidth = 400;
                    image.StreamSource = ms;
                    image.EndInit();
                }
                image.Freeze();
                card.Thumb = image;
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException
                                          or NotSupportedException or ArgumentException)
            {
                // 单张缩略图失败不影响其它
            }
        }
    }
}
