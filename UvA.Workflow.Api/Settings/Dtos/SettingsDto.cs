using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Api.Settings.Dtos;

public record SettingsDto(
    InstitutionSettingsDto? Institution,
    UiSettingsDto? Ui)
{
    public static SettingsDto? Create(WorkflowSettings? settings) =>
        settings == null
            ? null
            : new SettingsDto(
                settings.Institution == null
                    ? null
                    : new InstitutionSettingsDto(settings.Institution.Name, settings.Institution.LogoMapping),
                settings.Ui == null ? null : UiSettingsDto.Create(settings.Ui));
}

public record InstitutionSettingsDto(
    string? Name,
    Dictionary<string, string>? LogoMapping);

public record UiSettingsDto(
    BilingualString? AppName,
    OverviewUiSettingsDto? Overview,
    PersonalPageUiSettingsDto? PersonalPage,
    Dictionary<string, UiGroupSettingsDto>? Groups)
{
    public static UiSettingsDto Create(UiSettings ui) =>
        new(
            ui.AppName,
            ui.Overview == null ? null : OverviewUiSettingsDto.Create(ui.Overview),
            ui.PersonalPage == null ? null : PersonalPageUiSettingsDto.Create(ui.PersonalPage),
            ui.Groups == null
                ? null
                : ui.Groups.ToDictionary(
                    pair => pair.Key,
                    pair => UiGroupSettingsDto.Create(pair.Value)));
}

public record UiGroupSettingsDto(BilingualString? Title, int? Order)
{
    public static UiGroupSettingsDto Create(UiGroupSettings settings) =>
        new(settings.Title, settings.Order);
}

public record OverviewUiSettingsDto(
    BilingualString? PageTitle,
    BilingualString? CoordinatorTab,
    BilingualString? PersonalTab,
    BilingualString? Title,
    BilingualString? Subtitle,
    BilingualString? NoAccess)
{
    public static OverviewUiSettingsDto Create(OverviewUiSettings overview) =>
        new(
            overview.PageTitle,
            overview.CoordinatorTab,
            overview.PersonalTab,
            overview.Title,
            overview.Subtitle,
            overview.NoAccess);
}

public record PersonalPageUiSettingsDto(
    BilingualString? Title,
    BilingualString? PrimaryColumn)
{
    public static PersonalPageUiSettingsDto Create(PersonalPageUiSettings personalPage) =>
        new(personalPage.Title, personalPage.PrimaryColumn);
}