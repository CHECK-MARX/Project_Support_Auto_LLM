using System.Collections.Generic;

namespace SupportCaseManager.Core.Config;

public sealed class UserSettings
{
    public string BasePath { get; set; } = string.Empty;
    public bool DarkMode { get; set; } = true;
    public bool OutlookIncomingNotificationsEnabled { get; set; }
    public List<string> OutlookReviewedMailKeys { get; set; } = new();
    public int OutlookBacklogInactivityDays { get; set; }
    public bool OutlookBacklogIncludeEarlyCases { get; set; }
    public Dictionary<string, System.DateTimeOffset> OutlookInactivityReviewedAt { get; set; } = new();
    public List<int> WindowGeometry { get; set; } = new();
    public List<int> SplitterState { get; set; } = new();
    public List<string> RecentCases { get; set; } = new();
    public List<string> Statuses { get; set; } = new(Defaults.DefaultStatuses);
    public List<Dictionary<string, string>> NoteTemplates { get; set; } = new();
    public List<ProductProfile> Products { get; set; } = new();
    public string ActiveProduct { get; set; } = string.Empty;
    public Guid? ActiveProductId { get; set; }
    public string CommonPromptFilePath { get; set; } = ProductDefinitionDefaults.CommonPromptFilePath;
    public List<string> ExcludedCases { get; set; } = new();
    public string AcceptanceDetectionEnabledAtUtc { get; set; } = string.Empty;
    public string AcceptanceLastSuccessfulScanUtc { get; set; } = string.Empty;
    public List<string> AcceptanceProcessedMailKeys { get; set; } = new();
    public List<string> AcceptanceRejectedMailKeys { get; set; } = new();
    public List<string> AcceptanceProcessedBodyHashes { get; set; } = new();

    public UserSettings Update(string? basePath = null, bool? darkMode = null)
    {
        if (basePath != null)
        {
            BasePath = basePath;
        }

        if (darkMode.HasValue)
        {
            DarkMode = darkMode.Value;
        }

        return this;
    }
}
