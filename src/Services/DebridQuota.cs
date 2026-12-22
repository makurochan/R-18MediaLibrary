using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using R18MediaLibrary.Core;

namespace R18MediaLibrary.Services;

/// <summary>
/// debrid-link 每日额度用尽后的自动暂停。解析时撞到额度错误（<see cref="IsLimitError"/>）就登记「这个网盘 / 整个账户
/// 停到几点」，停着的分卷<b>仍是等待状态（'0'）</b>，只是领取时被跳过（DownloadEngine.ClaimNext），所以：
/// 新入队的同网盘分卷自动一起停、不会再各撞一次 debrid-link；到重置时间下一次领取就自然继续；
/// 也不会像以前记成失败（'2'）那样被「清除无效链接」连同已下好的分卷一起删掉。
/// 重置时间存在 conf 的 debrid_quota 段，重启后照样等；换了 API Key、或用户自己点「开始下载 / 继续 / 重新解析」
/// （DownloadEngine.StartByUser）即作废重试——额度确实还没恢复的话，下一次解析会重新登记。
/// </summary>
public static class DebridQuota
{
    /// <summary>整个账户（所有论坛源）停下时用的键。</summary>
    private const string AccountKey = "*";

    /// <summary>每日流量 / 链接数用尽，以及请求过于频繁（官方说明：约 1 小时后再试）。Host 结尾的只针对单个网盘。</summary>
    internal static readonly string[] LimitErrors = ["maxData", "maxDataHost", "maxLink", "maxLinkHost", "floodDetected"];

    public static bool IsLimitError(string? error) => error != null && LimitErrors.Contains(error);

    /// <summary>问不到重置时间时先停这么久。</summary>
    private static readonly TimeSpan UnknownReset = TimeSpan.FromHours(1);

    /// <summary>到点后再多等一会儿，免得两边时钟差几秒又撞一次。</summary>
    private static readonly TimeSpan ResetMargin = TimeSpan.FromMinutes(1);

    private static readonly object Lock = new();
    // 只让一个线程去问重置时间：多个下载线程会同时撞上额度
    private static readonly object RegisterLock = new();
    private static Dictionary<string, DateTime>? _until;   // 网盘 / "*" → 停到何时（UTC），懒加载自 conf
    private static string _apiKey = "";                     // _until 是哪个 API Key 的额度

    private static string Fingerprint(string apiKey) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(apiKey)))[..16];

    /// <summary>当前 Key 的暂停表（调用方须持有 <see cref="Lock"/>）。换了 Key，旧账户的额度状态作废。</summary>
    private static Dictionary<string, DateTime> Current()
    {
        var apiKey = AppConfig.DebridApiKey;
        if (_until != null && apiKey == _apiKey)
            return _until;
        var map = new Dictionary<string, DateTime>();
        if (AppConfig.Read("debrid_quota", "key") == Fingerprint(apiKey))
            try
            {
                foreach (var kv in JsonSerializer.Deserialize<Dictionary<string, string>>(
                             AppConfig.Read("debrid_quota", "until", "") is { Length: > 0 } json ? json : "{}") ?? [])
                    if (DateTime.TryParse(kv.Value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t))
                        map[kv.Key] = t.ToUniversalTime();
            }
            catch (JsonException) { }   // 内容坏了就当没停过，撞到额度会重新登记
        _apiKey = apiKey;
        return _until = map;
    }

    private static void Save(Dictionary<string, DateTime> map)
    {
        AppConfig.Write("debrid_quota", "key", Fingerprint(_apiKey));
        AppConfig.Write("debrid_quota", "until", JsonSerializer.Serialize(
            map.ToDictionary(kv => kv.Key, kv => kv.Value.ToString("o", CultureInfo.InvariantCulture))));
    }

    /// <summary>同一网盘的不同域名归成一个（额度按网盘算，不按域名算）。地址不合法返回空串。</summary>
    private static string HostKey(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return "";
        var host = uri.Host.ToLowerInvariant();
        if (host.StartsWith("www."))
            host = host[4..];
        if (host == "rg.to" || host.EndsWith(".rg.to") || host.Contains("rapidgator."))
            return "rapidgator.net";
        return host.Contains("katfile.") ? "katfile.com" : host;
    }

    /// <summary>解析时撞到额度错误：登记停到重置时间。返回 false = 登记不了（地址不合法），调用方按普通失败处理。</summary>
    internal static bool Register(string url, string error)
    {
        var key = error.EndsWith("Host", StringComparison.Ordinal) ? HostKey(url) : AccountKey;
        if (key.Length == 0)
            return false;
        lock (RegisterLock)
        {
            lock (Lock)
                if (Current().TryGetValue(key, out var existing) && existing > DateTime.UtcNow)
                    return true;   // 别的线程刚登记过
            // floodDetected 与每日重置无关，固定等一小时
            var seconds = error == "floodDetected" ? 0 : FetchResetSeconds();
            var wait = seconds > 0 ? TimeSpan.FromSeconds(Math.Min(seconds, 86400)) + ResetMargin : UnknownReset;
            var until = DateTime.UtcNow + wait;
            lock (Lock)
            {
                var map = Current();
                map[key] = until;
                Save(map);
            }
            Logger.Warning($"debrid-link {(key == AccountKey ? "账户" : key)} 额度用尽（{error}），自动暂停" +
                           $"（含新入队的），{until.ToLocalTime():yyyy-MM-dd HH:mm} 后自动继续");
            return true;
        }
    }

    /// <summary>距离每日额度重置的秒数（downloader/limits 的 nextResetSeconds.value）；问不到返回 0。</summary>
    private static double FetchResetSeconds()
    {
        try
        {
            using var client = new DebridLinkClient();
            if (client.DownloadLimitsAsync().GetAwaiter().GetResult() is { ValueKind: JsonValueKind.Object } v &&
                v.TryGetProperty("nextResetSeconds", out var reset) && reset.ValueKind == JsonValueKind.Object &&
                reset.TryGetProperty("value", out var rv) && rv.ValueKind == JsonValueKind.Number)
                return rv.GetDouble();
        }
        catch (Exception e)
        {
            Logger.Error(e, "查询流量重置时间");
        }
        return 0;
    }

    /// <summary>清掉已到重置时间的登记（领取任务前调用），返回眼下是否还有停着的网盘 / 账户。</summary>
    internal static bool Sweep()
    {
        lock (Lock)
        {
            var map = Current();
            var due = map.Where(kv => kv.Value <= DateTime.UtcNow).Select(kv => kv.Key).ToList();
            foreach (var key in due)
            {
                map.Remove(key);
                Logger.Info($"debrid-link {(key == AccountKey ? "账户" : key)} 额度已到重置时间，自动继续下载");
            }
            if (due.Count > 0)
                Save(map);
            return map.Count > 0;
        }
    }

    /// <summary>全部作废，让等着的分卷立刻再试（用户主动开始 / 继续 / 重新解析时）。</summary>
    internal static void Clear()
    {
        lock (Lock)
        {
            var map = Current();
            if (map.Count == 0)
                return;
            map.Clear();
            Save(map);
        }
    }

    /// <summary>这条链接因额度用尽要停到什么时候（UTC）；没停返回 null。不联网，可每秒调用。</summary>
    internal static DateTime? PausedUntil(string url)
    {
        lock (Lock)
        {
            var map = Current();
            if (map.Count == 0)
                return null;
            var now = DateTime.UtcNow;
            DateTime? until = map.TryGetValue(AccountKey, out var a) && a > now ? a : null;
            if (map.TryGetValue(HostKey(url), out var h) && h > now && (until is null || h > until))
                until = h;
            return until;
        }
    }

    /// <summary>眼下额度用尽的：整个账户、以及各网盘（两端用量详情弹窗用）。</summary>
    public static (bool Account, List<string> Hosts) Exhausted()
    {
        lock (Lock)
        {
            var now = DateTime.UtcNow;
            var keys = Current().Where(kv => kv.Value > now).Select(kv => kv.Key).ToList();
            return (keys.Contains(AccountKey), keys.Where(k => k != AccountKey).ToList());
        }
    }
}

/// <summary>
/// 论坛源的等待分卷在等什么：网盘免费下载的间隔（<see cref="FreeHostDownloader"/>），
/// 或 debrid-link 额度重置（<see cref="DebridQuota"/>）。两端下载列表据此把「等待下载」写成具体的时间，免得以为卡住了。
/// </summary>
/// <param name="Until">本地时间。</param>
/// <param name="Quota">true = 等额度重置，false = 等免费间隔。</param>
public readonly record struct DownloadWait(DateTime Until, bool Quota)
{
    /// <summary>单条链接在等什么；现在就能领返回 null。</summary>
    public static DownloadWait? For(string url)
    {
        // 走免费下载时不经 debrid-link，它的额度不相干
        if (FreeHostDownloader.ActiveCached)
            return FreeHostDownloader.WaitingUntil(url) is { } free ? new DownloadWait(free, false) : null;
        return DebridQuota.PausedUntil(url) is { } until ? new DownloadWait(until.ToLocalTime(), true) : null;
    }

    /// <summary>一批等待中的链接是不是全都在等：是则返回最早轮到的那个，有任何一条现在就能领、或一条都没有时返回 null。</summary>
    public static DownloadWait? ForAll(IEnumerable<string> urls)
    {
        DownloadWait? earliest = null;
        foreach (var url in urls)
        {
            if (For(url) is not { } wait)
                return null;
            if (earliest is null || wait.Until < earliest.Value.Until)
                earliest = wait;
        }
        return earliest;
    }

    /// <summary>未翻译的文案模板（I18n 键）。</summary>
    public string Template => Quota ? "流量重置 {time}" : "免费间隔 {time}";

    /// <summary>不是今天的带上日期：额度多半要等到明天。</summary>
    public string TimeText => Until.ToString(Until.Date == DateTime.Now.Date ? "HH:mm" : "MM-dd HH:mm",
        CultureInfo.InvariantCulture);

    /// <summary>zh_CN 文案（Web 端用）。</summary>
    public string Text => Template.Replace("{time}", TimeText);
}
