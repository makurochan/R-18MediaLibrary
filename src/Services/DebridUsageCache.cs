using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using R18MediaLibrary.Core;

namespace R18MediaLibrary.Services;

/// <summary>
/// debrid-link 流量用量（downloader/limits）的进程内缓存，桌面下载页与 Web 的 /api/usage 共用。
/// 两端都是 15 秒轮询一次，且每个浏览器各轮各的——不缓存的话开几个页面就是几倍的外部请求。
/// 结果（含失败的 null）缓存 <see cref="MaxAge"/>；换了 API Key 立即作废。同一时刻只有一个请求在途，其余等它的结果。
/// </summary>
public static class DebridUsageCache
{
    private static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(15);
    private static readonly object Lock = new();
    private static JsonElement? _value;
    private static DateTime _at = DateTime.MinValue;
    private static string _key = "";
    private static Task<JsonElement?>? _inflight;

    /// <summary>取用量（JsonElement 已 Clone，可跨线程共享只读）；取不到为 null。</summary>
    public static Task<JsonElement?> GetAsync()
    {
        var key = AppConfig.DebridApiKey ?? "";
        lock (Lock)
        {
            if (key == _key && DateTime.UtcNow - _at < MaxAge)
                return Task.FromResult(_value);
            // FetchAsync 同步走完（还没 await 就抛）时会先清 _inflight 再被这里赋回去，故只认没完成的
            if (_inflight is { IsCompleted: false } && key == _key)
                return _inflight;
            _key = key;
            return _inflight = FetchAsync(key);
        }
    }

    /// <summary>
    /// 各网盘今日用量百分比（downloader/limits 的 hosters：只列出今天用过的网盘）。
    /// 流量（daySize）与链接数（dayCount）哪个先到顶就停，故取两者中较高的。
    /// </summary>
    public static List<(string Host, double Percent)> HostUsage(JsonElement? value)
    {
        var list = new List<(string, double)>();
        if (value is not { ValueKind: JsonValueKind.Object } v ||
            !v.TryGetProperty("hosters", out var hosters) || hosters.ValueKind != JsonValueKind.Array)
            return list;
        foreach (var h in hosters.EnumerateArray())
        {
            var name = DlsiteApi.JStr(h, "name");
            if (name.Length > 0)
                list.Add((name, Math.Max(Percent(h, "daySize"), Percent(h, "dayCount"))));
        }
        return list;

        static double Percent(JsonElement host, string prop) =>
            host.TryGetProperty(prop, out var p) && p.ValueKind == JsonValueKind.Object &&
            p.TryGetProperty("current", out var c) && c.ValueKind == JsonValueKind.Number &&
            p.TryGetProperty("value", out var m) && m.ValueKind == JsonValueKind.Number && m.GetDouble() > 0
                ? c.GetDouble() * 100 / m.GetDouble() : 0;
    }

    private static async Task<JsonElement?> FetchAsync(string key)
    {
        JsonElement? value = null;
        try
        {
            using var client = new DebridLinkClient(key);
            value = await client.DownloadLimitsAsync();
        }
        catch (Exception)
        {
            // 网络错误 / 无 Key：按取不到处理，同样缓存 15 秒，免得每个轮询都再撞一次
        }
        lock (Lock)
        {
            if (key == _key)
            {
                _value = value;
                _at = DateTime.UtcNow;
            }
            _inflight = null;
        }
        return value;
    }
}
