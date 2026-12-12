namespace SupportCaseManager.App.Outlook;

[Flags]
internal enum OutlookIncomingParty
{
    Customer = 1,
    Manufacturer = 2,
}

internal sealed record OutlookIncomingNotice(OutlookCaseKey Key, DateTime ReceivedAt, OutlookIncomingParty Parties)
{
    public string DisplayText => $"{Key.Product}  {Key.SupportId}  /  {ReceivedAt:MM/dd HH:mm}  {Parties switch
    {
        OutlookIncomingParty.Customer => "お客様",
        OutlookIncomingParty.Manufacturer => "メーカー",
        _ => "お客様・メーカー",
    }}";
}

internal sealed class OutlookIncomingNotifications
{
    private DateTime? enabledAt;
    private readonly Dictionary<(string Product, string SupportId, OutlookIncomingParty Party), DateTime> seen = new();
    private readonly Dictionary<(string Product, string SupportId), OutlookIncomingNotice> pending = new();

    public bool IsEnabled => enabledAt.HasValue;

    public void SetEnabled(bool enabled, DateTime now)
    {
        enabledAt = enabled ? now : null;
        seen.Clear();
        pending.Clear();
    }

    public bool AddNew(IReadOnlyDictionary<OutlookCaseKey, OutlookCaseMailStatus> statuses)
    {
        if (enabledAt is not { } since) return false;

        var changed = false;
        foreach (var (key, status) in statuses)
        {
            if (key.NormalizedSupportId.Length == 0 || status.WorkflowState == "UNAVAILABLE") continue;

            // These two references are classified human inbound mail. The
            // automatic response, unclassified mail and outbound fields are excluded.
            Add(key, status.LatestCustomerInbound, OutlookIncomingParty.Customer);
            Add(key, status.LatestManufacturerInbound, OutlookIncomingParty.Manufacturer);
        }
        return changed;

        void Add(OutlookCaseKey key, OutlookMailReference? mail, OutlookIncomingParty party)
        {
            if (mail is not { IsInbound: true } || mail.IsRelayedOutbound || mail.Time <= since) return;

            // Folder renames do not make an already seen message new.
            var product = key.Product.ToUpperInvariant();
            var supportId = key.NormalizedSupportId;
            var source = (product, supportId, party);
            if (seen.TryGetValue(source, out var previous) && mail.Time <= previous) return;

            seen[source] = mail.Time;
            var caseId = (product, supportId);
            pending[caseId] = pending.TryGetValue(caseId, out var notice)
                ? new(key, mail.Time > notice.ReceivedAt ? mail.Time : notice.ReceivedAt, notice.Parties | party)
                : new(key, mail.Time, party);
            changed = true;
        }
    }

    public IReadOnlyList<OutlookIncomingNotice> GetPending() =>
        pending.Values.OrderByDescending(notice => notice.ReceivedAt).ToArray();

    public void Dismiss() => pending.Clear();
}
