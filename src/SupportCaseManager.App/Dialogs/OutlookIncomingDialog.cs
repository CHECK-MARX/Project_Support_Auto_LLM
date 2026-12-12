using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SupportCaseManager.App.Outlook;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;

namespace SupportCaseManager.App.Dialogs;

internal sealed class OutlookIncomingDialog : Window
{
    private readonly TextBlock heading = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ComboBox cases = new()
    {
        Margin = new Thickness(0, 10, 0, 12),
        MaxDropDownHeight = 280,
        DisplayMemberPath = nameof(OutlookIncomingNotice.DisplayText),
    };

    public OutlookCaseKey? CaseToOpen { get; private set; }

    public OutlookIncomingDialog()
    {
        Title = "Outlook 受信通知";
        Width = 460;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        System.Windows.Automation.AutomationProperties.SetName(cases, "新着メールの案件");

        var open = new Button { Content = "案件を開く", MinWidth = 105, Margin = new Thickness(0, 0, 8, 0) };
        open.Click += (_, _) =>
        {
            if (cases.SelectedItem is not OutlookIncomingNotice selected) return;
            CaseToOpen = selected.Key;
            Close();
        };
        var dismiss = new Button { Content = "移動しない", MinWidth = 105 };
        dismiss.Click += (_, _) => Close();
        PreviewKeyDown += (_, args) =>
        {
            if (args.Key != Key.Escape || cases.IsDropDownOpen) return;
            args.Handled = true;
            Close();
        };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(open);
        buttons.Children.Add(dismiss);
        var content = new StackPanel { Margin = new Thickness(16) };
        content.Children.Add(heading);
        content.Children.Add(cases);
        content.Children.Add(buttons);
        Content = content;
    }

    public void UpdateCases(IReadOnlyList<OutlookIncomingNotice> notices)
    {
        var selected = (cases.SelectedItem as OutlookIncomingNotice)?.Key;
        heading.Text = $"新着メールを受信しました（{notices.Count} 案件）";
        cases.ItemsSource = notices;
        var restored = selected is null ? null : notices.FirstOrDefault(notice =>
            string.Equals(notice.Key.Product, selected.Product, StringComparison.OrdinalIgnoreCase)
            && notice.Key.NormalizedSupportId == selected.NormalizedSupportId);
        cases.SelectedItem = restored ?? notices.FirstOrDefault();
    }
}
