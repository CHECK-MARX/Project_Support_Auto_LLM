using SupportCaseManager.App.Outlook;

namespace SupportCaseManager.App.Tests;

public sealed class OutlookIncomingNotificationsTests
{
    private static readonly DateTime Started = new(2026, 12, 1, 9, 0, 0);
    private static readonly OutlookCaseKey First = new("Checkmarx", "00019709", "first");
    private static readonly OutlookCaseKey Second = new("Checkmarx", "00019727", "second");
    private static readonly OutlookCaseContacts Contacts = new(
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "customer@example.com" },
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "maker@example.com" });

    [Fact]
    public void OnlyNewHumanInboundTriggersNotification()
    {
        var notifications = new OutlookIncomingNotifications();
        var human = Candidate(First, 3, inbound: true, "customer@example.com");
        Assert.False(Add(notifications, First, human));
        notifications.SetEnabled(true, Started);

        Assert.False(Add(notifications, First,
            Candidate(First, -1, inbound: true, "customer@example.com"),
            Candidate(First, 1, inbound: false, "maker@example.com"),
            Candidate(First, 2, inbound: true, "maker@example.com") with { IsAutomaticResponse = true },
            Candidate(First, 2, inbound: true, "maker@example.com") with { IsSystemNotification = true },
            Candidate(First, 2, inbound: true, "unknown@example.net")));

        Assert.True(Add(notifications, First, human));
        Assert.Equal(OutlookIncomingParty.Customer, Assert.Single(notifications.GetPending()).Parties);
        notifications.SetEnabled(false, Started.AddMinutes(4));
        Assert.Empty(notifications.GetPending());
        Assert.False(Add(notifications, First, human));
        notifications.SetEnabled(true, Started.AddMinutes(5));
        Assert.False(Add(notifications, First, human));
    }

    [Fact]
    public void ArrivalsAccumulateUntilDismissedAndFolderRenamesDoNotNotifyAgain()
    {
        var notifications = new OutlookIncomingNotifications();
        notifications.SetEnabled(true, Started);
        var customer = Candidate(First, 1, inbound: true, "customer@example.com");
        var manufacturer = Candidate(First, 2, inbound: true, "maker@example.com");
        var second = Candidate(Second, 3, inbound: true, "maker@example.com");

        Assert.True(Add(notifications, First, customer));
        Assert.True(Add(notifications, First, customer, manufacturer));
        Assert.True(Add(notifications, Second, second));
        var pending = notifications.GetPending();
        Assert.Equal([Second, First], pending.Select(notice => notice.Key));
        Assert.Equal(OutlookIncomingParty.Customer | OutlookIncomingParty.Manufacturer, pending[1].Parties);

        notifications.Dismiss();
        Assert.False(Add(notifications, First with { FolderPath = "renamed" }, customer, manufacturer));
        Assert.False(Add(notifications, Second, second));
        Assert.Empty(notifications.GetPending());
        Assert.True(Add(notifications, Second, Candidate(Second, 4, inbound: true, "customer@example.com")));
        Assert.Equal(Second, Assert.Single(notifications.GetPending()).Key);
    }

    private static bool Add(OutlookIncomingNotifications notifications, OutlookCaseKey key, params OutlookMailCandidate[] candidates) =>
        notifications.AddNew(new Dictionary<OutlookCaseKey, OutlookCaseMailStatus>
        {
            [key] = OutlookCaseMailClassifier.Build(key, Contacts, candidates, Started),
        });

    private static OutlookMailCandidate Candidate(OutlookCaseKey key, int minutes, bool inbound, string address) =>
        new(new OutlookMailReference($"{key.SupportId}-{minutes}-{address}", "store", Started.AddMinutes(minutes),
            key.SupportId, inbound ? address : string.Empty, inbound ? string.Empty : address, key.SupportId, inbound),
            inbound, [address]);
}
