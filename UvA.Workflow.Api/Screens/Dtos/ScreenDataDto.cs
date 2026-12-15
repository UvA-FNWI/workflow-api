using UvA.Workflow.Api.WorkflowDefinitions.Dtos;
using UvA.Workflow.Api.WorkflowInstances.Dtos;
using SortDirection = UvA.Workflow.WorkflowModel.SortDirection;

namespace UvA.Workflow.Api.Screens.Dtos;

public record ScreenDataDto(
    string Name,
    WorkflowDefinitionDto WorkflowDefinition,
    bool IsBulkEditEnabled,
    ScreenColumnDto[] Columns,
    ScreenRowDto[] Rows,
    ScreenGroupDto[]? Groups = null,
    BulkAction[]? BulkActions = null)
{
    public static ScreenDataDto Create(Screen screen, WorkflowDefinition definition, ScreenColumnDto[] columns,
        ScreenRowDto[] rows, bool canBulkEdit,
        ScreenGroupDto[]? groups = null,
        bool canCreateInstance = false)
    {
        return new ScreenDataDto(
            screen.Name,
            WorkflowDefinitionDto.Create(definition, canCreateInstance),
            screen.BulkEdit != null && canBulkEdit,
            columns,
            rows,
            groups,
            screen.BulkActions);
    }
}

public record ScreenGroupDto(
    string Name,
    BilingualString Title,
    ScreenColumnDto[] Columns,
    ScreenRowDto[] Rows);

public record ScreenColumnDto(
    int Id,
    BilingualString Title,
    string? Property,
    FilterType FilterType,
    DisplayType DisplayType,
    SortDirection? DefaultSort,
    bool Link,
    ColumnType ColumnType,
    DataType DataType)
{
    public static ScreenColumnDto Create(Column column, int id)
    {
        var dataType = GetDataType(column);
        return new ScreenColumnDto(
            id,
            column.DisplayTitle,
            column.Property,
            column.FilterType,
            column.DisplayType,
            column.DefaultSort,
            column.Link,
            column.Type,
            dataType);
    }

    private static DataType GetDataType(Column column)
    {
        if (column.Type == ColumnType.RelatedUsers)
            return DataType.User;

        // Value templates are always text
        if (column.ValueTemplate != null)
            return DataType.String;

        if (column.Type == ColumnType.CurrentStep)
            return DataType.Object;

        if (column.Type == ColumnType.WorkflowType)
            return DataType.LocalString;

        // Event columns are DateTime
        if (column.Property != null && column.Property.EndsWith("Event"))
            return DataType.DateTime;

        // Use the underlying propertyDefinition's data type if available
        if (column.PropertyDefinition != null)
            return column.PropertyDefinition.DataType;

        // Default to string for anything else
        return DataType.String;
    }
}

public record ScreenRowDto(
    string Id,
    Dictionary<int, object?> Values,
    ProgressInformationDto? StoppedProgress);

public record ScreenRelatedUserDto(
    string UserName,
    string DisplayName,
    BilingualString[] Roles,
    string? Organisation
);