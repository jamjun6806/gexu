using System.Collections.ObjectModel;
using Organizer.Core;
using Organizer.Windows;

namespace Organizer.App.ViewModels;

public enum SmartPreviewDestinationKind { Collection, Inbox, Skip }

public sealed class SmartPreviewFilterChip(string key, string label, int count, bool isSelected, Action select) : ObservableObject
{
    private bool _isSelected = isSelected;
    private int _count = count;
    private string _label = label;
    public string Key { get; } = key;
    public string Label { get => _label; internal set { if (Set(ref _label, value)) Notify(nameof(DisplayText)); } }
    public int Count { get => _count; internal set { if (Set(ref _count, value)) Notify(nameof(DisplayText)); } }
    public bool IsSelected { get => _isSelected; internal set => Set(ref _isSelected, value); }
    public string DisplayText => $"{Label} ({Count})";
    public RelayCommand Select { get; } = new(select);
}

public sealed class SmartPreviewRowViewModel : ObservableObject
{
    private bool _iconAcquired;
    private SmartPreviewDestinationKind _destinationKind;
    private Guid? _targetCollectionId;
    private string? _targetCollectionDisplayName;
    private bool _isUserOverridden;

    internal SmartPreviewRowViewModel(
        ItemViewModel item,
        bool originallyInInbox,
        bool isSystemOrUserProfile,
        ClassificationSuggestion? initialSuggestion,
        int initialGroupOrder,
        SmartPreviewDestinationKind destinationKind,
        Guid? targetCollectionId,
        string? targetCollectionDisplayName,
        bool isUserOverridden)
    {
        Item = item;
        OriginallyInInbox = originallyInInbox;
        IsSystemOrUserProfile = isSystemOrUserProfile;
        InitialSuggestion = initialSuggestion;
        InitialGroupOrder = initialGroupOrder;
        _destinationKind = destinationKind;
        _targetCollectionId = targetCollectionId;
        _targetCollectionDisplayName = targetCollectionDisplayName;
        _isUserOverridden = isUserOverridden;
    }

    public ItemViewModel Item { get; }
    public string Id => Item.Id;
    public string Name => Item.Name;
    public bool OriginallyInInbox { get; internal set; }
    public bool IsSystemOrUserProfile { get; }
    public ClassificationSuggestion? InitialSuggestion { get; internal set; }
    public int InitialGroupOrder { get; }
    public SmartPreviewDestinationKind DestinationKind => _destinationKind;
    public Guid? TargetCollectionId => _targetCollectionId;
    public string? TargetCollectionDisplayName => _targetCollectionDisplayName;
    public bool IsUserOverridden => _isUserOverridden;

    public bool IsTargetingCollection => _destinationKind == SmartPreviewDestinationKind.Collection && _targetCollectionId.HasValue;
    public bool IsSkipped => _destinationKind == SmartPreviewDestinationKind.Skip;
    public bool IsStayingInInbox => _destinationKind == SmartPreviewDestinationKind.Inbox;
    public string DestinationLabel => _destinationKind switch
    {
        SmartPreviewDestinationKind.Collection when !string.IsNullOrEmpty(_targetCollectionDisplayName) => "→ " + _targetCollectionDisplayName,
        SmartPreviewDestinationKind.Skip => "保持原位 ▾",
        _ => "留待整理 ▾"
    };
    public bool HasLowConfidenceGuess =>
        _destinationKind == SmartPreviewDestinationKind.Inbox
        && InitialSuggestion is { IsHighConfidence: false };
    public string LowConfidenceGuessText => HasLowConfidenceGuess ? $"猜:{InitialSuggestion!.CollectionName}" : "";
    public string RowTooltip
    {
        get
        {
            var source = OriginallyInInbox ? "待整理" : "桌面";
            var dest = _destinationKind switch
            {
                SmartPreviewDestinationKind.Collection when !string.IsNullOrEmpty(_targetCollectionDisplayName)
                    => $"将归入「{_targetCollectionDisplayName}」",
                SmartPreviewDestinationKind.Skip => "本次保持原位不移动",
                _ => OriginallyInInbox ? "继续留在「待整理」" : "将放入「待整理」由你确认"
            };
            var reason = _isUserOverridden
                ? "已由你手动指定"
                : InitialSuggestion is not null
                    ? InitialSuggestion.IsHighConfidence
                        ? $"依据：{InitialSuggestion.Reason}"
                        : $"低把握猜测：{InitialSuggestion.CollectionName}（{InitialSuggestion.Reason}）"
                    : "暂无高把握匹配";
            return $"{Item.Name}\n当前位置：{source}\n去向：{dest}\n{reason}\n点击右侧标签可调整去向";
        }
    }

    internal bool WillMove(Guid? inboxId)
    {
        return _destinationKind switch
        {
            SmartPreviewDestinationKind.Collection => _targetCollectionId.HasValue,
            SmartPreviewDestinationKind.Inbox => !OriginallyInInbox && inboxId.HasValue,
            _ => false
        };
    }

    internal void SetDestination(SmartPreviewDestinationKind kind, Guid? targetCollectionId, string? displayName, bool isUserOverridden)
    {
        _destinationKind = kind;
        _targetCollectionId = kind == SmartPreviewDestinationKind.Collection ? targetCollectionId : null;
        _targetCollectionDisplayName = kind == SmartPreviewDestinationKind.Collection ? displayName : null;
        _isUserOverridden = isUserOverridden;
        Notify(nameof(DestinationKind));
        Notify(nameof(TargetCollectionId));
        Notify(nameof(TargetCollectionDisplayName));
        Notify(nameof(IsUserOverridden));
        Notify(nameof(IsTargetingCollection));
        Notify(nameof(IsSkipped));
        Notify(nameof(IsStayingInInbox));
        Notify(nameof(DestinationLabel));
        Notify(nameof(HasLowConfidenceGuess));
        Notify(nameof(LowConfidenceGuessText));
        Notify(nameof(RowTooltip));
    }

    internal void NotifyMetaChanged()
    {
        Notify(nameof(HasLowConfidenceGuess));
        Notify(nameof(LowConfidenceGuessText));
        Notify(nameof(RowTooltip));
    }

    internal void AcquireIcon(IconProvider icons)
    {
        if (_iconAcquired) return;
        _iconAcquired = true;
        _ = Item.AcquireIconAsync(icons);
    }

    internal void ReleaseIcon()
    {
        if (!_iconAcquired) return;
        _iconAcquired = false;
        Item.ReleaseIcon();
    }
}

public sealed class SmartPartitionPreviewViewModel : ObservableObject
{
    private const string AllKey = "all";
    private const string InboxKey = "inbox";
    private const string SkipKey = "skip";

    private readonly WorkspaceViewModel _owner;
    private readonly HashSet<string> _rowIds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (SmartPreviewDestinationKind Kind, Guid? TargetCollectionId)> _overrides = new(StringComparer.Ordinal);
    private string _selectedFilterKey = AllKey;
    private bool _hasTargetCollections;
    private string _headerSummaryText = "";
    private string _footerSummaryText = "";
    private string _confirmButtonText = "确认划分";
    private string _emptyTitle = "没有需要划分的项目";
    private string _emptySubtitle = "桌面项目均已按分区归类";
    private int _actionableMoveCount;

    public SmartPartitionPreviewViewModel(WorkspaceViewModel owner, Guid? autoCreatedInboxCollectionId)
    {
        _owner = owner;
        AutoCreatedInboxCollectionId = autoCreatedInboxCollectionId;
        RebuildFromWorkspace();
    }

    public Guid? AutoCreatedInboxCollectionId { get; internal set; }
    public ObservableCollection<SmartPreviewRowViewModel> AllRows { get; } = [];
    public ObservableCollection<SmartPreviewRowViewModel> FilteredRows { get; } = [];
    public ObservableCollection<SmartPreviewFilterChip> FilterChips { get; } = [];
    public string SelectedFilterKey => _selectedFilterKey;
    public bool HasTargetCollections => _hasTargetCollections;
    public int TotalCount => AllRows.Count;
    public int ActionableMoveCount => _actionableMoveCount;
    public bool CanConfirm => _hasTargetCollections && _actionableMoveCount > 0;
    public bool ContainsItem(string itemId) => _rowIds.Contains(itemId);
    public string ConfirmButtonText => _confirmButtonText;
    public string HeaderSummaryText => _headerSummaryText;
    public string FooterSummaryText => _footerSummaryText;
    public string EmptyTitle => _emptyTitle;
    public string EmptySubtitle => _emptySubtitle;
    public bool IsEmpty => AllRows.Count == 0;

    private static string CollectionFilterKey(Guid id) => "col:" + id.ToString("N");

    public void SelectFilter(string key)
    {
        if (string.Equals(_selectedFilterKey, key, StringComparison.Ordinal)) return;
        _selectedFilterKey = key;
        Notify(nameof(SelectedFilterKey));
        foreach (var chip in FilterChips) chip.IsSelected = string.Equals(chip.Key, _selectedFilterKey, StringComparison.Ordinal);
        ApplyFilter();
    }

    public void SetRowDestination(SmartPreviewRowViewModel row, SmartPreviewDestinationKind kind, Guid? targetCollectionId)
    {
        if (!AllRows.Contains(row)) return;
        if (kind == SmartPreviewDestinationKind.Inbox && row.IsSystemOrUserProfile) return;

        string? displayName = null;
        if (kind == SmartPreviewDestinationKind.Collection)
        {
            if (targetCollectionId is not { } cid) return;
            var target = _owner.TargetCollections.FirstOrDefault(t => t.CollectionId == cid);
            if (target.CollectionId == Guid.Empty) return;
            displayName = target.DisplayName;
        }

        row.SetDestination(kind, kind == SmartPreviewDestinationKind.Collection ? targetCollectionId : null, displayName, isUserOverridden: true);
        _overrides[row.Id] = (kind, row.TargetCollectionId);
        RefreshSummariesAndChips(reapplyFilter: !string.Equals(_selectedFilterKey, AllKey, StringComparison.Ordinal));
    }

    public void RebuildFromWorkspace()
    {
        var targets = _owner.TargetCollections;
        var targetLookup = targets.Select((t, idx) => (t, idx)).ToDictionary(x => x.t.CollectionId, x => (x.t.DisplayName, Order: x.idx));
        _hasTargetCollections = targets.Count > 0;

        var existingById = AllRows.ToDictionary(r => r.Id, StringComparer.Ordinal);
        var nextRows = new List<SmartPreviewRowViewModel>();
        var keepIds = new HashSet<string>(StringComparer.Ordinal);

        if (_hasTargetCollections)
        {
            var inbox = _owner.Service.FindInbox();
            var inboxIds = inbox is not null ? inbox.ItemIds.ToHashSet(StringComparer.Ordinal) : [];
            var liveCatalog = _owner.Items.Where(i => !i.Missing).ToDictionary(i => i.Id, i => i.Item, StringComparer.Ordinal);
            var index = AutoOrganizeEngine.BuildIndex(_owner.Service.State, liveCatalog);
            var plan = AutoOrganizeEngine.PlanSmartPartition(_owner.Service.State, liveCatalog, index, includeInboxItems: true, includeSystemItems: true);

            foreach (var move in plan)
            {
                if (_owner.FindItem(move.Item.Id) is not { Missing: false } itemVm) continue;
                var inInbox = inboxIds.Contains(move.Item.Id);
                var isSys = AutoOrganizeEngine.IsSystemOrUserProfile(move.Item);

                var destKind = move.AutoAssigned && move.TargetCollectionId.HasValue
                    ? SmartPreviewDestinationKind.Collection
                    : SmartPreviewDestinationKind.Inbox;
                var targetId = move.AutoAssigned ? move.TargetCollectionId : null;
                var overridden = false;

                if (_overrides.TryGetValue(move.Item.Id, out var saved))
                {
                    if (saved.Kind == SmartPreviewDestinationKind.Collection && saved.TargetCollectionId is { } savedCid && targetLookup.ContainsKey(savedCid))
                    {
                        destKind = SmartPreviewDestinationKind.Collection;
                        targetId = savedCid;
                        overridden = true;
                    }
                    else if (saved.Kind == SmartPreviewDestinationKind.Inbox && !isSys)
                    {
                        destKind = SmartPreviewDestinationKind.Inbox;
                        targetId = null;
                        overridden = true;
                    }
                    else if (saved.Kind == SmartPreviewDestinationKind.Skip)
                    {
                        destKind = SmartPreviewDestinationKind.Skip;
                        targetId = null;
                        overridden = true;
                    }
                    else
                    {
                        _overrides.Remove(move.Item.Id);
                    }
                }

                string? displayName = targetId is { } tid && targetLookup.TryGetValue(tid, out var info) ? info.DisplayName : null;
                var initialOrder = move.AutoAssigned && move.TargetCollectionId is { } initTid && targetLookup.TryGetValue(initTid, out var initInfo)
                    ? initInfo.Order
                    : targets.Count;

                keepIds.Add(move.Item.Id);
                if (existingById.TryGetValue(move.Item.Id, out var existing))
                {
                    existing.OriginallyInInbox = inInbox;
                    existing.InitialSuggestion = move.Suggestion;
                    existing.SetDestination(destKind, targetId, displayName, overridden);
                    existing.AcquireIcon(_owner.Icons);
                    nextRows.Add(existing);
                }
                else
                {
                    var row = new SmartPreviewRowViewModel(
                        itemVm,
                        inInbox,
                        isSys,
                        move.Suggestion,
                        initialOrder,
                        destKind,
                        targetId,
                        displayName,
                        overridden);
                    row.AcquireIcon(_owner.Icons);
                    nextRows.Add(row);
                }
            }
        }

        foreach (var stale in existingById.Values)
        {
            if (!keepIds.Contains(stale.Id))
            {
                stale.ReleaseIcon();
                _overrides.Remove(stale.Id);
            }
        }

        var ordered = nextRows
            .OrderBy(r => r.InitialGroupOrder)
            .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.Id, StringComparer.Ordinal)
            .ToList();

        AllRows.Clear();
        _rowIds.Clear();
        foreach (var row in ordered)
        {
            AllRows.Add(row);
            _rowIds.Add(row.Id);
        }

        _emptyTitle = _hasTargetCollections ? "没有需要划分的项目" : "请先创建目标分区";
        _emptySubtitle = _hasTargetCollections
            ? "桌面和待整理中的项目均已按分区归类"
            : "例如：系统、开发、软件、文件，然后再打开智能划分预览";

        Notify(nameof(HasTargetCollections));
        Notify(nameof(TotalCount));
        Notify(nameof(IsEmpty));
        Notify(nameof(EmptyTitle));
        Notify(nameof(EmptySubtitle));
        RefreshSummariesAndChips(reapplyFilter: true);
    }

    private void RefreshSummariesAndChips(bool reapplyFilter)
    {
        var targets = _owner.TargetCollections;
        var inboxId = _owner.Service.FindInbox()?.Id;

        var byCollection = new Dictionary<Guid, int>();
        var inboxCount = 0;
        var skipCount = 0;
        var actionable = 0;

        foreach (var row in AllRows)
        {
            if (row.WillMove(inboxId)) actionable++;
            switch (row.DestinationKind)
            {
                case SmartPreviewDestinationKind.Collection when row.TargetCollectionId is { } cid:
                    byCollection[cid] = byCollection.GetValueOrDefault(cid) + 1;
                    break;
                case SmartPreviewDestinationKind.Inbox:
                    inboxCount++;
                    break;
                case SmartPreviewDestinationKind.Skip:
                    skipCount++;
                    break;
            }
        }

        var desiredChips = new List<(string Key, string Label, int Count)>();
        if (AllRows.Count > 0)
        {
            desiredChips.Add((AllKey, "全部", AllRows.Count));
            foreach (var target in targets)
            {
                var count = byCollection.GetValueOrDefault(target.CollectionId);
                if (count > 0)
                    desiredChips.Add((CollectionFilterKey(target.CollectionId), "→ " + target.DisplayName, count));
            }
            if (inboxCount > 0)
                desiredChips.Add((InboxKey, "留待整理", inboxCount));
            if (skipCount > 0)
                desiredChips.Add((SkipKey, "保持原位", skipCount));
        }

        if (!string.Equals(_selectedFilterKey, AllKey, StringComparison.Ordinal)
            && !desiredChips.Any(c => string.Equals(c.Key, _selectedFilterKey, StringComparison.Ordinal)))
        {
            _selectedFilterKey = AllKey;
            reapplyFilter = true;
            Notify(nameof(SelectedFilterKey));
        }

        FilterChips.Clear();
        foreach (var (key, label, count) in desiredChips)
        {
            var capturedKey = key;
            FilterChips.Add(new SmartPreviewFilterChip(
                key,
                label,
                count,
                string.Equals(key, _selectedFilterKey, StringComparison.Ordinal),
                () => SelectFilter(capturedKey)));
        }

        _actionableMoveCount = actionable;
        _confirmButtonText = actionable > 0 ? $"确认划分 ({actionable})" : "确认划分";
        _headerSummaryText = AllRows.Count > 0
            ? $"共 {AllRows.Count} 项 · 点右侧标签可改去向"
            : _hasTargetCollections ? "暂无待划分项" : "缺少目标分区";

        if (AllRows.Count == 0)
        {
            _footerSummaryText = _emptyTitle;
        }
        else
        {
            var breakdown = targets
                .Select(t => (Name: t.DisplayName, Count: byCollection.GetValueOrDefault(t.CollectionId)))
                .Where(x => x.Count > 0)
                .Select(x => $"{x.Name} {x.Count}")
                .ToList();
            var parts = new List<string>(3);
            if (breakdown.Count > 0) parts.Add("将归入 " + string.Join(" · ", breakdown));
            if (inboxCount > 0) parts.Add($"待整理 {inboxCount}");
            if (skipCount > 0) parts.Add($"原位 {skipCount}");
            _footerSummaryText = "预览：" + string.Join(" · ", parts);
        }

        Notify(nameof(ActionableMoveCount));
        Notify(nameof(CanConfirm));
        Notify(nameof(ConfirmButtonText));
        Notify(nameof(HeaderSummaryText));
        Notify(nameof(FooterSummaryText));

        if (reapplyFilter) ApplyFilter();
    }

    private void ApplyFilter()
    {
        IEnumerable<SmartPreviewRowViewModel> filtered = _selectedFilterKey switch
        {
            AllKey => AllRows,
            InboxKey => AllRows.Where(r => r.DestinationKind == SmartPreviewDestinationKind.Inbox),
            SkipKey => AllRows.Where(r => r.DestinationKind == SmartPreviewDestinationKind.Skip),
            _ when _selectedFilterKey.StartsWith("col:", StringComparison.Ordinal)
                   && Guid.TryParseExact(_selectedFilterKey[4..], "N", out var cid)
                => AllRows.Where(r => r.DestinationKind == SmartPreviewDestinationKind.Collection && r.TargetCollectionId == cid),
            _ => AllRows
        };

        FilteredRows.Clear();
        foreach (var row in filtered) FilteredRows.Add(row);
    }

    public void ReleaseAllIcons()
    {
        foreach (var row in AllRows) row.ReleaseIcon();
        _rowIds.Clear();
    }
}
