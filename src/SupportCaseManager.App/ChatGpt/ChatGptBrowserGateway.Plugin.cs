using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using WinForms = System.Windows.Forms;

namespace SupportCaseManager.App.ChatGpt;

public sealed partial class ChatGptBrowserGateway
{
    internal Task<GptConversationCreationResult> SendPluginHandoffAsync(
        string pluginName,
        string approvedBrief,
        string? conversationUrl,
        Func<Task<bool>> copyBriefForPaste,
        Func<Task<bool>> isCaseStillSelected) =>
        Task.Run(() => SendPluginHandoffCoreAsync(pluginName, approvedBrief, conversationUrl, copyBriefForPaste, isCaseStillSelected));

    private async Task<GptConversationCreationResult> SendPluginHandoffCoreAsync(
        string pluginName,
        string approvedBrief,
        string? conversationUrl,
        Func<Task<bool>> copyBriefForPaste,
        Func<Task<bool>> isCaseStillSelected)
    {
        var submissionAttempted = false;
        try
        {
            if (conversationUrl is not null && !GptConversationUrl.TryValidateConversation(conversationUrl, out _))
            {
                return PluginHandoffFailed("登録済みプラグイン会話のURLを確認できませんでした。");
            }

            var destination = new UriBuilder(conversationUrl ?? ChatGptUrl)
            {
                Fragment = $"support-handoff-{Guid.NewGuid():N}",
            }.Uri;
            using var process = Process.Start(new ProcessStartInfo { FileName = destination.AbsoluteUri, UseShellExecute = true });
            var tab = await WaitForPluginTabAsync(destination).ConfigureAwait(false);
            if (tab is null)
            {
                return PluginHandoffFailed("ChatGPTの登録用タブを確認できませんでした。");
            }

            var root = GetPluginDocument(tab);
            var composer = root is null ? null : FindPromptInput(root);
            if (composer is null || HasTemporaryChatEnabled(root!) ||
                !await FocusComposerAsync(composer, CancellationToken.None).ConfigureAwait(false) ||
                GetPluginDocument(tab) is null)
            {
                return PluginHandoffFailed("履歴に保存できるChatGPTの入力欄を確認できませんでした。");
            }

            // Select via the real mention menu so the plugin stays attached to the submitted message.
            var search = Regex.Match(pluginName, "^[a-zA-Z0-9]{1,40}").Value;
            WinForms.SendKeys.SendWait("^a{BACKSPACE}");
            WinForms.SendKeys.SendWait("@");
            if (search.Length > 0)
            {
                WinForms.SendKeys.SendWait(search);
            }
            var suggestion = await WaitForPluginSuggestionAsync(tab, pluginName).ConfigureAwait(false);
            if (suggestion is null)
            {
                return PluginHandoffFailed($"ChatGPTの候補から「{pluginName}」を特定できませんでした。");
            }

            if (!ClickPluginControl(tab, suggestion))
            {
                return PluginHandoffFailed($"ChatGPTで「{pluginName}」を選択できませんでした。");
            }

            var deadline = DateTime.UtcNow + SearchTimeout;
            do
            {
                root = GetPluginDocument(tab);
                composer = root is null ? null : FindPromptInput(root);
                if (composer is not null && HasSelectedPlugin(composer, pluginName))
                {
                    break;
                }

                composer = null;
                await Task.Delay(PollInterval).ConfigureAwait(false);
            }
            while (DateTime.UtcNow < deadline);

            if (composer is null || !await copyBriefForPaste().ConfigureAwait(false) ||
                !await FocusComposerAsync(composer, CancellationToken.None).ConfigureAwait(false) ||
                GetPluginDocument(tab) is null || !HasSelectedPlugin(composer, pluginName))
            {
                return PluginHandoffFailed("プラグインの選択または案件内容のコピーを確認できませんでした。");
            }

            WinForms.SendKeys.SendWait("{END}^v");

            var ready = await WaitForPluginSubmitAsync(tab, approvedBrief, pluginName).ConfigureAwait(false);
            if (ready is not null && !await isCaseStillSelected().ConfigureAwait(false))
            {
                return PluginHandoffFailed("送信前に対象案件の選択を確認できませんでした。");
            }

            root = GetPluginDocument(tab);
            composer = root is null ? null : FindPromptInput(root);
            if (ready is null || composer is null || !HasSelectedPlugin(composer, pluginName) ||
                !PluginComposerMatches(approvedBrief, pluginName, composer))
            {
                return PluginHandoffFailed("対象プラグインと送信内容を照合できませんでした。");
            }

            // Invocation can succeed on the page even when the accessibility call returns an error.
            submissionAttempted = true;
            if (ClickPluginControl(tab, ready))
            {
                var confirmedUrl = await WaitForPluginConversationUrlAsync(tab, conversationUrl, approvedBrief).ConfigureAwait(false);
                if (confirmedUrl is not null)
                {
                    return new GptConversationCreationResult(GptConversationCreationStatus.Succeeded, confirmedUrl, string.Empty);
                }
            }
        }
        catch (Exception ex)
        {
            logger.Warning($"Plugin handoff browser automation interrupted ({ex.GetType().Name}).");
            if (!submissionAttempted)
            {
                return PluginHandoffFailed("ブラウザーのプラグイン自動操作を完了できませんでした。");
            }
        }

        return new GptConversationCreationResult(GptConversationCreationStatus.SentButUrlUnavailable, string.Empty,
            "送信後の会話URLを確定できませんでした。ChatGPTで送信結果を確認してください。新しい会話が作成されていれば、そのURLを保存してください。");
    }

    private static GptConversationCreationResult PluginHandoffFailed(string message) =>
        new(GptConversationCreationStatus.Failed, string.Empty, $"{message} WPFから送信していません。");

    private static bool ClickPluginControl(PluginBrowserTab tab, AutomationElement button)
    {
        if (GetPluginDocument(tab) is null || !button.TryGetClickablePoint(out var point))
        {
            return false;
        }

        // The mention menu closes when focus is moved by UI Automation's Invoke pattern.
        // A pointer click follows the menu's normal browser event sequence.
        var buttonId = button.GetRuntimeId();
        var hit = AutomationElement.FromPoint(point);
        while (hit is not null && !buttonId.SequenceEqual(hit.GetRuntimeId()))
        {
            hit = TreeWalker.ControlViewWalker.GetParent(hit);
        }

        if (hit is null || GetPluginDocument(tab) is null || !SetCursorPos((int)point.X, (int)point.Y))
        {
            return false;
        }

        const uint mouseLeftDown = 0x0002;
        const uint mouseLeftUp = 0x0004;
        MouseInputEvent[] inputs =
        [
            new() { Mouse = new() { Flags = mouseLeftDown } },
            new() { Mouse = new() { Flags = mouseLeftUp } },
        ];
        return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<MouseInputEvent>()) == inputs.Length;
    }

    private sealed record PluginBrowserTab(AutomationElement Window, int[] TabId, Uri Destination);

    private static async Task<PluginBrowserTab?> WaitForPluginTabAsync(Uri destination)
    {
        var deadline = DateTime.UtcNow + ConversationTimeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var handle = GetForegroundWindow();
                if (handle != IntPtr.Zero)
                {
                    var window = AutomationElement.FromHandle(handle);
                    if (IsSupportedBrowser(window) && ReadBrowserUrl(window) is { } address &&
                        IsPluginDestination(destination, address, requireFragment: true) &&
                        FindPluginDocument(window, address) is { } root &&
                        FindPromptInput(root) is { } composer && composer.Current.IsEnabled &&
                        composer.Current.AutomationId != "pending-home-input" &&
                        FindSelectedBrowserTab(window, root) is { } selectedTab)
                    {
                        return new PluginBrowserTab(window, selectedTab.GetRuntimeId(), destination);
                    }
                }
            }
            catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or ArgumentException)
            {
                // Chromium can replace the accessibility tree while a new tab is loading.
            }

            await Task.Delay(PollInterval).ConfigureAwait(false);
        }

        return null;
    }

    private static AutomationElement? GetPluginDocument(PluginBrowserTab tab)
    {
        try
        {
            return ReadBrowserUrl(tab.Window) is { } address &&
                IsPluginDestination(tab.Destination, address, requireFragment: false)
                ? GetTrackedPluginDocument(tab, address) : null;
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException)
        {
            return null;
        }
    }

    private static AutomationElement? GetTrackedPluginDocument(PluginBrowserTab tab, Uri address, bool requireForeground = true)
    {
        if ((requireForeground && GetForegroundWindow() != new IntPtr(tab.Window.Current.NativeWindowHandle)) ||
            FindPluginDocument(tab.Window, address) is not { } root ||
            FindSelectedBrowserTab(tab.Window, root) is not { } selected ||
            !tab.TabId.SequenceEqual(selected.GetRuntimeId()))
        {
            return null;
        }

        return root;
    }

    private static AutomationElement? FindPluginDocument(AutomationElement window, Uri address)
    {
        return window.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document))
            .Cast<AutomationElement>()
            .FirstOrDefault(root => !root.Current.IsOffscreen && ReadDocumentUrl(root) is { } url &&
                IsPluginDestination(address, url, requireFragment: true) && FindPromptInput(root) is not null);
    }

    private static AutomationElement? FindSelectedBrowserTab(AutomationElement window, AutomationElement root)
    {
        if (root.Current.IsOffscreen)
        {
            return null;
        }

        AutomationElement? match = null;
        foreach (AutomationElement tab in window.FindAll(TreeScope.Descendants,
                     new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem)))
        {
            if (tab.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var pattern) &&
                pattern is SelectionItemPattern selection && selection.Current.IsSelected)
            {
                if (match is not null || !SelectedTabMatchesDocument(root.Current.Name, tab.Current.Name))
                {
                    return null;
                }

                match = tab;
            }
        }

        return match;
    }

    private static Uri? ReadBrowserUrl(AutomationElement window)
    {
        foreach (AutomationElement edit in window.FindAll(TreeScope.Descendants,
                     new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit)))
        {
            if (!edit.Current.IsOffscreen && IsBrowserChromeEdit(edit) &&
                TryReadValuePattern(edit, out var value) && ParsePluginBrowserUrl(value) is { } url)
            {
                return url;
            }
        }

        return null;
    }

    private static Uri? ReadDocumentUrl(AutomationElement root) =>
        TryReadValuePattern(root, out var value) ? ParsePluginBrowserUrl(value) : null;

    internal static Uri? ParsePluginBrowserUrl(string? value)
    {
        var text = value?.Trim();
        if (text is "chatgpt.com" || text?.StartsWith("chatgpt.com/", StringComparison.OrdinalIgnoreCase) == true)
        {
            text = "https://" + text;
        }

        return Uri.TryCreate(text, UriKind.Absolute, out var uri) &&
            uri.Scheme == Uri.UriSchemeHttps && uri.Host == "chatgpt.com" && uri.IsDefaultPort &&
            uri.UserInfo.Length == 0 && uri.Query.Length == 0 ? uri : null;
    }

    internal static bool IsPluginDestination(Uri expected, Uri actual, bool requireFragment) =>
        string.Equals(expected.GetLeftPart(UriPartial.Path).TrimEnd('/'),
            actual.GetLeftPart(UriPartial.Path).TrimEnd('/'), StringComparison.Ordinal) &&
        (actual.Fragment == expected.Fragment || (!requireFragment && actual.Fragment.Length == 0));

    private static bool HasTemporaryChatEnabled(AutomationElement root) =>
        root.FindFirst(TreeScope.Descendants,
            new OrCondition(
                new PropertyCondition(AutomationElement.NameProperty, "一時チャットをオフにする"),
                new PropertyCondition(AutomationElement.NameProperty, "Turn off temporary chat"))) is not null;

    private static async Task<AutomationElement?> WaitForPluginSuggestionAsync(PluginBrowserTab tab, string pluginName)
    {
        var deadline = DateTime.UtcNow + SearchTimeout;
        while (DateTime.UtcNow < deadline)
        {
            if (GetPluginDocument(tab) is { } root)
            {
                var matches = root.FindAll(TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button))
                    .Cast<AutomationElement>()
                    .Where(button => button.Current.IsEnabled && !button.Current.IsOffscreen &&
                        (button.Current.Name == pluginName ||
                         button.Current.Name.StartsWith(pluginName + " ", StringComparison.Ordinal)))
                    .Take(2).ToArray();
                if (matches.Length == 1)
                {
                    return matches[0];
                }
            }

            await Task.Delay(PollInterval).ConfigureAwait(false);
        }

        return null;
    }

    private static bool HasSelectedPlugin(AutomationElement composer, string pluginName) =>
        composer.FindFirst(TreeScope.Descendants,
            new AndCondition(new PropertyCondition(AutomationElement.NameProperty, pluginName),
                new OrCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Image),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text)))) is { } mention
        && !mention.Current.IsOffscreen;

    private static bool PluginComposerMatches(string brief, string pluginName, AutomationElement composer) =>
        (TryReadValuePattern(composer, out var value) && PluginReadBackMatches(brief, pluginName, value)) ||
        (TryReadTextPattern(composer, out var text) && PluginReadBackMatches(brief, pluginName, text));

    internal static bool PluginReadBackMatches(string brief, string pluginName, string text)
    {
        var sanitized = text.Replace("\uFFFC", string.Empty, StringComparison.Ordinal)
            .Replace("\u200B", string.Empty, StringComparison.Ordinal);
        return Matches(brief, sanitized) || Matches($"{pluginName} {brief}", sanitized);
    }

    private static async Task<AutomationElement?> WaitForPluginSubmitAsync(
        PluginBrowserTab tab, string brief, string pluginName)
    {
        var deadline = DateTime.UtcNow + SearchTimeout;
        while (DateTime.UtcNow < deadline)
        {
            if (GetPluginDocument(tab) is { } root && FindPromptInput(root) is { } composer &&
                HasSelectedPlugin(composer, pluginName) &&
                PluginComposerMatches(brief, pluginName, composer))
            {
                var buttons = root.FindAll(TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button))
                    .Cast<AutomationElement>()
                    .Where(button => button.Current.IsEnabled && !button.Current.IsOffscreen &&
                        (button.Current.AutomationId == SubmitButtonAutomationId ||
                         button.Current.Name is "送信" or "Send" or "Send prompt"))
                    .Take(2).ToArray();
                if (buttons.Length == 1)
                {
                    return buttons[0];
                }
            }

            await Task.Delay(PollInterval).ConfigureAwait(false);
        }

        return null;
    }

    private static async Task<string?> WaitForPluginConversationUrlAsync(
        PluginBrowserTab tab, string? initialUrl, string approvedBrief)
    {
        var normalizedBrief = NormalizePluginTranscript(approvedBrief);
        var proof = normalizedBrief[..Math.Min(180, normalizedBrief.Length)];
        var deadline = DateTime.UtcNow + ConversationTimeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                if (ReadBrowserUrl(tab.Window) is { } address &&
                    GetTrackedPluginDocument(tab, address, requireForeground: false) is { } root &&
                    ReadDocumentUrl(root) is { } document &&
                    TryConfirmPluginConversation(address, document, initialUrl, out var conversationUrl) &&
                    FindPromptInput(root) is { } composer &&
                    ComposerIsCleared(TryReadValuePattern(composer, out var value), value,
                        TryReadTextPattern(composer, out var text), text) &&
                    (initialUrl is not null || DocumentContainsPluginHandoff(root, proof)))
                {
                    return conversationUrl;
                }
            }
            catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException)
            {
                // The composer is replaced while ChatGPT starts the conversation.
            }

            await Task.Delay(PollInterval).ConfigureAwait(false);
        }

        return null;
    }

    private static bool DocumentContainsPluginHandoff(AutomationElement root, string proof)
    {
        if (TryReadTextPattern(root, out var text) && NormalizePluginTranscript(text).Contains(proof, StringComparison.Ordinal))
        {
            return true;
        }

        var visibleText = root.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text))
            .Cast<AutomationElement>().Select(node => node.Current.Name);
        return NormalizePluginTranscript(string.Join(' ', visibleText)).Contains(proof, StringComparison.Ordinal);
    }

    private static string NormalizePluginTranscript(string text) =>
        Regex.Replace(text.Normalize(NormalizationForm.FormC), @"[\s\u200B\uFFFC]+", string.Empty);

    internal static bool TryConfirmPluginConversation(Uri address, Uri document, string? initialUrl, out string url)
    {
        url = string.Empty;
        if (!GptConversationUrl.TryValidateConversation(address.GetLeftPart(UriPartial.Path), out var candidate) ||
            !DocumentConversationMatches(candidate, document.GetLeftPart(UriPartial.Path)) ||
            (initialUrl is null ? !address.AbsolutePath.StartsWith("/c/", StringComparison.Ordinal)
                : !GptConversationUrl.ReferToSameConversation(initialUrl, candidate)))
        {
            return false;
        }

        url = candidate;
        return true;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern uint SendInput(uint count, MouseInputEvent[] inputs, int size);

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInputEvent
    {
        public uint Type;
        public MouseInput Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int X;
        public int Y;
        public uint Data;
        public uint Flags;
        public uint Time;
        public UIntPtr ExtraInfo;
    }
}
