using SupportCaseManager.Core.Cases;

namespace SupportCaseManager.App.ChatGpt;

/// <summary>
/// Stores a ChatGPT conversation that the user created with the selected plugin.
/// The WPF app cannot infer plugin selection from a conversation URL.
/// </summary>
public sealed class PluginCaseRegistrationService
{
    public static bool IsForCase(GptCaseRegistration registration, CaseRecord caseRecord, string productName) =>
        registration.IsRegistered &&
        string.Equals(registration.SupportId, caseRecord.SupportNumber, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(registration.Product, productName.Trim(), StringComparison.OrdinalIgnoreCase) &&
        string.Equals(registration.LinkMode, GptRegistrationLinkModes.PluginChatLinked, StringComparison.Ordinal);

    public GptRegistrationUpdate LinkConversation(
        CaseRecord caseRecord,
        string productName,
        string pluginName,
        string conversationUrl)
    {
        ArgumentNullException.ThrowIfNull(caseRecord);
        if (string.IsNullOrWhiteSpace(caseRecord.SupportNumber) ||
            string.IsNullOrWhiteSpace(productName) ||
            string.IsNullOrWhiteSpace(pluginName))
        {
            return new GptRegistrationUpdate(GptRegistrationUpdateStatus.Failed, null,
                "案件・製品・プラグイン名を確認できません。");
        }

        if (!GptConversationUrl.TryValidateConversation(conversationUrl, out var normalizedUrl))
        {
            return new GptRegistrationUpdate(GptRegistrationUpdateStatus.Failed, null,
                GptConversationUrl.InputHelp);
        }

        if (GptConversationUrl.ReferToSameConversation(normalizedUrl, caseRecord.GptRegistration.ConversationUrl))
        {
            return new GptRegistrationUpdate(GptRegistrationUpdateStatus.Failed, null,
                "旧GPTと同じ会話URLです。プラグインを選択して作成した新しい会話を指定してください。");
        }

        var existing = caseRecord.PluginRegistration;
        if (existing.IsRegistered &&
            (!string.Equals(existing.SupportId, caseRecord.SupportNumber, StringComparison.OrdinalIgnoreCase) ||
             !string.Equals(existing.Product, productName, StringComparison.OrdinalIgnoreCase)))
        {
            return new GptRegistrationUpdate(GptRegistrationUpdateStatus.Blocked, null,
                "別案件または別製品のプラグイン登録情報は上書きできません。");
        }

        var registration = new GptCaseRegistration
        {
            SupportId = caseRecord.SupportNumber,
            Product = productName.Trim(),
            TargetGptKey = $"plugin:{productName.Trim()}",
            TargetGptDisplayName = pluginName.Trim(),
            ConversationUrl = normalizedUrl,
            RegisteredAt = DateTimeOffset.Now.ToString("O"),
            LinkMode = GptRegistrationLinkModes.PluginChatLinked,
            RegistrationState = GptRegistrationStates.Registered,
        };
        return new GptRegistrationUpdate(GptRegistrationUpdateStatus.Registered, registration,
            "プラグインを選択したChatGPT会話を案件に紐付けました。");
    }
}
