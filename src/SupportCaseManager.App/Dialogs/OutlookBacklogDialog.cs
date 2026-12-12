using System.Windows;
using System.Windows.Controls;
using SupportCaseManager.App.Outlook;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using DataGrid = System.Windows.Controls.DataGrid;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;

namespace SupportCaseManager.App.Dialogs;

internal sealed class OutlookBacklogDialog : Window
{
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
    private readonly CheckBox inactiveThreeDays = new() { Content = "3日間やり取りなし", Margin = new Thickness(0, 0, 14, 0) };
    private readonly CheckBox inactiveFiveDays = new() { Content = "5日間やり取りなし", Margin = new Thickness(0, 0, 14, 0) };
    private readonly CheckBox earlyCases = new() { Content = "受付・調査中の案件も表示" };
    private readonly DataGridTextColumn dateColumn = new()
    {
        Header = "受信日時",
        Binding = new System.Windows.Data.Binding(nameof(OutlookBacklogEntry.ReceivedAt))
        {
            StringFormat = "yyyy/MM/dd HH:mm",
            TargetNullValue = "—",
        },
        Width = 128,
    };
    private readonly DataGrid cases = new()
    {
        AutoGenerateColumns = false,
        CanUserAddRows = false,
        CanUserDeleteRows = false,
        CanUserSortColumns = false,
        IsReadOnly = true,
        SelectionMode = DataGridSelectionMode.Single,
        SelectionUnit = DataGridSelectionUnit.FullRow,
        HeadersVisibility = DataGridHeadersVisibility.Column,
    };
    private IReadOnlyList<OutlookBacklogEntry> entries = [];
    private bool changingFilters;

    public event Action<OutlookCaseKey>? CaseRequested;
    public event Action<OutlookBacklogEntry>? ReviewRequested;
    public event Action? RefreshRequested;
    public event Action? FiltersChanged;
    public int InactivityDays => inactiveThreeDays.IsChecked == true ? 3 : inactiveFiveDays.IsChecked == true ? 5 : 0;
    public bool IncludeEarlyCases => earlyCases.IsChecked == true;

    public OutlookBacklogDialog()
    {
        Title = "Outlook 未対応一覧";
        Width = 810;
        Height = 400;
        MinWidth = 550;
        MinHeight = 240;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        cases.Columns.Add(dateColumn);
        cases.Columns.Add(Column("製品", "Key.Product", 82));
        cases.Columns.Add(Column("サポート番号", "Key.SupportId", 92));
        cases.Columns.Add(Column("会社名", nameof(OutlookBacklogEntry.Company), new DataGridLength(1, DataGridLengthUnitType.Star)));
        var caseStatus = Column("WPF案件ステータス", nameof(OutlookBacklogEntry.CaseStatus), 124);
        caseStatus.ElementStyle = new Style(typeof(TextBlock), caseStatus.ElementStyle);
        caseStatus.ElementStyle.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        caseStatus.ElementStyle.Setters.Add(new Setter(FrameworkElement.ToolTipProperty,
            new System.Windows.Data.Binding(nameof(OutlookBacklogEntry.CaseStatus))));
        cases.Columns.Add(caseStatus);
        cases.Columns.Add(Column("未対応の内容", nameof(OutlookBacklogEntry.DisplayAction), new DataGridLength(1.4, DataGridLengthUnitType.Star)));

        var open = new Button { Content = "案件を開く", MinWidth = 104, IsEnabled = false, Margin = new Thickness(0, 0, 8, 0) };
        open.Click += (_, _) => OpenSelected();
        var review = new Button { Content = "確認済みにする", MinWidth = 114, IsEnabled = false, Margin = new Thickness(0, 0, 8, 0) };
        review.Click += (_, _) =>
        {
            if (cases.SelectedItem is OutlookBacklogEntry { CanReview: true } entry)
                ReviewRequested?.Invoke(entry);
        };
        cases.SelectionChanged += (_, _) =>
        {
            open.IsEnabled = cases.SelectedItem is OutlookBacklogEntry;
            review.IsEnabled = cases.SelectedItem is OutlookBacklogEntry { CanReview: true };
        };
        cases.MouseDoubleClick += (_, args) =>
        {
            if (args.OriginalSource is not DependencyObject source) return;
            if (ItemsControl.ContainerFromElement(cases, source) is DataGridRow { Item: OutlookBacklogEntry entry })
                CaseRequested?.Invoke(entry.Key);
        };
        var refresh = new Button { Content = "Outlook を再確認", MinWidth = 118, Margin = new Thickness(0, 0, 8, 0) };
        refresh.Click += (_, _) => RefreshRequested?.Invoke();
        var close = new Button { Content = "閉じる", MinWidth = 82 };
        close.Click += (_, _) => Close();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        buttons.Children.Add(refresh);
        buttons.Children.Add(open);
        buttons.Children.Add(review);
        buttons.Children.Add(close);

        inactiveThreeDays.Checked += (_, _) => NotifyFiltersChanged(inactiveFiveDays);
        inactiveThreeDays.Unchecked += (_, _) => NotifyFiltersChanged();
        inactiveFiveDays.Checked += (_, _) => NotifyFiltersChanged(inactiveThreeDays);
        inactiveFiveDays.Unchecked += (_, _) => NotifyFiltersChanged();
        earlyCases.Checked += (_, _) => NotifyFiltersChanged();
        earlyCases.Unchecked += (_, _) => NotifyFiltersChanged();
        var filters = new WrapPanel { Margin = new Thickness(0, 0, 8, 8) };
        filters.Children.Add(new TextBlock { Text = "追加表示", Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
        filters.Children.Add(inactiveThreeDays);
        filters.Children.Add(inactiveFiveDays);
        filters.Children.Add(earlyCases);
        var header = new StackPanel();
        header.Children.Add(filters);
        header.Children.Add(status);

        var content = new DockPanel { Margin = new Thickness(14) };
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        content.Children.Add(header);
        content.Children.Add(buttons);
        content.Children.Add(cases);
        Content = content;
    }

    public void SetFilters(int days, bool includeEarlyCases)
    {
        changingFilters = true;
        try
        {
            inactiveThreeDays.IsChecked = days == 3;
            inactiveFiveDays.IsChecked = days == 5;
            earlyCases.IsChecked = includeEarlyCases;
        }
        finally
        {
            changingFilters = false;
        }
    }

    public void UpdateCases(IReadOnlyList<OutlookBacklogEntry> updated, int unconfirmed, bool refreshing, bool failed)
    {
        dateColumn.Header = IncludeEarlyCases ? "受信・連絡／受付日"
            : InactivityDays > 0 ? "受信／最終連絡日時" : "受信日時";
        var summary = InactivityDays > 0 || IncludeEarlyCases
            ? $"表示 {updated.Count} 件"
            : $"未対応 {updated.Count} 件（受信日時の古い順）";
        if (InactivityDays > 0) summary += $"　やり取りなし {updated.Count(entry => entry.IsInactive)} 件";
        if (IncludeEarlyCases) summary += $"　案件ステータスで追加 {updated.Count(entry => entry.IsCaseStatusOnly)} 件";
        status.Text = summary
            + (refreshing ? "　Outlook を確認中…" : failed ? "　Outlook の再確認に失敗しました" : "")
            + (unconfirmed > 0 ? $"　未確認 {unconfirmed} 件" : "");
        if (entries.SequenceEqual(updated)) return;
        var selection = (cases.SelectedItem as OutlookBacklogEntry)?.Key;
        var selectFirst = entries.Count == 0;
        entries = updated;
        cases.ItemsSource = entries;
        cases.SelectedItem = selection is null ? null : entries.FirstOrDefault(entry =>
            string.Equals(entry.Key.Product, selection.Product, StringComparison.OrdinalIgnoreCase) &&
            entry.Key.NormalizedSupportId == selection.NormalizedSupportId);
        if (selectFirst && entries.Count > 0) cases.SelectedIndex = 0;
    }

    private void OpenSelected()
    {
        if (cases.SelectedItem is OutlookBacklogEntry selected) CaseRequested?.Invoke(selected.Key);
    }

    private void NotifyFiltersChanged(CheckBox? other = null)
    {
        if (changingFilters) return;
        changingFilters = true;
        try
        {
            if (other?.IsChecked == true) other.IsChecked = false;
        }
        finally
        {
            changingFilters = false;
        }
        FiltersChanged?.Invoke();
    }

    private static DataGridTextColumn Column(string header, string path, DataGridLength width) => new()
    {
        Header = header,
        Binding = new System.Windows.Data.Binding(path),
        Width = width,
    };
}
