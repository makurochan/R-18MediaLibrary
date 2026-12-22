using System;
using System.Collections.Generic;
using System.Linq;
using R18MediaLibrary.Core;

namespace R18MediaLibrary.Services;

/// <summary>
/// AS 论坛里已确认下不了的帖子：帖子里没有网盘链接（<see cref="NoLink"/>，多为 Request 求档帖），
/// 或链接全部检测失效（<see cref="Invalid"/>）。作品的「AS · N 帖」只数还能下的帖子——全是这类帖子即按「AS · 无」处理，
/// 自动下载 / 帖子列表的自动扫描也跳过它们，免得每次都把同一批死帖重新抓一遍、测一遍。
/// 标记 30 天后过期：帖子可能被编辑补上新链接，过期后重新扫一次即可。
/// </summary>
public static class AsDeadPosts
{
    public const string NoLink = "nolink";
    public const string Invalid = "invalid";
    private const int TtlDays = 30;

    public static void Mark(string threadPath, string reason)
    {
        if (string.IsNullOrEmpty(threadPath))
            return;
        Db.Execute(
            "INSERT OR REPLACE INTO \"as_dead_posts\" (\"url\", \"reason\", \"time\") VALUES (@u, @r, @t)",
            ("@u", threadPath), ("@r", reason), ("@t", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")));
    }

    /// <summary>撤销标记；给了 reason 则只撤该类（帖子抓到链接只说明它不再是 nolink，是否 invalid 要等检测结果）。</summary>
    public static void Unmark(string threadPath, string? reason = null)
    {
        if (string.IsNullOrEmpty(threadPath))
            return;
        if (reason == null)
            Db.Execute("DELETE FROM \"as_dead_posts\" WHERE \"url\" = @u", ("@u", threadPath));
        else
            Db.Execute("DELETE FROM \"as_dead_posts\" WHERE \"url\" = @u AND \"reason\" = @r",
                ("@u", threadPath), ("@r", reason));
    }

    /// <summary>这批帖子里未过期的标记：帖子地址 → reason。</summary>
    public static Dictionary<string, string> Lookup(IEnumerable<string> threadPaths)
    {
        var result = new Dictionary<string, string>();
        var list = threadPaths.Where(u => !string.IsNullOrEmpty(u)).Distinct().ToList();
        if (list.Count == 0)
            return result;
        var names = new List<string>();
        var args = new List<(string, object?)>();
        for (var i = 0; i < list.Count; i++)
        {
            names.Add($"@u{i}");
            args.Add(($"@u{i}", list[i]));
        }
        args.Add(("@since", DateTime.Now.AddDays(-TtlDays).ToString("yyyy-MM-dd HH:mm:ss")));
        var rows = Db.Select(
            $"SELECT \"url\", \"reason\" FROM \"as_dead_posts\" WHERE \"url\" IN ({string.Join(",", names)}) AND \"time\" >= @since",
            args.ToArray());
        foreach (var row in rows ?? [])
            result[row[0] as string ?? ""] = row[1] as string ?? "";
        return result;
    }

    /// <summary>挑掉已确认下不了的帖子，保持原顺序。</summary>
    public static List<AsSearchResult> Usable(List<AsSearchResult> posts)
    {
        if (posts.Count == 0)
            return posts;
        var dead = Lookup(posts.Select(p => p.Url));
        return dead.Count == 0 ? posts : posts.Where(p => !dead.ContainsKey(p.Url)).ToList();
    }

    /// <summary>
    /// 按一帖的链接检测结果更新标记：帖子里每条链接都检测过且全部失效 → 记 invalid；有一条有效 → 撤销 invalid。
    /// 有链接没测到（中途取消、组合下载只测了必需分卷）则不下结论。
    /// </summary>
    public static void NoteChecks(string threadPath, IReadOnlyCollection<string> urls, IReadOnlyDictionary<string, bool> checks)
    {
        if (urls.Count == 0)
            return;
        if (urls.Any(u => checks.TryGetValue(u, out var ok) && ok))
            Unmark(threadPath, Invalid);
        else if (urls.All(checks.ContainsKey))
            Mark(threadPath, Invalid);
    }
}
