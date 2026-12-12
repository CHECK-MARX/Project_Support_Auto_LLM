using System.IO;
using System.Windows;
using SupportCaseManager.App.Dialogs;
using SupportCaseManager.App.Outlook;
using MessageBox = System.Windows.MessageBox;

namespace SupportCaseManager.App;

public partial class MainWindow
{
    private OutlookBacklogDialog? _outlookBacklogDialog;
    private readonly HashSet<string> _outlookReviewedMailKeys = new(StringComparer.Ordinal);

    private void OnOutlookBacklogClick(object sender, RoutedEventArgs e)
    {
        if (_outlookBacklogDialog is { } existing)
        {
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.Activate();
            return;
        }

        var dialog = new OutlookBacklogDialog { Owner = this };
        dialog.SetFilters(_settings.OutlookBacklogInactivityDays, _settings.OutlookBacklogIncludeEarlyCases);
        dialog.Closed += (_, _) => _outlookBacklogDialog = null;
        dialog.CaseRequested += key =>
        {
            NavigateToCase(key.Product, key.FolderPath, key.SupportId, focusStatus: false);
            Activate();
        };
        dialog.RefreshRequested += RefreshOutlookBacklog;
        dialog.FiltersChanged += () => SaveOutlookBacklogFilters(dialog);
        dialog.ReviewRequested += MarkOutlookBacklogReviewed;
        _outlookBacklogDialog = dialog;
        RefreshOutlookBacklog();
        dialog.Show();
    }

    private void RefreshOutlookBacklog()
    {
        UpdateOutlookBacklog(refreshing: true);
        if (_isRefreshingStatusTab) _forceOutlookStatusRefresh = true;
        PollOutlookCaseStatuses();
    }

    private void SaveOutlookBacklogFilters(OutlookBacklogDialog dialog)
    {
        var previous = _settings.OutlookBacklogInactivityDays;
        var previousIncludeEarlyCases = _settings.OutlookBacklogIncludeEarlyCases;
        _settings.OutlookBacklogInactivityDays = dialog.InactivityDays;
        _settings.OutlookBacklogIncludeEarlyCases = dialog.IncludeEarlyCases;
        if (!SaveOutlookBacklogSettings("チェックボックスの設定を保存できませんでした。"))
        {
            _settings.OutlookBacklogInactivityDays = previous;
            _settings.OutlookBacklogIncludeEarlyCases = previousIncludeEarlyCases;
            dialog.SetFilters(previous, previousIncludeEarlyCases);
        }
        UpdateOutlookBacklog(refreshing: _outlookStatusRefreshInProgress || _isRefreshingStatusTab);
    }

    private void MarkOutlookBacklogReviewed(OutlookBacklogEntry entry)
    {
        var added = entry.ReviewKeys.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Where(key => !_outlookReviewedMailKeys.Contains(key)).ToArray();
        if (added.Length == 0 && !entry.IsInactive) return;

        var previous = _settings.OutlookReviewedMailKeys;
        var previousInactivity = _settings.OutlookInactivityReviewedAt;
        if (added.Length > 0) _settings.OutlookReviewedMailKeys = [.. previous, .. added];
        if (entry.IsInactive)
            _settings.OutlookInactivityReviewedAt = new(previousInactivity)
            {
                [OutlookBacklogEntry.InactivityReviewKey(entry.Key)] = DateTimeOffset.UtcNow,
            };
        if (!SaveOutlookBacklogSettings("確認済みの状態を保存できませんでした。"))
        {
            _settings.OutlookReviewedMailKeys = previous;
            _settings.OutlookInactivityReviewedAt = previousInactivity;
            return;
        }

        _outlookReviewedMailKeys.UnionWith(added);
        foreach (var row in _openCases)
            UpdateCase(row.Outlook, new(row.ProductName, row.SupportNumber, row.FolderPath));
        foreach (var row in _staleCases)
            UpdateCase(row.Outlook, new(row.ProductName, row.SupportNumber, row.FolderPath));
        if (_caseDetailOutlookKey is { } detailKey)
            UpdateCase(_caseDetailOutlook, detailKey);
        UpdateOutlookBacklog(refreshing: _outlookStatusRefreshInProgress || _isRefreshingStatusTab);
        _viewModel.StatusMessage = $"Outlook の未対応項目を確認済みにしました: {entry.Key.SupportId}";

        void UpdateCase(OutlookCaseRowStatus row, OutlookCaseKey key)
        {
            if (key.NormalizedSupportId == entry.Key.NormalizedSupportId &&
                string.Equals(key.Product, entry.Key.Product, StringComparison.OrdinalIgnoreCase) &&
                _outlookCaseStatusService.TryGetCachedStatus(key, out var status))
                SetOutlookRowStatus(row, key, status);
        }
    }

    private bool SaveOutlookBacklogSettings(string errorMessage)
    {
        try
        {
            _config.Save(_settings);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.Error("Failed to save Outlook backlog settings", ex);
            if (_outlookBacklogDialog is { } dialog)
                MessageBox.Show(dialog, errorMessage, "Outlook 未対応一覧", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    private void SetOutlookRowStatus(OutlookCaseRowStatus row, OutlookCaseKey key, OutlookCaseMailStatus status) =>
        row.Set(OutlookMailReview.Apply(key, status, _outlookReviewedMailKeys));

    private void UpdateOutlookBacklog(bool refreshing = false, bool failed = false)
    {
        if (_outlookBacklogDialog is not { } dialog) return;
        var products = _settings.Products.Where(product => product.IsEnabled)
            .Select(product => product.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var items = new List<OutlookBacklogEntry>();
        var now = DateTime.Now;
        var unconfirmed = 0;
        foreach (var row in _openCases)
        {
            if (!products.Contains(row.ProductName)) continue;
            var key = new OutlookCaseKey(row.ProductName, row.SupportNumber, row.FolderPath);
            if (key.NormalizedSupportId.Length == 0) continue;
            OutlookBacklogEntry? entry = null;
            if (!_outlookCaseStatusService.TryGetCachedStatus(key, out var status) ||
                status.WorkflowState == "UNAVAILABLE" || status.PendingWork is null)
            {
                unconfirmed++;
            }
            else
            {
                var pending = OutlookBacklogEntry.FromStatus(key, row.Company, status, _outlookReviewedMailKeys);
                var reviewedAt = _settings.OutlookInactivityReviewedAt.TryGetValue(
                    OutlookBacklogEntry.InactivityReviewKey(key), out var review) ? review.LocalDateTime : (DateTime?)null;
                entry = OutlookBacklogEntry.IncludeInactivity(pending, key, row.Company, status,
                    row.CreatedAt, dialog.InactivityDays, now, reviewedAt);
            }
            entry = OutlookBacklogEntry.IncludeCaseStatus(entry, key, row.Company, row.Status,
                dialog.IncludeEarlyCases, status, row.CreatedAt, _outlookReviewedMailKeys);
            if (entry is not null) items.Add(entry);
        }
        var sorted = items.OrderBy(item => item.ReceivedAt ?? DateTime.MaxValue)
            .ThenBy(item => item.Key.Product, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(item => item.Key.NormalizedSupportId, StringComparer.Ordinal).ToArray();
        dialog.UpdateCases(sorted, unconfirmed, refreshing, failed);
    }
}
