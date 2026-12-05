namespace UvA.Workflow.WorkflowModel;

/// <summary>
/// Entity-level document version register, grouped history, and release log (see Application Entity.yaml).
/// </summary>
public class DocumentVersionsConfiguration
{
    /// <summary>When false, document version UI hooks are off for this workflow type.</summary>
    public bool Enabled { get; set; } = true;

    public string ReleaseStep { get; set; } = "Review";

    public string ReleaseForm { get; set; } = "DocumentRelease";

    public string ReleaseReasonQuestion { get; set; } = "ReleaseReason";

    public string ReleaseLogProperty { get; set; } = "DocumentReleaseLog";

    /// <summary>Embedded-object array property appended on each document release.</summary>
    public string ReleaseRegisterProperty { get; set; } = "DocumentVersionRegister";

    public string VersionLabelProperty { get; set; } = "DocumentVersionLabel";

    public string ReleasedMajorProperty { get; set; } = "DocumentReleasedMajor";

    public string WorkingMinorProperty { get; set; } = "DocumentWorkingMinor";

    public string StatusBadgeProperty { get; set; } = "StatusBadge";

    public string ApprovedStatusValue { get; set; } = "Approved";

    public string ReleasedEvent { get; set; } = "DocumentReleased";

    /// <summary>Property audit paths omitted from grouped history.</summary>
    public List<string> HistoryHiddenProperties { get; set; } = [];

    /// <summary>Bare workflow event titles hidden when a richer row exists at the same minute.</summary>
    public List<string> HistoryHideBareEvents { get; set; } = [];

    /// <summary>
    /// Form names whose submit events are omitted from grouped history (e.g. Spine subject details).
    /// </summary>
    public List<string> HistoryHideFormSubmissions { get; set; } = [];

    /// <summary>Workflow event ids rendered as approval milestones in the instance PDF export.</summary>
    public List<string> PdfApprovalEvents { get; set; } = [];

    public DocumentVersionsConfiguration Clone() => new()
    {
        Enabled = Enabled,
        ReleaseStep = ReleaseStep,
        ReleaseForm = ReleaseForm,
        ReleaseReasonQuestion = ReleaseReasonQuestion,
        ReleaseLogProperty = ReleaseLogProperty,
        ReleaseRegisterProperty = ReleaseRegisterProperty,
        VersionLabelProperty = VersionLabelProperty,
        ReleasedMajorProperty = ReleasedMajorProperty,
        WorkingMinorProperty = WorkingMinorProperty,
        StatusBadgeProperty = StatusBadgeProperty,
        ApprovedStatusValue = ApprovedStatusValue,
        ReleasedEvent = ReleasedEvent,
        HistoryHiddenProperties = [.. HistoryHiddenProperties],
        HistoryHideBareEvents = [.. HistoryHideBareEvents],
        HistoryHideFormSubmissions = [.. HistoryHideFormSubmissions],
        PdfApprovalEvents = [.. PdfApprovalEvents],
    };
}