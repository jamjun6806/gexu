using System.Text.RegularExpressions;

namespace Organizer.Core;

/// <summary>Pure metadata classification and sweep rules. Performs no file I/O or Shell calls.</summary>
public static partial class AutoOrganizeEngine
{
    private const int MaxTokensPerItem = 12;
    private const int MaxHabitEntries = 500;
    private const double MinSuggestionScore = 2.0;
    private const double MinMarginRatio = 1.25;
    private const double MinMarginAbsolute = 0.3;

    private static readonly HashSet<string> AsciiStopwords = new(StringComparer.OrdinalIgnoreCase)
    {
        "new", "copy", "final", "temp", "tmp", "file", "doc", "img", "image",
        "desktop", "shortcut", "v1", "v2", "v3"
    };

    private static readonly HashSet<string> CjkStopwords = new(StringComparer.Ordinal)
    {
        "新建", "副本", "桌面", "快捷", "方式", "文件", "文档", "图片", "测试", "最终", "正式", "版本"
    };

    public sealed record ExtractedFeatures(string? ExtensionFeature, string KindFeature, IReadOnlyList<string> TokenFeatures);

    public sealed class SuggestionIndex
    {
        internal List<Collection> Candidates { get; init; } = [];
        internal Dictionary<Guid, Dictionary<string, int>> CollectionTokenCounts { get; init; } = [];
        internal Dictionary<string, int> TokenCollectionSpread { get; init; } = new(StringComparer.Ordinal);
        internal Dictionary<string, Dictionary<Guid, int>> ExtensionCounts { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        internal Dictionary<string, int> ExtensionTotals { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        internal Dictionary<string, Dictionary<Guid, int>> KindCounts { get; init; } = new(StringComparer.Ordinal);
        internal Dictionary<string, int> KindTotals { get; init; } = new(StringComparer.Ordinal);
        internal Dictionary<string, List<HabitEntry>> HabitsByFeature { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public static ExtractedFeatures ExtractFeatures(DesktopItem item)
    {
        string? extFeature = null;
        if (item.Kind == ItemKind.File)
        {
            var ext = Path.GetExtension(item.Location);
            if (string.IsNullOrWhiteSpace(ext)) ext = Path.GetExtension(item.Name);
            if (!string.IsNullOrWhiteSpace(ext)) extFeature = "ext:" + ext.ToLowerInvariant();
        }

        var kindFeature = "kind:" + item.Kind;
        var baseName = item.Kind == ItemKind.File ? Path.GetFileNameWithoutExtension(item.Name) : item.Name;
        var tokens = new List<string>(MaxTokensPerItem);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void AddToken(string token)
        {
            if (tokens.Count >= MaxTokensPerItem || token.Length < 2) return;
            var key = "tok:" + token;
            if (seen.Add(key)) tokens.Add(key);
        }

        foreach (Match match in AsciiTokenRegex().Matches(baseName))
        {
            var value = match.Value.ToLowerInvariant();
            if (!AsciiStopwords.Contains(value)) AddToken(value);
        }

        foreach (Match match in CjkRunRegex().Matches(baseName))
        {
            var run = match.Value;
            if (run.Length < 2) continue;
            if (run.Length <= 4 && !CjkStopwords.Contains(run)) AddToken(run);
            for (var len = 2; len <= 3 && len <= run.Length; len++)
            {
                for (var i = 0; i <= run.Length - len; i++)
                {
                    var sub = run.Substring(i, len);
                    if (!CjkStopwords.Contains(sub)) AddToken(sub);
                    if (tokens.Count >= MaxTokensPerItem) break;
                }
                if (tokens.Count >= MaxTokensPerItem) break;
            }
        }

        return new(extFeature, kindFeature, tokens);
    }

    public static SuggestionIndex BuildIndex(Workspace workspace, IReadOnlyDictionary<string, DesktopItem> catalog)
    {
        var candidates = workspace.Collections.Where(c => !c.IsInbox).ToList();
        var index = new SuggestionIndex { Candidates = candidates };
        var validIds = candidates.Select(c => c.Id).ToHashSet();

        foreach (var collection in candidates)
        {
            var tokenCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            var seenInCollection = new HashSet<string>(StringComparer.Ordinal);
            index.CollectionTokenCounts[collection.Id] = tokenCounts;

            foreach (var id in collection.ItemIds)
            {
                if (!catalog.TryGetValue(id, out var item) || item.Kind == ItemKind.System) continue;
                var features = ExtractFeatures(item);

                if (features.ExtensionFeature is { } ext)
                {
                    if (!index.ExtensionCounts.TryGetValue(ext, out var extMap))
                        index.ExtensionCounts[ext] = extMap = [];
                    extMap[collection.Id] = extMap.GetValueOrDefault(collection.Id) + 1;
                    index.ExtensionTotals[ext] = index.ExtensionTotals.GetValueOrDefault(ext) + 1;
                }

                if (item.Kind is ItemKind.Folder or ItemKind.Shortcut)
                {
                    if (!index.KindCounts.TryGetValue(features.KindFeature, out var kindMap))
                        index.KindCounts[features.KindFeature] = kindMap = [];
                    kindMap[collection.Id] = kindMap.GetValueOrDefault(collection.Id) + 1;
                    index.KindTotals[features.KindFeature] = index.KindTotals.GetValueOrDefault(features.KindFeature) + 1;
                }

                foreach (var token in features.TokenFeatures)
                {
                    tokenCounts[token] = tokenCounts.GetValueOrDefault(token) + 1;
                    if (seenInCollection.Add(token))
                        index.TokenCollectionSpread[token] = index.TokenCollectionSpread.GetValueOrDefault(token) + 1;
                }
            }
        }

        foreach (var habit in workspace.AutoOrganize.Habits)
        {
            if (habit.Weight <= 0 || !validIds.Contains(habit.CollectionId) || string.IsNullOrWhiteSpace(habit.FeatureKey))
                continue;
            if (!index.HabitsByFeature.TryGetValue(habit.FeatureKey, out var list))
                index.HabitsByFeature[habit.FeatureKey] = list = [];
            list.Add(habit);
        }

        return index;
    }

    public static ClassificationSuggestion? Suggest(DesktopItem item, Workspace workspace, IReadOnlyDictionary<string, DesktopItem> catalog)
        => Suggest(item, BuildIndex(workspace, catalog));

    public static ClassificationSuggestion? Suggest(DesktopItem item, SuggestionIndex index)
    {
        if (item.Kind == ItemKind.System || index.Candidates.Count == 0) return null;
        var features = ExtractFeatures(item);

        var scores = new Dictionary<Guid, double>(index.Candidates.Count);
        var reasons = new Dictionary<Guid, (double Contribution, string Text)>(index.Candidates.Count);

        void AddScore(Guid collectionId, double amount, string reason)
        {
            if (amount <= 0) return;
            scores[collectionId] = scores.GetValueOrDefault(collectionId) + amount;
            if (!reasons.TryGetValue(collectionId, out var current) || amount > current.Contribution)
                reasons[collectionId] = (amount, reason);
        }

        foreach (var candidate in index.Candidates)
        {
            var trimmedName = candidate.Name.Trim();
            if (trimmedName.Length >= 2 && item.Name.Contains(trimmedName, StringComparison.OrdinalIgnoreCase))
                AddScore(candidate.Id, 4.5, $"与分类名「{candidate.Name}」匹配");

            if (index.CollectionTokenCounts.TryGetValue(candidate.Id, out var tokenCounts))
            {
                foreach (var token in features.TokenFeatures)
                {
                    if (!tokenCounts.ContainsKey(token)) continue;
                    var spread = Math.Max(1, index.TokenCollectionSpread.GetValueOrDefault(token, 1));
                    AddScore(candidate.Id, 3.5 / spread, $"匹配关键词「{token[4..]}」");
                }
            }
        }

        if (features.ExtensionFeature is { } ext && index.ExtensionCounts.TryGetValue(ext, out var extMap)
            && index.ExtensionTotals.TryGetValue(ext, out var extTotal) && extTotal > 0)
        {
            var displayExt = ext[4..];
            foreach (var (cid, count) in extMap)
            {
                var purity = (double)count / extTotal;
                AddScore(cid, 2.5 * purity, $"按已有分类习惯：{displayExt}");
            }
        }

        if (item.Kind is ItemKind.Folder or ItemKind.Shortcut
            && index.KindCounts.TryGetValue(features.KindFeature, out var kindMap)
            && index.KindTotals.TryGetValue(features.KindFeature, out var kindTotal) && kindTotal > 0)
        {
            var reason = item.Kind == ItemKind.Shortcut ? "快捷方式常用分类" : "文件夹常用分类";
            foreach (var (cid, count) in kindMap)
            {
                var purity = (double)count / kindTotal;
                if (purity > 0.5) AddScore(cid, 1.2 * purity, reason);
            }
        }

        void ApplyHabits(string featureKey, double multiplier, string reason)
        {
            if (!index.HabitsByFeature.TryGetValue(featureKey, out var list)) return;
            foreach (var habit in list)
                AddScore(habit.CollectionId, Math.Min(habit.Weight, 8.0) * multiplier, reason);
        }

        foreach (var token in features.TokenFeatures)
            ApplyHabits(token, 1.4, $"记住你的习惯：关键词「{token[4..]}」");
        if (features.ExtensionFeature is { } habitExt)
            ApplyHabits(habitExt, 1.0, $"记住你的习惯：{habitExt[4..]}");
        ApplyHabits(features.KindFeature, 0.45, item.Kind == ItemKind.Shortcut ? "记住你的习惯：快捷方式" : item.Kind == ItemKind.Folder ? "记住你的习惯：文件夹" : "记住你的习惯：文件类型");

        Collection? best = null;
        var bestScore = 0.0;
        var secondScore = 0.0;

        foreach (var candidate in index.Candidates)
        {
            var score = scores.GetValueOrDefault(candidate.Id);
            if (score > bestScore)
            {
                secondScore = bestScore;
                bestScore = score;
                best = candidate;
            }
            else if (score > secondScore)
            {
                secondScore = score;
            }
        }

        if (best is null || bestScore < MinSuggestionScore) return null;
        if (index.Candidates.Count > 1 && bestScore < secondScore * MinMarginRatio + MinMarginAbsolute) return null;

        var reasonText = reasons.TryGetValue(best.Id, out var bestReason) ? bestReason.Text : $"与分类「{best.Name}」相近";
        return new ClassificationSuggestion(best.Id, best.Name, reasonText, bestScore);
    }

    public static void RecordFeedback(
        Workspace workspace,
        DesktopItem item,
        Guid chosenCollectionId,
        Guid? rejectedSuggestionId = null,
        DateTimeOffset? nowUtc = null)
    {
        if (item.Kind == ItemKind.System) return;
        var target = workspace.Collections.FirstOrDefault(c => c.Id == chosenCollectionId);
        if (target is null || target.IsInbox) return;

        var timestamp = nowUtc ?? DateTimeOffset.UtcNow;
        var habits = workspace.AutoOrganize.Habits;
        var validTargets = workspace.Collections.Where(c => !c.IsInbox).Select(c => c.Id).ToHashSet();
        habits.RemoveAll(h => !validTargets.Contains(h.CollectionId) || h.Weight <= 0.1);

        var features = ExtractFeatures(item);

        void Adjust(string featureKey, Guid collectionId, double delta)
        {
            var existing = habits.FirstOrDefault(h => h.CollectionId == collectionId && string.Equals(h.FeatureKey, featureKey, StringComparison.OrdinalIgnoreCase));
            if (existing is null)
            {
                if (delta <= 0) return;
                habits.Add(new HabitEntry
                {
                    FeatureKey = featureKey,
                    CollectionId = collectionId,
                    Weight = Math.Min(12.0, delta),
                    UpdatedUtc = timestamp
                });
                return;
            }
            var updated = Math.Min(12.0, existing.Weight + delta);
            if (updated <= 0.1) habits.Remove(existing);
            else { existing.Weight = updated; existing.UpdatedUtc = timestamp; }
        }

        if (features.ExtensionFeature is { } ext) Adjust(ext, chosenCollectionId, 1.5);
        Adjust(features.KindFeature, chosenCollectionId, 0.5);
        foreach (var token in features.TokenFeatures.Take(6))
            Adjust(token, chosenCollectionId, 1.2);

        if (rejectedSuggestionId is { } rejected && rejected != chosenCollectionId && validTargets.Contains(rejected))
        {
            if (features.ExtensionFeature is { } rejExt) Adjust(rejExt, rejected, -1.0);
            Adjust(features.KindFeature, rejected, -1.0);
            foreach (var token in features.TokenFeatures.Take(6))
                Adjust(token, rejected, -1.0);
        }

        if (habits.Count > MaxHabitEntries)
        {
            var keep = habits
                .OrderByDescending(h => h.Weight)
                .ThenByDescending(h => h.UpdatedUtc)
                .Take(MaxHabitEntries)
                .ToList();
            habits.Clear();
            habits.AddRange(keep);
        }
    }

    public static IReadOnlyList<DesktopItem> SelectSweepCandidates(
        Workspace workspace,
        IEnumerable<DesktopItem> currentItems,
        Func<string, DateTimeOffset?> getLastActivityUtc,
        DateTimeOffset nowUtc,
        bool manual)
    {
        var owned = workspace.Collections.SelectMany(c => c.ItemIds).ToHashSet(StringComparer.Ordinal);
        var ignored = workspace.AutoOrganize.IgnoredItemIds.ToHashSet(StringComparer.Ordinal);
        var grace = !manual && workspace.AutoOrganize.RecentFileGraceMinutes > 0
            ? TimeSpan.FromMinutes(workspace.AutoOrganize.RecentFileGraceMinutes)
            : (TimeSpan?)null;
        var cutoff = grace is { } g ? nowUtc - g : (DateTimeOffset?)null;

        var result = new List<DesktopItem>();
        foreach (var item in currentItems)
        {
            if (item.Kind == ItemKind.System) continue;
            if (owned.Contains(item.Id)) continue;
            if (ignored.Contains(item.Id)) continue;
            if (cutoff is { } threshold)
            {
                var activity = getLastActivityUtc(item.Location);
                if (activity is null || activity.Value > threshold) continue;
            }
            result.Add(item);
        }

        return result.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ThenBy(i => i.Id, StringComparer.Ordinal).ToList();
    }

    public static bool ShouldAutoSweep(Workspace workspace, int eligibleCandidateCount, DateTimeOffset nowUtc)
    {
        if (eligibleCandidateCount <= 0) return false;
        if (!workspace.AutoOrganize.Enabled) return false;
        if (!workspace.Collections.Any(c => c.IsInbox)) return false;

        var settings = workspace.AutoOrganize;
        var intervalDue = settings.IntervalHours > 0
            && (settings.LastSweepUtc is null || nowUtc - settings.LastSweepUtc.Value >= TimeSpan.FromHours(settings.IntervalHours));
        var thresholdDue = settings.CountThreshold > 0 && eligibleCandidateCount >= settings.CountThreshold;
        return intervalDue || thresholdDue;
    }

    [GeneratedRegex("[A-Za-z][A-Za-z0-9]{1,23}")]
    private static partial Regex AsciiTokenRegex();

    [GeneratedRegex("[\u4E00-\u9FFF]+")]
    private static partial Regex CjkRunRegex();
}
