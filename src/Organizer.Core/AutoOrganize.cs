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
    private const double HighConfidenceScore = 3.8;
    private const double HighConfidenceMarginRatio = 1.8;
    private const double HighConfidenceMarginAbsolute = 1.2;
    private const double StrictHighConfidenceScore = 6.0;
    private const string UserProfileHint = "shell:UserProfile";

    internal enum CategoryRole { None, System, Development, Software, Document }

    public sealed record SmartPartitionMove(DesktopItem Item, Guid? TargetCollectionId, ClassificationSuggestion? Suggestion, bool AutoAssigned);

    private static readonly HashSet<string> AsciiStopwords = new(StringComparer.OrdinalIgnoreCase)
    {
        "new", "copy", "final", "temp", "tmp", "file", "doc", "img", "image",
        "desktop", "shortcut", "v1", "v2", "v3",
        "chrome", "proxy", "exe", "app", "application", "applications", "program", "programs",
        "files", "appdata", "local", "roaming", "launcher", "launch", "cmd", "bat", "profile", "default", "directory"
    };

    private static readonly HashSet<string> CjkStopwords = new(StringComparer.Ordinal)
    {
        "新建", "副本", "桌面", "快捷", "方式", "文件", "文档", "图片", "测试", "最终", "正式", "版本"
    };

    private static readonly HashSet<string> AppExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msi", ".msix", ".appinstaller", ".bat", ".cmd"
    };

    private static readonly HashSet<string> ArchiveExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".rar", ".7z", ".tar", ".gz", ".bz2", ".xz"
    };

    private static readonly HashSet<string> CodeExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".py", ".ts", ".tsx", ".js", ".jsx", ".mjs", ".cjs", ".vue", ".svelte",
        ".go", ".rs", ".zig", ".c", ".cpp", ".h", ".hpp", ".java", ".kt", ".swift",
        ".rb", ".php", ".sql", ".ps1", ".sh", ".sln", ".slnx", ".csproj"
    };

    private static readonly HashSet<string> DocumentExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".doc", ".docx", ".ppt", ".pptx", ".xls", ".xlsx", ".csv", ".txt",
        ".rtf", ".odt", ".ods", ".odp", ".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp", ".svg"
    };

    private static readonly string[] SystemAppAsciiTerms =
    [
        "control panel", "task manager", "device manager", "windows terminal",
        "powershell", "regedit", "intel", "nvidia", "amd", "realtek", "driver", "drivers",
        "system monitor", "microsoft store", "settings"
    ];

    private static readonly string[] SystemAppCjkTerms =
    [
        "电脑管家", "应用商店", "控制面板", "任务管理器", "设备管理器", "驱动程序", "驱动管理",
        "系统设置", "远程控制", "硬件检测", "我的电脑", "此电脑", "回收站"
    ];

    private static readonly string[] DevAppAsciiTerms =
    [
        "antigravity", "cursor", "visual studio code", "vscode", "visual studio",
        "zcode", "codebuddy", "t3 code", "t3code", "orca", "windsurf", "trae",
        "claude", "codex", "grok bot", "grokbot", "cc switch", "cc-switch",
        "docker", "github", "gitlab", "git bash", "git", "postman", "apifox",
        "jetbrains", "pycharm", "intellij", "webstorm", "rider", "goland", "clion",
        "dbeaver", "navicat", "xshell", "termius", "mobaxterm", "putty",
        "node.js", "nodejs", "python", "android studio", "xcode",
        "coding agent", "coding agents", "agentic", "code editor", "ide",
        "developer tools", "devtools", "chatgpt", "copilot", "ollama", "lm studio",
        "warp", "neovim", "sublime text", "notepad++", "fiddler", "wireshark", "proxyman"
    ];

    private static readonly string[] DevAppCjkTerms =
    [
        "微信开发者工具", "开发者工具", "开发工具", "编程", "代码编辑器", "数据库工具", "接口调试"
    ];

    private static readonly string[] SoftwareAppAsciiTerms =
    [
        "google chrome", "chrome", "microsoft edge", "msedge", "firefox", "brave", "opera", "arc",
        "qq", "wechat", "weixin", "wecom", "wxwork", "feishu", "lark", "dingtalk", "slack", "telegram", "discord",
        "wps", "libreoffice", "notion", "obsidian", "typora", "xmind",
        "snipaste", "sharex", "bandicam", "obs studio", "obs", "potplayer", "vlc",
        "todesk", "sunlogin", "teamviewer", "anydesk", "uu", "gameviewer",
        "canva", "figma", "comets canvas", "capcut", "7-zip", "winrar", "bandizip", "everything",
        "baidu", "alipan", "onedrive", "dropbox", "steam", "epic", "spotify", "music", "cloudmusic",
        "office", "mumu"
    ];

    private static readonly string[] SoftwareAppCjkTerms =
    [
        "微信", "企业微信", "飞书", "钉钉", "腾讯会议", "腾讯文档", "腾讯微云", "腾讯电脑",
        "百度网盘", "阿里云盘", "夸克网盘", "浏览器", "豆包", "元宝", "剪映",
        "向日葵", "远程", "截图", "录屏", "输入法", "音乐", "播放器", "云盘", "网盘",
        "雷电", "网易"
    ];

    public sealed record ExtractedFeatures(
        string? ExtensionFeature,
        string KindFeature,
        IReadOnlyList<string> TokenFeatures,
        string? StemFeature = null,
        string HintText = "");

    public sealed class SuggestionIndex
    {
        internal List<Collection> Candidates { get; init; } = [];
        internal Dictionary<Guid, CategoryRole> CollectionRoles { get; init; } = [];
        internal Dictionary<CategoryRole, int> RoleCounts { get; init; } = [];
        internal Dictionary<Guid, Dictionary<string, int>> CollectionTokenCounts { get; init; } = [];
        internal Dictionary<string, int> TokenCollectionSpread { get; init; } = new(StringComparer.Ordinal);
        internal Dictionary<string, Dictionary<Guid, int>> ExtensionCounts { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        internal Dictionary<string, int> ExtensionTotals { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        internal Dictionary<string, Dictionary<Guid, int>> KindCounts { get; init; } = new(StringComparer.Ordinal);
        internal Dictionary<string, int> KindTotals { get; init; } = new(StringComparer.Ordinal);
        internal Dictionary<string, List<HabitEntry>> HabitsByFeature { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public static bool IsIgnoredSystemOrTempFile(DesktopItem item)
    {
        if (item.Kind == ItemKind.System) return false;
        var displayName = item.Name.Trim();
        var leafName = Path.GetFileName(item.Location).Trim();
        return IsTempOrMetaName(displayName) || IsTempOrMetaName(leafName);
    }

    private static bool IsTempOrMetaName(string name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        return name.StartsWith("~$", StringComparison.Ordinal)
            || string.Equals(name, "desktop.ini", StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, ".DS_Store", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsUserProfileItem(DesktopItem item)
        => string.Equals(item.TargetHint, UserProfileHint, StringComparison.Ordinal);

    private static string? NormalizeStem(string baseName)
    {
        var value = baseName.Trim();
        if (value.Length == 0) return null;
        value = ShortcutSuffixRegex().Replace(value, "");
        value = VersionSuffixRegex().Replace(value, "");
        value = WhitespaceRegex().Replace(value, " ").Trim().ToLowerInvariant();
        if (value.Length < 2) return null;
        if (value.Length > 40) value = value[..40].Trim();
        return value.Length < 2 ? null : "stem:" + value;
    }

    public static ExtractedFeatures ExtractFeatures(DesktopItem item)
    {
        string? extFeature = null;
        if (item.Kind == ItemKind.File)
        {
            var ext = GetEffectiveExtension(item);
            if (!string.IsNullOrWhiteSpace(ext)) extFeature = "ext:" + ext.ToLowerInvariant();
        }

        var kindFeature = "kind:" + item.Kind;
        var baseName = item.Kind == ItemKind.File ? Path.GetFileNameWithoutExtension(item.Name) : item.Name;
        var stemFeature = item.Kind == ItemKind.System ? null : NormalizeStem(baseName);
        var hintText = string.IsNullOrWhiteSpace(item.TargetHint) || IsUserProfileItem(item) ? "" : item.TargetHint.Trim();

        var tokens = new List<string>(MaxTokensPerItem);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void AddToken(string token)
        {
            if (tokens.Count >= MaxTokensPerItem || token.Length < 2) return;
            var key = "tok:" + token;
            if (seen.Add(key)) tokens.Add(key);
        }

        void CollectFrom(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            foreach (Match match in AsciiTokenRegex().Matches(text))
            {
                var value = match.Value.ToLowerInvariant();
                if (!AsciiStopwords.Contains(value)) AddToken(value);
                if (tokens.Count >= MaxTokensPerItem) return;
            }

            foreach (Match match in CjkRunRegex().Matches(text))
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
                        if (tokens.Count >= MaxTokensPerItem) return;
                    }
                }
            }
        }

        CollectFrom(baseName);
        if (tokens.Count < MaxTokensPerItem && hintText.Length > 0) CollectFrom(hintText);

        return new(extFeature, kindFeature, tokens, stemFeature, hintText);
    }

    private static string GetEffectiveExtension(DesktopItem item)
    {
        var ext = Path.GetExtension(item.Location);
        if (string.IsNullOrWhiteSpace(ext)) ext = Path.GetExtension(item.Name);
        return ext;
    }

    private static bool IsAppLike(DesktopItem item)
    {
        if (item.Kind == ItemKind.Shortcut) return true;
        if (item.Kind != ItemKind.File) return false;
        return AppExtensions.Contains(GetEffectiveExtension(item));
    }

    private static CategoryRole ClassifyCollectionRole(Collection collection, IReadOnlyDictionary<string, DesktopItem> catalog)
    {
        var name = collection.Name.Trim();
        var hasDevWord = ContainsAnyCjk(name, ["开发", "编程", "代码", "研发", "工程"])
            || ContainsAnyAsciiWord(name, ["dev", "development", "code", "coding", "ide"]);
        var hasSystemWord = ContainsAnyCjk(name, ["系统"]) && !ContainsAnyCjk(name, ["开发", "方案", "文档", "项目", "架构"]);
        var isSystemExact = name.Equals("系统", StringComparison.Ordinal)
            || name.Equals("系统工具", StringComparison.Ordinal)
            || name.Equals("系统应用", StringComparison.Ordinal)
            || name.Equals("system", StringComparison.OrdinalIgnoreCase);

        if (isSystemExact || (hasSystemWord && !hasDevWord)) return CategoryRole.System;
        if (hasDevWord) return CategoryRole.Development;

        var hasSoftwareWord = ContainsAnyCjk(name, ["软件", "应用", "程序"])
            || ContainsAnyAsciiWord(name, ["app", "apps", "software"]);
        if (hasSoftwareWord) return CategoryRole.Software;

        var hasDocWord = ContainsAnyCjk(name, ["文件", "文档", "资料", "方案", "材料"])
            || ContainsAnyAsciiWord(name, ["file", "files", "doc", "docs", "document", "documents"]);
        if (hasDocWord) return CategoryRole.Document;

        // Only infer System role from contained items when the category name carries no explicit semantic role.
        if (collection.ItemIds.Any(id => catalog.TryGetValue(id, out var item) && item.Kind == ItemKind.System))
            return CategoryRole.System;

        return CategoryRole.None;
    }

    private static bool ContainsAnyCjk(string text, IReadOnlyList<string> terms)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        foreach (var term in terms)
        {
            if (text.Contains(term, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static bool ContainsAnyAsciiWord(string text, IReadOnlyList<string> terms)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        foreach (var term in terms)
        {
            var idx = text.IndexOf(term, StringComparison.OrdinalIgnoreCase);
            while (idx >= 0)
            {
                var leftOk = idx == 0 || !char.IsAsciiLetterOrDigit(text[idx - 1]);
                var end = idx + term.Length;
                var rightOk = end >= text.Length || !char.IsAsciiLetterOrDigit(text[end]);
                if (leftOk && rightOk) return true;
                idx = text.IndexOf(term, idx + 1, StringComparison.OrdinalIgnoreCase);
            }
        }
        return false;
    }

    public static SuggestionIndex BuildIndex(Workspace workspace, IReadOnlyDictionary<string, DesktopItem> catalog)
    {
        var candidates = workspace.Collections.Where(c => !c.IsInbox).ToList();
        var roles = new Dictionary<Guid, CategoryRole>(candidates.Count);
        var roleCounts = new Dictionary<CategoryRole, int>();
        var index = new SuggestionIndex { Candidates = candidates, CollectionRoles = roles, RoleCounts = roleCounts };
        var validIds = candidates.Select(c => c.Id).ToHashSet();

        foreach (var collection in candidates)
        {
            var role = ClassifyCollectionRole(collection, catalog);
            roles[collection.Id] = role;
            if (role != CategoryRole.None)
                roleCounts[role] = roleCounts.GetValueOrDefault(role) + 1;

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
        if (index.Candidates.Count == 0 || IsIgnoredSystemOrTempFile(item)) return null;

        // Windows system icons and the user profile folder belong strictly to a System category.
        if (item.Kind == ItemKind.System || IsUserProfileItem(item))
        {
            var systemTargets = index.Candidates
                .Where(c => index.CollectionRoles.GetValueOrDefault(c.Id) == CategoryRole.System)
                .ToArray();
            if (systemTargets.Length == 1)
                return new ClassificationSuggestion(systemTargets[0].Id, systemTargets[0].Name, "系统桌面项目", 9.0, IsHighConfidence: true);
            return null;
        }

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

        void AddRoleScore(CategoryRole role, double amount, string reason)
        {
            var count = index.RoleCounts.GetValueOrDefault(role);
            if (count == 0) return;
            var perCollection = count == 1 ? amount : amount * 0.35;
            foreach (var candidate in index.Candidates)
            {
                if (index.CollectionRoles.GetValueOrDefault(candidate.Id) == role)
                    AddScore(candidate.Id, perCollection, reason);
            }
        }

        var matchText = features.HintText.Length > 0 ? item.Name + " " + features.HintText : item.Name;
        var isApp = IsAppLike(item);
        var isCodeFile = item.Kind == ItemKind.File && CodeExtensions.Contains(GetEffectiveExtension(item));
        var isDocFile = item.Kind == ItemKind.File && DocumentExtensions.Contains(GetEffectiveExtension(item));
        var isArchive = item.Kind == ItemKind.File && ArchiveExtensions.Contains(GetEffectiveExtension(item));

        if (isApp)
        {
            var isChromeProxyWebApp = features.HintText.Contains("chrome_proxy.exe", StringComparison.OrdinalIgnoreCase);
            var hitDev = ContainsAnyAsciiWord(matchText, DevAppAsciiTerms) || ContainsAnyCjk(matchText, DevAppCjkTerms);
            var hitSystem = ContainsAnyAsciiWord(matchText, SystemAppAsciiTerms) || ContainsAnyCjk(matchText, SystemAppCjkTerms);
            var hitSoftware = !hitDev && !hitSystem && !isChromeProxyWebApp
                && (ContainsAnyAsciiWord(matchText, SoftwareAppAsciiTerms) || ContainsAnyCjk(matchText, SoftwareAppCjkTerms));

            if (hitDev) AddRoleScore(CategoryRole.Development, 6.5, "开发工具与编程软件");
            if (hitSystem) AddRoleScore(CategoryRole.System, 6.5, "系统与硬件管理工具");
            if (hitSoftware) AddRoleScore(CategoryRole.Software, 6.0, "常用桌面软件");
        }
        else if (isCodeFile)
        {
            AddRoleScore(CategoryRole.Development, 6.0, "代码与脚本文件");
        }
        else if (isDocFile)
        {
            var docCount = index.RoleCounts.GetValueOrDefault(CategoryRole.Document);
            if (docCount == 1) AddRoleScore(CategoryRole.Document, 4.2, "文档与常用文件");
            else if (docCount > 1) AddRoleScore(CategoryRole.Document, 1.4, "文档与常用文件");
        }

        foreach (var candidate in index.Candidates)
        {
            var role = index.CollectionRoles.GetValueOrDefault(candidate.Id);
            var trimmedName = candidate.Name.Trim();
            if (trimmedName.Length >= 2)
            {
                var isPureAscii = trimmedName.All(ch => ch < 128);
                var nameMatched = isPureAscii
                    ? ContainsAnyAsciiWord(item.Name, [trimmedName])
                    : item.Name.Contains(trimmedName, StringComparison.OrdinalIgnoreCase);
                if (nameMatched)
                    AddScore(candidate.Id, 4.5, $"与分类名「{candidate.Name}」匹配");
            }

            if (index.CollectionTokenCounts.TryGetValue(candidate.Id, out var tokenCounts))
            {
                // Avoid letting overlapping CJK n-grams from an app name overwhelm a clear document classification.
                var crossRoleFactor = isDocFile && role is CategoryRole.Software or CategoryRole.Development or CategoryRole.System ? 0.15
                    : isApp && role == CategoryRole.Document ? 0.25 : 1.0;
                var tokenBudget = 5.5 * crossRoleFactor;
                var tokenAccumulated = 0.0;
                foreach (var token in features.TokenFeatures)
                {
                    if (!tokenCounts.ContainsKey(token) || tokenAccumulated >= tokenBudget) continue;
                    var spread = Math.Max(1, index.TokenCollectionSpread.GetValueOrDefault(token, 1));
                    var contribution = Math.Min(3.5 / spread * crossRoleFactor, tokenBudget - tokenAccumulated);
                    tokenAccumulated += contribution;
                    AddScore(candidate.Id, contribution, $"匹配关键词「{token[4..]}」");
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

        if (features.StemFeature is { } stem)
            ApplyHabits(stem, 1.5, "记住你的习惯：同类项目");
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

        var requiresStrict = item.Kind == ItemKind.Folder || isArchive;
        var minHigh = requiresStrict ? StrictHighConfidenceScore : HighConfidenceScore;
        var isHighConfidence = bestScore >= minHigh
            && (index.Candidates.Count == 1 || bestScore >= secondScore * HighConfidenceMarginRatio + HighConfidenceMarginAbsolute);

        var reasonText = reasons.TryGetValue(best.Id, out var bestReason) ? bestReason.Text : $"与分类「{best.Name}」相近";
        return new ClassificationSuggestion(best.Id, best.Name, reasonText, bestScore, isHighConfidence);
    }

    public static IReadOnlyList<SmartPartitionMove> PlanSmartPartition(
        Workspace workspace,
        IReadOnlyDictionary<string, DesktopItem> catalog,
        bool includeInboxItems = true,
        bool includeSystemItems = true)
        => PlanSmartPartition(workspace, catalog, BuildIndex(workspace, catalog), includeInboxItems, includeSystemItems);

    public static IReadOnlyList<SmartPartitionMove> PlanSmartPartition(
        Workspace workspace,
        IReadOnlyDictionary<string, DesktopItem> catalog,
        SuggestionIndex index,
        bool includeInboxItems = true,
        bool includeSystemItems = true)
    {
        var candidates = workspace.Collections.Where(c => !c.IsInbox).ToList();
        if (candidates.Count == 0) return [];

        var inbox = workspace.Collections.FirstOrDefault(c => c.IsInbox);
        var inboxIds = inbox is not null ? inbox.ItemIds.ToHashSet(StringComparer.Ordinal) : [];
        var nonInboxOwned = candidates.SelectMany(c => c.ItemIds).ToHashSet(StringComparer.Ordinal);
        var ignored = workspace.AutoOrganize.IgnoredItemIds.ToHashSet(StringComparer.Ordinal);

        var targets = new List<DesktopItem>();
        foreach (var item in catalog.Values)
        {
            if (nonInboxOwned.Contains(item.Id)) continue;
            if (IsIgnoredSystemOrTempFile(item)) continue;
            if ((item.Kind == ItemKind.System || IsUserProfileItem(item)) && !includeSystemItems) continue;
            var inInbox = inboxIds.Contains(item.Id);
            if (inInbox && !includeInboxItems) continue;
            if (!inInbox && ignored.Contains(item.Id)) continue;
            targets.Add(item);
        }

        var plan = new List<SmartPartitionMove>(targets.Count);
        foreach (var item in targets.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ThenBy(i => i.Id, StringComparer.Ordinal))
        {
            var suggestion = Suggest(item, index);
            if (suggestion is { IsHighConfidence: true })
            {
                plan.Add(new(item, suggestion.CollectionId, suggestion, AutoAssigned: true));
            }
            else if (item.Kind == ItemKind.System || IsUserProfileItem(item))
            {
                continue;
            }
            else
            {
                plan.Add(new(item, TargetCollectionId: null, suggestion, AutoAssigned: false));
            }
        }

        return plan;
    }

    public static void RecordFeedback(
        Workspace workspace,
        DesktopItem item,
        Guid chosenCollectionId,
        Guid? rejectedSuggestionId = null,
        DateTimeOffset? nowUtc = null)
    {
        if (item.Kind == ItemKind.System || IsUserProfileItem(item)) return;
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

        if (features.StemFeature is { } stem) Adjust(stem, chosenCollectionId, 4.5);
        if (features.ExtensionFeature is { } ext) Adjust(ext, chosenCollectionId, 1.5);
        Adjust(features.KindFeature, chosenCollectionId, 0.5);
        foreach (var token in features.TokenFeatures.Take(6))
            Adjust(token, chosenCollectionId, 1.2);

        if (rejectedSuggestionId is { } rejected && rejected != chosenCollectionId && validTargets.Contains(rejected))
        {
            if (features.StemFeature is { } rejStem) Adjust(rejStem, rejected, -4.5);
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

    public static bool IsSystemOrUserProfile(DesktopItem item)
        => item.Kind == ItemKind.System || IsUserProfileItem(item);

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
            if (item.Kind == ItemKind.System || IsUserProfileItem(item)) continue;
            if (IsIgnoredSystemOrTempFile(item)) continue;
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

    [GeneratedRegex(@"\s*-\s*(快捷方式|shortcut)(\s*\(\d+\))?$", RegexOptions.IgnoreCase)]
    private static partial Regex ShortcutSuffixRegex();

    [GeneratedRegex(@"\s*v?\d+(\.\d+){1,3}$", RegexOptions.IgnoreCase)]
    private static partial Regex VersionSuffixRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();
}
