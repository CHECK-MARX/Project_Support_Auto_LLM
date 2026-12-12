using System.Security.Cryptography;
using System.Text;

namespace SupportCaseManager.App.Outlook;

public sealed record OutlookPendingWork(
    DateTime? CustomerReceivedAt = null,
    DateTime? ManufacturerReceivedAt = null,
    DateTime? UnclassifiedReceivedAt = null);

internal sealed record OutlookBacklogEntry(
    OutlookCaseKey Key,
    string Company,
    DateTime? ReceivedAt,
    string Action,
    bool IsPrevious)
{
    public string DisplayAction => IsPrevious ? Action + "（前回確認）" : Action;
    public string ReviewKeys { get; init; } = string.Empty;
    public bool IsInactive { get; init; }
    public bool IsCaseStatusOnly { get; init; }
    public string CaseStatus { get; init; } = string.Empty;
    public bool CanReview => IsInactive || ReviewKeys.Length > 0;

    public static OutlookBacklogEntry? FromStatus(
        OutlookCaseKey key, string company, OutlookCaseMailStatus status, IReadOnlySet<string>? reviewed = null)
    {
        if (status.WorkflowState == "UNAVAILABLE" || status.PendingWork is not { } work) return null;
        var actions = new[]
        {
            (Mail: At(work.CustomerReceivedAt, status.LatestCustomerInbound), Text: "お客様未返信"),
            (Mail: At(work.ManufacturerReceivedAt, status.Primary.IsInformational ? status.Secondary.Mail : status.LatestManufacturerInbound), Text: "メーカー回答・要確認"),
            (Mail: At(work.UnclassifiedReceivedAt, status.LatestUnclassified), Text: "受信元・要確認"),
        }.Where(action => action.Mail is not null)
            .Select(action => (At: action.Mail!.Time, action.Text, ReviewKey: OutlookMailReview.GetKey(key, action.Mail)))
            .Where(action => reviewed?.Contains(action.ReviewKey) != true)
            .OrderBy(action => action.At).ToArray();

        return actions.Length == 0 ? null : new(key, company, actions[0].At,
            string.Join(" / ", actions.Select(action => action.Text)), status.RefreshError.Length > 0)
        {
            ReviewKeys = string.Join(',', actions.Select(action => action.ReviewKey)),
        };
    }

    private static OutlookMailReference? At(DateTime? time, OutlookMailReference? mail) =>
        mail is { IsInbound: true } && mail.Time == time ? mail : null;

    public static OutlookBacklogEntry? IncludeInactivity(
        OutlookBacklogEntry? pending, OutlookCaseKey key, string company, OutlookCaseMailStatus status,
        DateTime? createdAt, int inactiveDays, DateTime now, DateTime? reviewedAt = null)
    {
        if (inactiveDays <= 0 || status.WorkflowState == "UNAVAILABLE" ||
            status.CheckedAtUtc is null || status.RefreshError.Length > 0)
            return pending;

        var latest = LastContactAt(status);
        if ((latest ?? createdAt) is not { } activityAt) return pending;
        var since = reviewedAt is { } reviewTime && reviewTime > activityAt ? reviewTime : activityAt;
        if (since > now.AddDays(-inactiveDays)) return pending;

        var idleDays = (int)(now - since).TotalDays;
        var basis = since > activityAt ? "（前回確認から）" : latest is null ? "（受付日基準）" : "";
        var label = $"{idleDays}日間やり取りなし" + basis;
        return pending is null
            ? new(key, company, activityAt, label, false) { IsInactive = true }
            : pending with { IsInactive = true, Action = pending.Action + " / " + label };
    }

    public static OutlookBacklogEntry? IncludeCaseStatus(
        OutlookBacklogEntry? entry, OutlookCaseKey key, string company, string caseStatus,
        bool includeEarlyCases, OutlookCaseMailStatus? outlookStatus, DateTime? createdAt,
        IReadOnlySet<string>? reviewed = null)
    {
        if (entry is not null) entry = entry with { CaseStatus = caseStatus };
        if (!includeEarlyCases || caseStatus is not ("受付" or "調査中")) return entry;

        // Check this reason independently from the mail and inactivity reasons.
        var reviewKey = OutlookMailReview.GetCaseStatusKey(key, caseStatus);
        if (reviewed?.Contains(reviewKey) == true) return entry;
        if (entry is null)
            return new(key, company, LastContactAt(outlookStatus) ?? createdAt, "案件ステータスで追加表示", false)
            {
                CaseStatus = caseStatus,
                IsCaseStatusOnly = true,
                ReviewKeys = reviewKey,
            };

        return entry with
        {
            ReviewKeys = entry.ReviewKeys.Length == 0 ? reviewKey : entry.ReviewKeys + "," + reviewKey,
        };
    }

    private static DateTime? LastContactAt(OutlookCaseMailStatus? status) => status is null ? null :
        new[] { status.LatestCustomerInbound, status.LatestCustomerOutbound,
            status.LatestManufacturerInbound, status.LatestManufacturerOutbound, status.LatestUnclassified }
            .Max(mail => mail?.Time);

    internal static string InactivityReviewKey(OutlookCaseKey key) =>
        $"{key.Product.ToUpperInvariant()}|{key.NormalizedSupportId}";
}

internal static class OutlookMailReview
{
    internal const string Suffix = "（確認済み）";

    internal static string GetKey(OutlookCaseKey key, OutlookMailReference mail)
    {
        // The mailbox item identity survives a rename of the case folder.
        var identity = string.Join('\n', key.Product.ToUpperInvariant(), key.NormalizedSupportId, mail.StoreId, mail.EntryId);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }

    internal static string GetCaseStatusKey(OutlookCaseKey key, string caseStatus)
    {
        var identity = string.Join('\n', key.Product.ToUpperInvariant(), key.NormalizedSupportId, caseStatus);
        return "case-status:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }

    internal static OutlookCaseMailStatus Apply(OutlookCaseKey key, OutlookCaseMailStatus status, IReadOnlySet<string> reviewed)
    {
        return reviewed.Count == 0 ? status : status with
        {
            Primary = ConfirmLine(status.Primary),
            Secondary = ConfirmLine(status.Secondary),
        };

        bool IsReviewed(OutlookMailReference? mail) =>
            mail is { IsInbound: true } && reviewed.Contains(GetKey(key, mail));

        OutlookStatusLine ConfirmLine(OutlookStatusLine line)
        {
            var mainReviewed = IsReviewed(line.Mail);
            var customerSuffix = OutlookCaseMailClassifier.CustomerPendingSuffix;
            if (!line.Text.EndsWith(customerSuffix, StringComparison.Ordinal))
                return mainReviewed ? line with { Text = WithoutReviewRequest(line.Text) + Suffix, IsReviewed = true } : line;

            var customerReviewed = IsReviewed(status.LatestCustomerInbound);
            var mainText = line.Text[..^customerSuffix.Length];
            if (customerReviewed && (mainReviewed || line.Mail is { IsInbound: false }))
                return line with { Text = WithoutReviewRequest(mainText) + customerSuffix + Suffix, IsReviewed = true };
            if (mainReviewed)
                return line with { Text = WithoutReviewRequest(mainText) + Suffix + customerSuffix };
            return customerReviewed ? line with { Text = line.Text + Suffix } : line;
        }
    }

    private static string WithoutReviewRequest(string text)
    {
        foreach (var suffix in new[] { "（内容確認）", "（要確認）", "も要確認" })
            if (text.EndsWith(suffix, StringComparison.Ordinal)) return text[..^suffix.Length];
        return text;
    }
}
