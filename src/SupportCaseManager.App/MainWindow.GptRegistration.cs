using System.IO;
using System.Windows;
using System.Windows.Input;
using SupportCaseManager.App.ChatGpt;
using SupportCaseManager.App.Dialogs;
using SupportCaseManager.Core.Cases;
using SupportCaseManager.Core.Compatibility;
using SupportCaseManager.Core.Notes;
using MessageBox = System.Windows.MessageBox;

namespace SupportCaseManager.App;

public partial class MainWindow
{
    private async Task<bool> TryHandleRegisteredGptDoubleClickAsync()
    {
        var registration = _currentCase?.GptRegistration;
        if (_currentCase is null || registration is null ||
            string.Equals(registration.RegistrationState, GptRegistrationStates.Unregistered, StringComparison.Ordinal))
        {
            return false;
        }

        if (registration.IsRegistered &&
            GptConversationUrl.TryValidateConversation(registration.ConversationUrl, out _))
        {
            await OpenRegisteredGptAsync(registration);
            return true;
        }

        MessageBox.Show(
            this,
            "「再登録」から、既存のGPT案件チャットのURLを入力してください。",
            "GPT登録情報",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
        return true;
    }

    private async void OnGptRegistrationAction(object sender, RoutedEventArgs e)
    {
        if (_isGptRegistrationInProgress)
        {
            return;
        }

        _isGptRegistrationInProgress = true;
        UpdateGptRegistrationUi();
        try
        {
            await HandleGptRegistrationActionAsync();
        }
        catch (Exception ex)
        {
            _logger.Error("GPT案件登録処理に失敗しました。", ex);
            _viewModel.StatusMessage = "GPT案件登録処理に失敗しました。";
            MessageBox.Show(
                this,
                "GPT案件登録処理を完了できませんでした。案件情報は変更していません。",
                "GPT登録",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            _isGptRegistrationInProgress = false;
            UpdateGptRegistrationUi();
        }
    }

    private async Task HandleGptRegistrationActionAsync()
    {
        var currentCase = _currentCase;
        var currentProduct = _activeProduct?.Name?.Trim();
        if (currentCase is not null && currentCase.GptRegistration.IsRegistered &&
            GptConversationUrl.TryValidateConversation(currentCase.GptRegistration.ConversationUrl, out _))
        {
            var registration = currentCase.GptRegistration;
            if (!string.Equals(registration.SupportId, currentCase.SupportNumber, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(registration.Product, currentProduct, StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(this, "保存済みGPT登録情報と現在の案件・製品が一致しません。",
                    "GPT登録情報", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            await OpenRegisteredGptAsync(registration);
            return;
        }

        if (TryGetGptRegistrationContext(out var caseRecord, out var productName, out var target))
        {
            PromptRelink(caseRecord, productName, target);
        }
    }

    private bool TryGetGptRegistrationContext(
        out CaseRecord caseRecord,
        out string productName,
        out ProductGptTarget target)
    {
        caseRecord = _currentCase!;
        productName = _activeProduct?.Name?.Trim() ?? string.Empty;
        target = new ProductGptTarget(string.Empty, string.Empty, string.Empty);
        if (_currentCase is null)
        {
            MessageBox.Show(this, "案件を選択してください。", "GPT登録", MessageBoxButton.OK, MessageBoxImage.Information);
            return false;
        }

        caseRecord = _currentCase;
        if (string.IsNullOrWhiteSpace(caseRecord.SupportNumber))
        {
            MessageBox.Show(this, "Support IDがありません。", "GPT登録", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        if (string.IsNullOrWhiteSpace(productName))
        {
            MessageBox.Show(this, "製品が設定されていません。", "GPT登録", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        if (!TryNormalizeCaseFolder(caseRecord.FolderPath, GetConfiguredCaseRoots(), out _))
        {
            MessageBox.Show(this, "案件フォルダを安全に確認できません。", "GPT登録", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        if (!_productGptTargetResolver.TryResolve(_activeProduct, out target, out var error))
        {
            MessageBox.Show(this, error, "GPT登録", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        return true;
    }

    private async Task OpenRegisteredGptAsync(GptCaseRegistration registration)
    {
        try
        {
            if (!GptConversationUrl.TryValidateConversation(registration.ConversationUrl, out var conversationUrl))
            {
                return;
            }

            await _gptCaseRegistrationService.OpenAsync(conversationUrl);
            _viewModel.StatusMessage = "登録済みGPT案件チャットをブラウザーに渡しました。";
        }
        catch (Exception ex)
        {
            _logger.Error("登録済みGPTチャットを開けませんでした。", ex);
            MessageBox.Show(
                this,
                "登録済みGPTチャットを開けませんでした。「その他」からGPT会話URLを入力し直せます。",
                "GPT登録情報",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void PromptRelink(
        CaseRecord caseRecord,
        string productName,
        ProductGptTarget target,
        string? notice = null,
        string? suggestedUrl = null)
    {
        var initialUrl = GptConversationUrl.TryValidateConversation(
            suggestedUrl ?? caseRecord.GptRegistration.ConversationUrl, out var validUrl) ? validUrl : string.Empty;
        var dialog = new GptConversationLinkDialog(initialUrl, "GPT会話URLを登録", notice)
        {
            Owner = this,
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        var update = _gptCaseRegistrationService.LinkExisting(
            caseRecord,
            productName,
            target,
            dialog.ConversationUrl);
        if (update.Status != GptRegistrationUpdateStatus.Registered || update.Registration is null)
        {
            MessageBox.Show(this, update.Message, "GPT紐付け", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!SaveGptRegistration(caseRecord, update.Registration))
        {
            MessageBox.Show(this, "GPT登録情報を案件metadataへ保存できませんでした。", "GPT紐付け", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        _viewModel.StatusMessage = update.Message;
    }

    private void OnGptConversationUrlChange(object sender, RoutedEventArgs e)
    {
        if (!_isGptRegistrationInProgress &&
            TryGetGptRegistrationContext(out var caseRecord, out var productName, out var target))
        {
            PromptRelink(caseRecord, productName, target);
        }
    }

    private void OnChatActions(object sender, RoutedEventArgs e)
    {
        if (ChatActionsButton.ContextMenu is { } menu)
        {
            menu.PlacementTarget = ChatActionsButton;
            menu.IsOpen = true;
        }
    }

    private bool SaveGptRegistration(CaseRecord caseRecord, GptCaseRegistration registration)
    {
        var previous = caseRecord.GptRegistration.Clone();
        caseRecord.GptRegistration = registration.Clone();
        if (!_repository.TryUpdateCaseEntry(caseRecord))
        {
            caseRecord.GptRegistration = previous;
            UpdateGptRegistrationUi();
            return false;
        }

        _caseCache[caseRecord.FolderPath] = caseRecord;
        UpdateGptRegistrationUi();
        return true;
    }

    private string BuildGptHandoffBrief(
        CaseRecord caseRecord,
        string productName,
        bool includeImportedGptHandoff = false)
    {
        if (!TryNormalizeCaseFolder(caseRecord.FolderPath, GetConfiguredCaseRoots(), out var caseFolder))
        {
            throw new InvalidOperationException("案件フォルダを安全に読み込めません。");
        }

        var notes = NoteDefinitions.All.ToDictionary(
            definition => definition.Key,
            definition => ReadExistingCaseNote(caseFolder, definition, caseRecord.SupportNumber),
            StringComparer.Ordinal);
        var relatedFiles = EnumerateRelatedFileNames(caseFolder, caseRecord.SupportNumber);
        var importedGptHandoff = includeImportedGptHandoff
            ? ReadImportedGptHandoff(caseFolder, caseRecord.SupportNumber)
            : null;
        return _gptHandoffBriefBuilder.Build(new GptCaseHandoffSource(
            caseRecord,
            productName,
            notes.GetValueOrDefault("consult", string.Empty),
            notes.GetValueOrDefault("reply", string.Empty),
            notes.GetValueOrDefault("vendor", string.Empty),
            relatedFiles,
            importedGptHandoff));
    }

    private static GptHandoffSnapshot? ReadImportedGptHandoff(string caseFolder, string supportNumber)
    {
        var supportId = CaseNaming.FormatSupportNumber(supportNumber);
        if (string.IsNullOrWhiteSpace(supportId) || supportId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new InvalidDataException("Support IDからGPT引継ぎ情報の保存先を作成できません。");
        }

        var root = Path.GetFullPath(caseFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var candidate = Path.GetFullPath(Path.Combine(root, $"GPT連携内容_{supportId}.txt"));
        if (!string.Equals(Path.GetDirectoryName(candidate), root, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("GPT引継ぎ情報の保存先が案件フォルダ外です。");
        }

        if (!File.Exists(candidate))
        {
            return null;
        }

        var content = File.ReadAllText(candidate, EncodingPolicy.Utf8NoBom);
        if (!GptHandoffParser.TryBuildEffectiveSnapshot(content, out var snapshot, out var validEntryCount) ||
            validEntryCount == 0)
        {
            throw new InvalidDataException(
                "案件フォルダのGPT引継ぎ情報を読み取れません。WPFで内容を再取り込みしてから、プラグインへ送ってください。");
        }

        return snapshot;
    }

    private static string ReadExistingCaseNote(
        string caseFolder,
        NoteDefinition definition,
        string supportNumber)
    {
        foreach (var fileName in definition.CandidateFileNames(supportNumber))
        {
            var path = Path.Combine(caseFolder, fileName);
            if (File.Exists(path))
            {
                return EncodingPolicy.DecodeNoteText(File.ReadAllBytes(path));
            }
        }

        return string.Empty;
    }

    private static IReadOnlyList<string> EnumerateRelatedFileNames(string caseFolder, string supportNumber)
    {
        try
        {
            var noteNames = NoteDefinitions.All
                .SelectMany(definition => definition.CandidateFileNames(supportNumber))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            return Directory.EnumerateFiles(caseFolder, "*", SearchOption.AllDirectories)
                .Select(path => Path.GetFileName(path) ?? string.Empty)
                .Where(name => !string.IsNullOrWhiteSpace(name)
                    && !noteNames.Contains(name)
                    && !name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)
                    && !name.EndsWith(".log", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase)
                .Take(20)
                .ToList();
        }
        catch
        {
            return [];
        }
    }

    private void UpdateGptRegistrationUi()
    {
        if (GptRegistrationStatusText is null || GptRegistrationButton is null)
        {
            return;
        }

        var registration = _currentCase?.GptRegistration;
        var state = registration?.RegistrationState ?? GptRegistrationStates.Unregistered;
        if (state == GptRegistrationStates.Registered &&
            !GptConversationUrl.TryValidateConversation(registration?.ConversationUrl, out _))
        {
            state = GptRegistrationStates.NeedsRelink;
        }

        GptRegistrationStatusText.Text = state switch
        {
            GptRegistrationStates.Registered => "登録済み",
            GptRegistrationStates.NeedsRelink => "URL未設定",
            _ => "未登録",
        };
        GptRegistrationButton.Content = state switch
        {
            GptRegistrationStates.Registered => "GPTを開く",
            GptRegistrationStates.NeedsRelink => "再登録",
            _ => "GPTを開く",
        };
        GptRegistrationButton.Visibility = state == GptRegistrationStates.Unregistered
            ? Visibility.Collapsed : Visibility.Visible;
        GptRegistrationButton.IsEnabled = _currentCase is not null && !_isGptRegistrationInProgress;
        if (ChatActionsButton is not null)
        {
            ChatActionsButton.IsEnabled = _currentCase is not null && !_isGptRegistrationInProgress;
        }
        if (GptHandoffImportMenuItem is not null)
        {
            GptHandoffImportMenuItem.IsEnabled = registration?.IsRegistered == true && !_isGptRegistrationInProgress;
        }

        if (PluginRegistrationStatusText is not null && PluginRegistrationButton is not null)
        {
            var pluginRegistration = _currentCase?.PluginRegistration;
            var pluginRegistered = _currentCase is not null && _activeProduct is not null &&
                PluginCaseRegistrationService.IsForCase(pluginRegistration!, _currentCase, _activeProduct.Name) &&
                GptConversationUrl.TryValidateConversation(pluginRegistration!.ConversationUrl, out _);
            var pending = _currentCase is not null && _activeProduct is not null &&
                (_pendingPluginRegistrations.ContainsKey((_activeProduct.Name.Trim(), _currentCase.FolderPath)) ||
                 pluginRegistration?.RegistrationState == GptRegistrationStates.NeedsRelink);
            PluginRegistrationStatusText.Text = pluginRegistered ? "URL保存済み"
                : pending || pluginRegistration?.IsRegistered == true ? "URL要確認" : "未登録";
            PluginRegistrationButton.Content = pluginRegistered ? "プラグインを開く"
                : pending ? "プラグインに紐付け"
                : registration?.IsRegistered == true ? "プラグインへ引継ぎ" : "プラグインへ登録";
            PluginRegistrationButton.IsEnabled = _currentCase is not null && !_isGptRegistrationInProgress;
            if (PluginHandoffMenuItem is not null)
            {
                PluginHandoffMenuItem.IsEnabled = _currentCase is not null && _activeProduct is not null &&
                    !_isGptRegistrationInProgress;
            }
        }
    }

}
