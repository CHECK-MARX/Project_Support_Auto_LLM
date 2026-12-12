using System.Windows;
using System.Windows.Controls;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using MessageBox = System.Windows.MessageBox;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;

namespace SupportCaseManager.App.Dialogs;

public enum GptRegistrationPreviewAction
{
    Cancel,
    CreateNew,
    LinkExisting,
    CopyForManual,
}

public sealed class GptRegistrationPreviewDialog : Window
{
    private readonly TextBox briefBox;

    public GptRegistrationPreviewAction SelectedAction { get; private set; }
    public string ApprovedBrief => briefBox.Text.Trim();

    public GptRegistrationPreviewDialog(
        string targetDisplayName,
        string supportId,
        string caseKey,
        string brief,
        string? pluginNotice = null,
        bool openLinkedPlugin = false)
    {
        var pluginMode = pluginNotice is not null;
        Title = pluginMode ? "プラグイン案件内容プレビュー" : "GPT登録内容プレビュー";
        Width = 900;
        Height = 720;
        MinWidth = 720;
        MinHeight = 540;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var root = new Grid { Margin = new Thickness(16) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var summary = new TextBlock
        {
            Text = $"対象: {targetDisplayName}\nSupport ID: {supportId}\n案件キー: {caseKey}",
            Margin = new Thickness(0, 0, 0, 12),
        };
        root.Children.Add(summary);

        var handoffNotice = new TextBlock
        {
            Text = pluginNotice ?? string.Empty,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10),
            Visibility = pluginMode ? Visibility.Visible : Visibility.Collapsed,
        };
        Grid.SetRow(handoffNotice, 1);
        root.Children.Add(handoffNotice);

        briefBox = new TextBox
        {
            Text = brief,
            AcceptsReturn = true,
            AcceptsTab = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        Grid.SetRow(briefBox, 2);
        root.Children.Add(briefBox);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0),
        };
        var createLabel = openLinkedPlugin
            ? "自動で引き継ぐ"
            : pluginMode ? "自動で送信・登録" : "新しいGPTチャットを登録";
        buttons.Children.Add(CreateButton(createLabel, GptRegistrationPreviewAction.CreateNew, isDefault: true));
        if (pluginMode)
        {
            buttons.Children.Add(CreateButton("手動で引き継ぐ", GptRegistrationPreviewAction.CopyForManual));
        }
        if (!openLinkedPlugin)
        {
            buttons.Children.Add(CreateButton("既存チャットのURLを登録", GptRegistrationPreviewAction.LinkExisting));
        }
        var cancel = new Button
        {
            Content = "キャンセル",
            Width = 100,
            Margin = new Thickness(8, 0, 0, 0),
            IsCancel = true,
        };
        buttons.Children.Add(cancel);
        Grid.SetRow(buttons, 3);
        root.Children.Add(buttons);

        Content = root;
    }

    private Button CreateButton(string text, GptRegistrationPreviewAction action, bool isDefault = false)
    {
        var button = new Button
        {
            Content = text,
            MinWidth = 170,
            Margin = new Thickness(8, 0, 0, 0),
            IsDefault = isDefault,
        };
        button.Click += (_, _) =>
        {
            if (action is (GptRegistrationPreviewAction.CreateNew or GptRegistrationPreviewAction.CopyForManual) &&
                string.IsNullOrWhiteSpace(ApprovedBrief))
            {
                MessageBox.Show(this, "送信内容を入力してください。", "入力確認", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            SelectedAction = action;
            DialogResult = true;
        };
        return button;
    }
}

public sealed class GptConversationLinkDialog : Window
{
    private readonly TextBox urlBox;

    public string ConversationUrl => urlBox.Text.Trim();

    public GptConversationLinkDialog(string? initialUrl = null, string? dialogTitle = null, string? notice = null)
    {
        Title = dialogTitle ?? "既存GPTチャットを紐付け";
        Width = 700;
        SizeToContent = SizeToContent.Height;
        MinWidth = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;

        var root = new Grid { Margin = new Thickness(16) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        root.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(notice)
                ? "ChatGPTで開いた会話のURLを貼り付けてください。"
                : $"{notice}\nChatGPTで開いた会話のURLを貼り付けてください。",
            TextWrapping = TextWrapping.Wrap,
        });
        urlBox = new TextBox
        {
            Text = initialUrl ?? string.Empty,
            Margin = new Thickness(0, 6, 0, 12),
            MinHeight = 28,
        };
        Grid.SetRow(urlBox, 1);
        root.Children.Add(urlBox);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        var link = new Button { Content = "保存", Width = 100, IsDefault = true };
        var cancel = new Button { Content = "キャンセル", Width = 100, Margin = new Thickness(8, 0, 0, 0), IsCancel = true };
        link.Click += (_, _) =>
        {
            if (!SupportCaseManager.App.ChatGpt.GptConversationUrl.TryValidateConversation(ConversationUrl, out _))
            {
                MessageBox.Show(this, SupportCaseManager.App.ChatGpt.GptConversationUrl.InputHelp, "入力エラー", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            DialogResult = true;
        };
        buttons.Children.Add(link);
        buttons.Children.Add(cancel);
        Grid.SetRow(buttons, 2);
        root.Children.Add(buttons);
        Content = root;
        Loaded += (_, _) =>
        {
            urlBox.Focus();
            urlBox.SelectAll();
        };
    }
}
