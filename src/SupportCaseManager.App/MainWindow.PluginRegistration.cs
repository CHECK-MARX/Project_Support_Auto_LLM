using System.Diagnostics;
using System.Windows;
using SupportCaseManager.App.ChatGpt;
using SupportCaseManager.App.Dialogs;
using SupportCaseManager.Core.Cases;
using MessageBox = System.Windows.MessageBox;

namespace SupportCaseManager.App;

public partial class MainWindow
{
    private readonly Dictionary<(string Product, string FolderPath), GptCaseRegistration> _pendingPluginRegistrations = new();

    private async void OnPluginRegistrationAction(object sender, RoutedEventArgs e) =>
        await OpenOrPreparePluginConversationAsync(copyHandoff: false);

    private async void OnPluginHandoffAction(object sender, RoutedEventArgs e) =>
        await OpenOrPreparePluginConversationAsync(copyHandoff: true);

    private async Task OpenOrPreparePluginConversationAsync(bool copyHandoff)
    {
        if (_isGptRegistrationInProgress)
        {
            return;
        }

        var caseRecord = _currentCase;
        var productName = _activeProduct?.Name?.Trim() ?? string.Empty;
        if (caseRecord is null || string.IsNullOrWhiteSpace(productName))
        {
            MessageBox.Show(this, "案件と製品を選択してください。", "プラグイン登録", MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var casePath = caseRecord.FolderPath;
        var key = (productName, casePath);
        var registration = caseRecord.PluginRegistration;
        if (registration.IsRegistered && !PluginCaseRegistrationService.IsForCase(registration, caseRecord, productName))
        {
            MessageBox.Show(this, "保存済みプラグイン登録情報と現在の案件・製品が一致しません。",
                "プラグイン登録情報", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var hasConversationUrl = GptConversationUrl.TryValidateConversation(registration.ConversationUrl, out var pluginUrl);
        var isLinked = registration.IsRegistered && hasConversationUrl;
        var pluginName = GetPluginDisplayName(productName);
        var destinationUrl = isLinked ? pluginUrl : ChatGptBrowserGateway.ChatGptUrl;
        var pending = _pendingPluginRegistrations.GetValueOrDefault(key);
        if (isLinked && !copyHandoff)
        {
            try
            {
                OpenChatGptUrl(destinationUrl);
                _viewModel.StatusMessage = "登録済みプラグインチャットを開きました。";
            }
            catch (Exception ex)
            {
                _logger.Error("プラグインチャットを開けませんでした。", ex);
                MessageBox.Show(this, ex.Message, "プラグイン登録", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            return;
        }

        _isGptRegistrationInProgress = true;
        UpdateGptRegistrationUi();
        try
        {
            if (!isLinked && !copyHandoff &&
                (pending is not null || registration.RegistrationState == GptRegistrationStates.NeedsRelink))
            {
                LinkPluginConversation(caseRecord, productName, pluginName, pending?.ConversationUrl,
                    "前回の送信結果を確認し、作成済みのプラグイン会話のURLを登録してください。");
                return;
            }

            var brief = BuildGptHandoffBrief(caseRecord, productName, includeImportedGptHandoff: true);
            var manualInstructions = isLinked
                ? "開いた会話でプラグインを選び、内容を貼り付けて送信してください。"
                : $"ChatGPTで @ から「{pluginName}」を選び、内容を貼り付けて送信し、「その他」から作成した会話のURLを保存してください。";
            var pendingNotice = pending is not null || registration.RegistrationState == GptRegistrationStates.NeedsRelink
                ? "前回の送信結果をChatGPTで確認してください。作成済みの会話があればURLを登録してください。\n"
                : string.Empty;
            var preview = new GptRegistrationPreviewDialog(pluginName, caseRecord.SupportNumber,
                caseRecord.FolderName, brief,
                pluginNotice: pendingNotice +
                    "自動送信すると、ChatGPTで対象プラグインを選び、下の内容を送信して会話URLを保存します。\n" +
                    "旧GPTの会話にしかないメーカー回答などは、履歴からコピーして下の欄に追記できます。",
                openLinkedPlugin: isLinked)
            {
                Owner = this,
            };
            if (preview.ShowDialog() != true)
            {
                return;
            }

            if (preview.SelectedAction == GptRegistrationPreviewAction.LinkExisting)
            {
                LinkPluginConversation(caseRecord, productName, pluginName, pending?.ConversationUrl);
                return;
            }

            var approvedBrief = preview.ApprovedBrief;
            if (!System.Text.RegularExpressions.Regex.IsMatch(approvedBrief,
                $@"(?m)^Support ID[：:]\s*{System.Text.RegularExpressions.Regex.Escape(caseRecord.SupportNumber)}\s*$"))
            {
                MessageBox.Show(this, "送信内容に現在の案件のSupport IDがありません。", "プラグイン引継ぎ",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (preview.SelectedAction == GptRegistrationPreviewAction.CopyForManual)
            {
                System.Windows.Clipboard.SetText(approvedBrief);
                OpenChatGptUrl(destinationUrl);
                _viewModel.StatusMessage = "案件情報をコピーしました。" + manualInstructions;
                return;
            }

            _viewModel.StatusMessage = $"{pluginName}に案件情報を送信しています…";
            var result = await new ChatGptBrowserGateway(_logger).SendPluginHandoffAsync(
                pluginName, approvedBrief, isLinked ? pluginUrl : null,
                () => Dispatcher.InvokeAsync(() =>
                {
                    if (!IsPluginRegistrationCaseCurrent(caseRecord, productName, casePath))
                    {
                        return false;
                    }

                    System.Windows.Clipboard.SetText(approvedBrief);
                    return string.Equals(System.Windows.Clipboard.GetText(), approvedBrief, StringComparison.Ordinal);
                }).Task,
                () => Dispatcher.InvokeAsync(() => IsPluginRegistrationCaseCurrent(caseRecord, productName, casePath)).Task);
            if (result.Status == GptConversationCreationStatus.Failed)
            {
                _viewModel.StatusMessage = result.Message;
                MessageBox.Show(this, result.Message + "\nプレビューから「手動で引き継ぐ」も選べます。",
                    "プラグイン引継ぎ", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var caseCurrent = IsPluginRegistrationCaseCurrent(caseRecord, productName, casePath);
            if (isLinked)
            {
                _viewModel.StatusMessage = result.Status == GptConversationCreationStatus.Succeeded
                    ? $"プラグイン会話へ案件 {caseRecord.SupportNumber} の引継ぎを送信しました。" : result.Message;
                if (result.Status != GptConversationCreationStatus.Succeeded)
                {
                    MessageBox.Show(this, result.Message, "プラグイン引継ぎ", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                return;
            }

            if (result.Status == GptConversationCreationStatus.Succeeded)
            {
                var update = new PluginCaseRegistrationService().LinkConversation(
                    caseRecord, productName, pluginName, result.ConversationUrl);
                if (update.Registration is not null && caseCurrent &&
                    SavePluginRegistration(caseRecord, update.Registration))
                {
                    _pendingPluginRegistrations.Remove(key);
                    _viewModel.StatusMessage = $"案件 {caseRecord.SupportNumber} をプラグインへ送信し、会話URLを保存しました。";
                    return;
                }

                _viewModel.StatusMessage = "プラグインへ送信しました。会話URLの保存が必要です。";
            }
            else
            {
                _viewModel.StatusMessage = result.Message;
            }

            var pendingRegistration = new GptCaseRegistration
            {
                SupportId = caseRecord.SupportNumber,
                Product = productName,
                TargetGptDisplayName = pluginName,
                ConversationUrl = result.ConversationUrl,
                RegistrationState = GptRegistrationStates.NeedsRelink,
            };
            _pendingPluginRegistrations[key] = pendingRegistration;
            if (caseCurrent)
            {
                SavePluginRegistration(caseRecord, pendingRegistration);
                LinkPluginConversation(caseRecord, productName, pluginName, result.ConversationUrl, _viewModel.StatusMessage);
            }
            else
            {
                MessageBox.Show(this, $"案件 {caseRecord.SupportNumber} の会話URLを保存するには、対象案件に戻って「プラグインに紐付け」を選んでください。",
                    "プラグイン引継ぎ", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        catch (Exception ex)
        {
            _logger.Error("プラグインへの案件引継ぎに失敗しました。", ex);
            MessageBox.Show(this, ex.Message, "プラグイン引継ぎ", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _isGptRegistrationInProgress = false;
            UpdateGptRegistrationUi();
        }
    }

    private bool IsPluginRegistrationCaseCurrent(CaseRecord caseRecord, string productName, string casePath) =>
        ReferenceEquals(_currentCase, caseRecord) &&
        string.Equals(_activeProduct?.Name, productName, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(caseRecord.FolderPath, casePath, StringComparison.OrdinalIgnoreCase);

    private void OnPluginConversationUrlAction(object sender, RoutedEventArgs e)
    {
        var caseRecord = _currentCase;
        var productName = _activeProduct?.Name?.Trim() ?? string.Empty;
        if (caseRecord is null || string.IsNullOrWhiteSpace(productName))
        {
            MessageBox.Show(this, "案件と製品を選択してください。", "プラグイン登録", MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        try
        {
            LinkPluginConversation(caseRecord, productName, GetPluginDisplayName(productName));
        }
        catch (Exception ex)
        {
            _logger.Error("プラグインチャットのURL登録に失敗しました。", ex);
            MessageBox.Show(this, ex.Message, "プラグイン登録", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private string GetPluginDisplayName(string productName) =>
        !string.IsNullOrWhiteSpace(_activeProduct?.PluginDisplayName)
            ? _activeProduct.PluginDisplayName.Trim()
            : string.IsNullOrWhiteSpace(_activeProduct?.GptTargetDisplayName)
                ? productName
                : _activeProduct.GptTargetDisplayName.Trim();

    private async void OnGptHandoffImportAction(object sender, RoutedEventArgs e)
    {
        var caseRecord = _currentCase;
        var productName = _activeProduct?.Name?.Trim() ?? string.Empty;
        if (caseRecord is null || !caseRecord.GptRegistration.IsRegistered ||
            !string.Equals(caseRecord.GptRegistration.SupportId, caseRecord.SupportNumber, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(caseRecord.GptRegistration.Product, productName, StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, "GPT引継ぎを取り込むには、GPT登録済みの対象案件を選択してください。", "GPT引継ぎ取込",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        string clipboardText;
        try
        {
            clipboardText = System.Windows.Clipboard.ContainsText()
                ? System.Windows.Clipboard.GetText()
                : string.Empty;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"クリップボードを読み取れませんでした: {ex.Message}", "GPT引継ぎ取込",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!GptHandoffParser.TryParseClipboard(clipboardText, out var snapshot, out var parseError))
        {
            MessageBox.Show(this,
                parseError + "\n\n旧GPTの通常の回答やメーカー回答は、「プラグインへ引継ぎ」のプレビューに追記できます。",
                "旧GPTの要約を取り込む", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var preview = new GptHandoffImportPreviewDialog(snapshot) { Owner = this };
        if (preview.ShowDialog() != true)
        {
            return;
        }

        var previous = caseRecord.GptRegistration.Clone();
        var result = await new GptHandoffImportService().ImportAsync(caseRecord, snapshot);
        if (result.Status is not (GptHandoffImportStatus.Imported or GptHandoffImportStatus.NoChange))
        {
            MessageBox.Show(this, result.Message, "GPT引継ぎ取込", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        caseRecord.GptRegistration.LastImportedHash = result.LastImportedHash;
        caseRecord.GptRegistration.LastImportedAt = result.LastImportedAt;
        caseRecord.GptRegistration.ImportVersion = result.ImportVersion;
        if (!_repository.TryUpdateCaseEntry(caseRecord))
        {
            caseRecord.GptRegistration = previous;
            MessageBox.Show(this,
                "引継ぎ履歴ファイルは保存しましたが、案件の登録情報を更新できませんでした。ステータスを再読込して確認してください。",
                "GPT引継ぎ取込", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _caseCache[caseRecord.FolderPath] = caseRecord;
        UpdateGptRegistrationUi();
        _viewModel.StatusMessage = result.Message;
        MessageBox.Show(this, result.Message, "GPT引継ぎ取込", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void LinkPluginConversation(CaseRecord caseRecord, string productName, string pluginName,
        string? capturedUrl = null, string? notice = null)
    {
        var initialUrl = GptConversationUrl.TryValidateConversation(capturedUrl, out var confirmedUrl)
            ? confirmedUrl : caseRecord.PluginRegistration.ConversationUrl;
        if (confirmedUrl.Length == 0)
        {
            try
            {
                if (System.Windows.Clipboard.ContainsText() &&
                    GptConversationUrl.TryValidateConversation(System.Windows.Clipboard.GetText(), out var clipboardUrl))
                {
                    initialUrl = clipboardUrl;
                }
            }
            catch (Exception)
            {
                // Clipboard access is optional; the user can paste the URL in the dialog.
            }
        }

        var dialog = new GptConversationLinkDialog(initialUrl,
            "プラグインチャットを紐付け", notice)
        {
            Owner = this,
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        var update = new PluginCaseRegistrationService().LinkConversation(
            caseRecord, productName, pluginName, dialog.ConversationUrl);
        if (update.Status != GptRegistrationUpdateStatus.Registered || update.Registration is null)
        {
            MessageBox.Show(this, update.Message, "プラグイン登録", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!SavePluginRegistration(caseRecord, update.Registration))
        {
            MessageBox.Show(this, "プラグイン登録情報を案件に保存できませんでした。", "プラグイン登録",
                MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        _pendingPluginRegistrations.Remove((productName, caseRecord.FolderPath));
        _viewModel.StatusMessage = update.Message;
    }

    private bool SavePluginRegistration(CaseRecord caseRecord, GptCaseRegistration registration)
    {
        var previous = caseRecord.PluginRegistration;
        caseRecord.PluginRegistration = registration;
        if (!_repository.TryUpdateCaseEntry(caseRecord))
        {
            caseRecord.PluginRegistration = previous;
            return false;
        }

        _caseCache[caseRecord.FolderPath] = caseRecord;
        UpdateGptRegistrationUi();
        return true;
    }

    private static void OpenChatGptUrl(string url) =>
        Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
}
