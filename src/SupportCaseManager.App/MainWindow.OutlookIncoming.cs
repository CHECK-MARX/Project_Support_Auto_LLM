using System.Windows;
using SupportCaseManager.App.Dialogs;
using SupportCaseManager.App.Outlook;

namespace SupportCaseManager.App;

public partial class MainWindow
{
    private readonly OutlookIncomingNotifications _outlookIncoming = new();
    private OutlookIncomingDialog? _outlookIncomingDialog;

    private void StartOutlookIncomingNotifications()
    {
        _outlookIncoming.SetEnabled(_settings.OutlookIncomingNotificationsEnabled, DateTime.Now);
        OutlookIncomingNotificationsCheckBox.IsChecked = _outlookIncoming.IsEnabled;
        if (_outlookIncoming.IsEnabled) PollOutlookCaseStatuses();
    }

    private void OnOutlookIncomingNotificationsToggled(object sender, RoutedEventArgs e)
    {
        var enabled = OutlookIncomingNotificationsCheckBox.IsChecked == true;
        if (!IsLoaded || enabled == _outlookIncoming.IsEnabled) return;

        _outlookIncoming.SetEnabled(enabled, DateTime.Now);
        _settings.OutlookIncomingNotificationsEnabled = enabled;
        _config.Save(_settings);
        if (enabled) PollOutlookCaseStatuses();
        else _outlookIncomingDialog?.Close();
    }

    private void StopOutlookIncomingNotifications()
    {
        _outlookIncoming.SetEnabled(false, DateTime.Now);
        _outlookIncomingDialog?.Close();
    }

    private void PollOutlookCaseStatuses()
    {
        if (!_outlookIncoming.IsEnabled && _outlookBacklogDialog is null)
        {
            if (IsStatusTabVisible()) _ = RefreshOutlookStatusAsync(force: false);
            return;
        }

        if (_isRefreshingStatusTab) return;
        if (_statusTabDirty || DateTime.UtcNow - _statusTabRefreshedAtUtc > TabRefreshCacheLifetime)
        {
            _forceOutlookStatusRefresh = true;
            EnsureStatusTabData(showProgress: IsStatusTabVisible());
        }
        else
        {
            _ = RefreshOutlookStatusAsync(force: true);
        }
    }

    private void PublishOutlookIncomingNotifications(IReadOnlyDictionary<OutlookCaseKey, OutlookCaseMailStatus> statuses)
    {
        if (!_outlookIncoming.IsEnabled || Dispatcher.HasShutdownStarted) return;
        var enabledProducts = _settings.Products.Where(product => product.IsEnabled)
            .Select(product => product.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!_outlookIncoming.AddNew(statuses.Where(pair => enabledProducts.Contains(pair.Key.Product))
                .ToDictionary(pair => pair.Key, pair => pair.Value))) return;

        if (_outlookIncomingDialog is { } existing)
        {
            existing.UpdateCases(_outlookIncoming.GetPending());
            return;
        }

        var dialog = new OutlookIncomingDialog();
        dialog.UpdateCases(_outlookIncoming.GetPending());
        dialog.Closed += (_, _) =>
        {
            _outlookIncomingDialog = null;
            _outlookIncoming.Dismiss();
            if (dialog.CaseToOpen is { } key)
            {
                if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                Activate();
                NavigateToCase(key.Product, key.FolderPath, key.SupportId, focusStatus: false);
            }
        };
        _outlookIncomingDialog = dialog;
        dialog.Show();
    }
}
