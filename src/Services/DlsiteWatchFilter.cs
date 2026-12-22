using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using R18MediaLibrary.Core;

namespace R18MediaLibrary.Services;

/// <summary>
/// DLsite 监控的筛选条件（dlsite_watch.filter 列，JSON）：新作品各项都满足才自动下载，留空的一项表示不限。
/// 关键词一项里写多个时「命中任意一个」即算；比较不分大小写、按包含匹配。
/// 作品形式与标题取自 DL API（找源前本来就要查），标签要另抓作品页——只有设了标签条件才去抓。
/// </summary>
public sealed class DlsiteWatchFilter
{
    /// <summary>只要这些作品形式（work_type 代码）；空 = 不限。</summary>
    public List<string> Types { get; init; } = [];
    /// <summary>标题须含其中任意一个。</summary>
    public List<string> TitleAny { get; init; } = [];
    /// <summary>标题含其中任意一个就不要。</summary>
    public List<string> TitleNone { get; init; } = [];
    /// <summary>标签（DLsite 作品页上的日文ジャンル）须含其中任意一个。</summary>
    public List<string> GenreAny { get; init; } = [];
    /// <summary>标签含其中任意一个就不要。</summary>
    public List<string> GenreNone { get; init; } = [];

    public static readonly DlsiteWatchFilter Empty = new();

    /// <summary>筛选界面的作品形式选项：<see cref="WorkTypes.Known"/> 之外再补上常见的游戏类代码。</summary>
    public static readonly (string Code, string Name)[] TypeOptions =
    [
        .. WorkTypes.Known,
        ("ADV", "冒险"),
        ("SLN", "模拟"),
        ("STG", "射击"),
        ("PZL", "益智"),
        ("DNV", "电子小说"),
        ("ETC", "其他游戏"),
        ("TOL", "工具"),
    ];

    public bool IsEmpty => Types.Count + TitleAny.Count + TitleNone.Count + GenreAny.Count + GenreNone.Count == 0;

    /// <summary>有标签条件时才需要抓作品页取标签。</summary>
    public bool NeedsGenres => GenreAny.Count + GenreNone.Count > 0;

    public static string TypeName(string code)
    {
        foreach (var (c, name) in TypeOptions)
            if (string.Equals(c, code, StringComparison.OrdinalIgnoreCase))
                return name;
        return code.Length > 0 ? code : "未知";
    }

    /// <summary>
    /// 判定一件作品：通过返回 null，否则返回不要它的原因（记日志用）。
    /// genres 为 null 表示没抓标签（没设标签条件时调用方不抓）。
    /// </summary>
    public string? Reject(string workType, string title, IReadOnlyCollection<string>? genres)
    {
        if (Types.Count > 0 && !Types.Contains(workType, StringComparer.OrdinalIgnoreCase))
            return "作品形式为" + TypeName(workType);
        if (TitleNone.FirstOrDefault(k => Has(title, k)) is { } bad)
            return $"标题含「{bad}」";
        if (TitleAny.Count > 0 && !TitleAny.Any(k => Has(title, k)))
            return "标题不含任一指定关键词";
        if (genres != null)
        {
            if (GenreNone.FirstOrDefault(k => genres.Any(g => Has(g, k))) is { } badTag)
                return $"带有标签「{badTag}」";
            if (GenreAny.Count > 0 && !GenreAny.Any(k => genres.Any(g => Has(g, k))))
                return "没有指定的标签";
        }
        return null;
    }

    private static bool Has(string text, string keyword) => text.Contains(keyword, StringComparison.OrdinalIgnoreCase);

    /// <summary>卡片上的一行摘要；没设任何条件为「不限」。</summary>
    public string Summary()
    {
        if (IsEmpty)
            return "不限";
        var parts = new List<string>();
        if (Types.Count > 0)
            parts.Add(string.Join("/", Types.Select(TypeName)));
        if (TitleAny.Count > 0)
            parts.Add($"标题含「{string.Join("/", TitleAny)}」");
        if (TitleNone.Count > 0)
            parts.Add($"标题不含「{string.Join("/", TitleNone)}」");
        if (GenreAny.Count > 0)
            parts.Add($"标签含「{string.Join("/", GenreAny)}」");
        if (GenreNone.Count > 0)
            parts.Add($"排除标签「{string.Join("/", GenreNone)}」");
        return string.Join(" · ", parts);
    }

    /// <summary>把用户输入的一串关键词拆开：空白、半角/全角逗号、顿号都算分隔。</summary>
    public static List<string> SplitWords(string? text) =>
        Clean((text ?? "").Split([' ', '\t', '\r', '\n', ',', '，', '、', '　'], StringSplitOptions.RemoveEmptyEntries));

    /// <summary>由各项原始值建一份（作品形式为逗号分隔的代码串，其余为关键词串）。</summary>
    public static DlsiteWatchFilter From(string? types, string? titleAny, string? titleNone, string? genreAny, string? genreNone) =>
        Normalize(new DlsiteWatchFilter
        {
            Types = SplitWords(types),
            TitleAny = SplitWords(titleAny),
            TitleNone = SplitWords(titleNone),
            GenreAny = SplitWords(genreAny),
            GenreNone = SplitWords(genreNone),
        });

    public string ToJson() => IsEmpty ? "" : JsonSerializer.Serialize(new Dto
    {
        Types = Types, TitleAny = TitleAny, TitleNone = TitleNone, GenreAny = GenreAny, GenreNone = GenreNone,
    }, JsonOpts);

    /// <summary>读库里 / 网页传来的 JSON；空串或解析不了一律当「不限」。</summary>
    public static DlsiteWatchFilter Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return Empty;
        try
        {
            var dto = JsonSerializer.Deserialize<Dto>(json, JsonOpts);
            return dto == null
                ? Empty
                : Normalize(new DlsiteWatchFilter
                {
                    Types = dto.Types ?? [], TitleAny = dto.TitleAny ?? [], TitleNone = dto.TitleNone ?? [],
                    GenreAny = dto.GenreAny ?? [], GenreNone = dto.GenreNone ?? [],
                });
        }
        catch (JsonException)
        {
            return Empty;
        }
    }

    private static DlsiteWatchFilter Normalize(DlsiteWatchFilter f) => new()
    {
        Types = Clean(f.Types).Select(t => t.ToUpperInvariant()).Distinct().ToList(),
        TitleAny = Clean(f.TitleAny),
        TitleNone = Clean(f.TitleNone),
        GenreAny = Clean(f.GenreAny),
        GenreNone = Clean(f.GenreNone),
    };

    private static List<string> Clean(IEnumerable<string?> words) =>
        words.Select(w => (w ?? "").Trim()).Where(w => w.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(50).ToList();

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private sealed class Dto
    {
        public List<string>? Types { get; set; }
        public List<string>? TitleAny { get; set; }
        public List<string>? TitleNone { get; set; }
        public List<string>? GenreAny { get; set; }
        public List<string>? GenreNone { get; set; }
    }
}
