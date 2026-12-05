using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Api.WorkflowDefinitions.Dtos;

public record DocumentVersionsSettingsDto(
    bool Enabled,
    string ReleaseStep,
    string ReleaseForm,
    string ReleaseReasonQuestion,
    string ReleaseLogProperty,
    string ReleaseRegisterProperty,
    string VersionLabelProperty,
    string ReleasedMajorProperty,
    string WorkingMinorProperty,
    string StatusBadgeProperty,
    string ApprovedStatusValue,
    string ReleasedEvent,
    string[] HistoryHiddenProperties,
    string[] HistoryHideBareEvents,
    string[] HistoryHideFormSubmissions,
    string[] PdfApprovalEvents
)
{
    public static DocumentVersionsSettingsDto From(DocumentVersionsConfiguration settings) =>
        new(
            settings.Enabled,
            settings.ReleaseStep,
            settings.ReleaseForm,
            settings.ReleaseReasonQuestion,
            settings.ReleaseLogProperty,
            settings.ReleaseRegisterProperty,
            settings.VersionLabelProperty,
            settings.ReleasedMajorProperty,
            settings.WorkingMinorProperty,
            settings.StatusBadgeProperty,
            settings.ApprovedStatusValue,
            settings.ReleasedEvent,
            settings.HistoryHiddenProperties.ToArray(),
            settings.HistoryHideBareEvents.ToArray(),
            settings.HistoryHideFormSubmissions.ToArray(),
            settings.PdfApprovalEvents.ToArray()
        );
}