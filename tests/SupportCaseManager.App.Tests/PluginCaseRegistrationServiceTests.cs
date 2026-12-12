using SupportCaseManager.App.ChatGpt;
using SupportCaseManager.Core.Cases;

namespace SupportCaseManager.App.Tests;

public sealed class PluginCaseRegistrationServiceTests
{
    [Fact]
    public void LinkConversation_DoesNotRequireLegacyGptRegistration()
    {
        var record = NewCase();
        var result = new PluginCaseRegistrationService().LinkConversation(record, "Checkmarx",
            "Vulnerability Scanner Assistant", "https://chatgpt.com/c/new-case");

        Assert.Equal(GptRegistrationUpdateStatus.Registered, result.Status);
        Assert.True(PluginCaseRegistrationService.IsForCase(result.Registration!, record, "Checkmarx"));
        Assert.Equal(GptRegistrationStates.Unregistered, record.GptRegistration.RegistrationState);
    }

    [Fact]
    public void LinkConversation_PreservesLegacyGptRegistration()
    {
        var record = NewCase();
        record.GptRegistration = new GptCaseRegistration
        {
            SupportId = record.SupportNumber,
            Product = "Checkmarx",
            ConversationUrl = "https://chatgpt.com/c/legacy-chat",
            RegistrationState = GptRegistrationStates.Registered,
        };

        var result = new PluginCaseRegistrationService().LinkConversation(record, "Checkmarx",
            "Vulnerability Scanner Assistant", "https://chatgpt.com/c/plugin-chat");

        Assert.Equal(GptRegistrationUpdateStatus.Registered, result.Status);
        Assert.Equal("https://chatgpt.com/c/plugin-chat", result.Registration?.ConversationUrl);
        Assert.Equal(GptRegistrationLinkModes.PluginChatLinked, result.Registration?.LinkMode);
        Assert.Equal("https://chatgpt.com/c/legacy-chat", record.GptRegistration.ConversationUrl);

        record.PluginRegistration = result.Registration!;
        var restored = record.ToDto().ToRecord();
        Assert.Equal("https://chatgpt.com/c/plugin-chat", restored.PluginRegistration.ConversationUrl);
        Assert.Equal("https://chatgpt.com/c/legacy-chat", restored.GptRegistration.ConversationUrl);
    }

    [Fact]
    public void LinkConversation_RejectsUnsafeUrl()
    {
        var result = new PluginCaseRegistrationService().LinkConversation(NewCase(), "Checkmarx",
            "Vulnerability Scanner Assistant", "https://example.com/c/wrong");

        Assert.Equal(GptRegistrationUpdateStatus.Failed, result.Status);
        Assert.Null(result.Registration);
    }

    [Fact]
    public void LinkConversation_BlocksOtherCaseIdentity()
    {
        var record = NewCase();
        record.PluginRegistration = new GptCaseRegistration
        {
            SupportId = "00019999",
            Product = "Checkmarx",
            RegistrationState = GptRegistrationStates.Registered,
        };

        var result = new PluginCaseRegistrationService().LinkConversation(record, "Checkmarx",
            "Vulnerability Scanner Assistant", "https://chatgpt.com/c/plugin-chat");

        Assert.Equal(GptRegistrationUpdateStatus.Blocked, result.Status);
        Assert.Null(result.Registration);
    }

    [Fact]
    public void LinkConversation_RejectsLegacyGptChatAsPluginChat()
    {
        var record = NewCase();
        record.GptRegistration.ConversationUrl = "https://chatgpt.com/c/legacy-chat";

        var result = new PluginCaseRegistrationService().LinkConversation(record, "Checkmarx",
            "Vulnerability Scanner Assistant", "https://chatgpt.com/c/legacy-chat");

        Assert.Equal(GptRegistrationUpdateStatus.Failed, result.Status);
    }

    [Fact]
    public void IsForCase_RejectsOtherCaseAndLegacyRegistration()
    {
        var record = NewCase();
        var registration = new PluginCaseRegistrationService().LinkConversation(record, "Checkmarx",
            "Vulnerability Scanner Assistant", "https://chatgpt.com/c/plugin-chat").Registration!;

        Assert.True(PluginCaseRegistrationService.IsForCase(registration, record, "Checkmarx"));
        Assert.False(PluginCaseRegistrationService.IsForCase(registration, record, "Klocwork"));
        registration.SupportId = "00019999";
        Assert.False(PluginCaseRegistrationService.IsForCase(registration, record, "Checkmarx"));
        registration.SupportId = record.SupportNumber;
        registration.LinkMode = GptRegistrationLinkModes.ExistingChatLinked;
        Assert.False(PluginCaseRegistrationService.IsForCase(registration, record, "Checkmarx"));
    }

    [Theory]
    [InlineData("chatgpt.com/#support-handoff-current", true, true)]
    [InlineData("https://chatgpt.com/", true, false)]
    [InlineData("https://chatgpt.com/", false, true)]
    [InlineData("https://chatgpt.com/#support-handoff-other", false, false)]
    [InlineData("https://chatgpt.com/c/other-chat", false, false)]
    [InlineData("https://chatgpt.com.example.com/#support-handoff-current", true, false)]
    [InlineData("https://chatgpt.com/?temporary-chat=true#support-handoff-current", true, false)]
    public void PluginDestination_RequiresTheExpectedChatGptTab(string observed, bool requireFragment, bool expected)
    {
        var destination = new Uri("https://chatgpt.com/#support-handoff-current");
        var actual = ChatGptBrowserGateway.ParsePluginBrowserUrl(observed);
        Assert.Equal(expected, actual is not null &&
            ChatGptBrowserGateway.IsPluginDestination(destination, actual, requireFragment));
    }

    [Theory]
    [InlineData("https://chatgpt.com/c/new-chat", "https://chatgpt.com/c/new-chat", null, true)]
    [InlineData("https://chatgpt.com/c/new-chat", "https://chatgpt.com/c/other-chat", null, false)]
    [InlineData("https://chatgpt.com/g/g-legacy/c/old-chat", "https://chatgpt.com/c/old-chat", null, false)]
    [InlineData("https://chatgpt.com/c/getting-started", "https://chatgpt.com/c/getting-started", "https://chatgpt.com/c/linked", false)]
    [InlineData("https://chatgpt.com/c/linked#support-handoff-current", "https://chatgpt.com/c/linked", "https://chatgpt.com/c/linked", true)]
    public void PluginConversationConfirmation_RequiresMatchingDocumentAndExpectedRoute(
        string address, string documentUrl, string? linkedUrl, bool expected)
    {
        Assert.Equal(expected, ChatGptBrowserGateway.TryConfirmPluginConversation(
            new Uri(address), new Uri(documentUrl), linkedUrl, out _));
    }

    [Theory]
    [InlineData("Checkmarx Plugin Support ID：00018303\nCurrent status", true)]
    [InlineData("Support ID：00018303\nCurrent status", true)]
    [InlineData("Other Plugin Support ID：00018303\nCurrent status", false)]
    [InlineData("Checkmarx Plugin Support ID：00018304\nCurrent status", false)]
    [InlineData("Checkmarx Plugin Old draft Support ID：00018303\nCurrent status", false)]
    public void PluginReadBack_RejectsDifferentCaseAndUnexpectedDraft(string actual, bool expected)
    {
        Assert.Equal(expected, ChatGptBrowserGateway.PluginReadBackMatches(
            "Support ID：00018303\r\nCurrent status", "Checkmarx Plugin", actual));
    }

    private static CaseRecord NewCase() => new("Company", "00018303", "調査中", "20261112",
        "20261112(Company_00018303)", @"C:\Cases\20261112(Company_00018303)",
        "2026-11-12T00:00:00Z");
}
