using System.Text.Json.Serialization;
using UvA.Workflow.Assessments;
using UvA.Workflow.Messages;
using UvA.Workflow.WorkflowModel;
using UvA.Workflow.WorkflowModel.Conditions;
using WorkflowAction = UvA.Workflow.WorkflowModel.Action;

namespace UvA.Workflow.Api.Submissions.Dtos;

// QuestionJsonTypeInfoResolver makes sure JSON includes the fields of each question type.
// It finds new question types automatically, so they don't need JSON attributes here.
public abstract record QuestionDto
{
    protected QuestionDto(PropertyDefinition property)
    {
        Id = $"{property.ParentType.Name}_{property.Name}";
        Name = property.Name;
        Text = property.DisplayName;
        Type = property.DataType;
        IsRequired = property.IsRequired;
        IsArray = property.IsArray;
        IsComputed = property.IsComputed;
        Description = property.Description;
        ShortText = property.ShortDisplayName;
        HideInResults = property.HideInResults;
        LinkedTo = property.LinkedTo;
    }

    public string Id { get; init; }
    public string Name { get; init; }
    public BilingualString Text { get; init; }
    public DataType Type { get; }
    public bool IsRequired { get; init; }
    public bool IsArray { get; init; }
    public bool IsComputed { get; init; }
    public BilingualString? Description { get; init; }
    public BilingualString? ShortText { get; init; }
    public bool HideInResults { get; init; }
    public string? LinkedTo { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public QuestionMessagesDto? Messages { get; init; }

    public static QuestionDto Create(PropertyDefinition property, decimal totalWeight)
        => Create(property, new PercentageBasis(totalWeight));

    public static QuestionDto Create(PropertyDefinition property, PercentageBasis basis)
        => property switch
        {
            StringPropertyDefinition text => new StringQuestionDto(text),
            DatePropertyDefinition date => new DateQuestionDto(date),
            DateTimePropertyDefinition dateTime => new DateTimeQuestionDto(dateTime),
            IntPropertyDefinition integer => new IntQuestionDto(integer, basis),
            DoublePropertyDefinition number => new DoubleQuestionDto(number, basis),
            CheckPropertyDefinition check => new CheckQuestionDto(check),
            CurrencyPropertyDefinition currency => new CurrencyQuestionDto(currency, basis),
            FilePropertyDefinition file => new FileQuestionDto(file),
            UserPropertyDefinition user => new UserQuestionDto(user),
            ChoicePropertyDefinition choice => new ChoiceQuestionDto(choice, basis),
            ReferencePropertyDefinition reference => new ReferenceQuestionDto(reference),
            ObjectPropertyDefinition embedded => new ObjectQuestionDto(embedded, basis),
            _ => throw new ArgumentException($"Unsupported property type: {property.GetType().Name}")
        };
}

public record QuestionMessagesDto(string InstanceId, string QuestionName, bool CanView, bool CanAdd)
{
    internal static QuestionMessagesDto? Create(WorkflowDefinition definition, string instanceId, string path,
        IEnumerable<WorkflowAction> actions)
        => definition.AllowsMessages(path)
            ? new QuestionMessagesDto(instanceId, path,
                MessageService.HasTargetPermission(definition, actions, RoleAction.ViewMessages, path),
                MessageService.HasTargetPermission(definition, actions, RoleAction.AddMessages, path))
            : null;
}

public abstract record WeightedQuestionDto : QuestionDto
{
    protected WeightedQuestionDto(WeightedPropertyDefinition property, PercentageBasis basis) : base(property)
    {
        Weight = property.Calculation?.Weight;
        Percentage = basis.PercentageOf(Weight);
    }

    public decimal? Weight { get; init; }
    public decimal? Percentage { get; init; }
}

public record StringQuestionDto : QuestionDto
{
    public StringQuestionDto(StringPropertyDefinition property) : base(property)
    {
        Control = property.Control;
        MaxLength = property.Validation.GetAllValues().Select(v => v.MaxLength).FirstOrDefault(v => v != null);
        MinLength = property.Validation.GetAllValues().Select(v => v.MinLength).FirstOrDefault(v => v != null);
    }

    public StringControl? Control { get; init; }
    public int? MaxLength { get; init; }
    public int? MinLength { get; init; }
}

public record DateQuestionDto : QuestionDto
{
    public DateQuestionDto(DatePropertyDefinition property) : base(property)
    {
    }
}

public record DateTimeQuestionDto : QuestionDto
{
    public DateTimeQuestionDto(DateTimePropertyDefinition property) : base(property)
    {
    }
}

public record IntQuestionDto : WeightedQuestionDto
{
    public IntQuestionDto(IntPropertyDefinition property, PercentageBasis basis) : base(property, basis)
    {
    }
}

public record DoubleQuestionDto : WeightedQuestionDto
{
    public DoubleQuestionDto(DoublePropertyDefinition property, PercentageBasis basis) : base(property, basis)
    {
    }
}

public record CheckQuestionDto : QuestionDto
{
    public CheckQuestionDto(CheckPropertyDefinition property) : base(property)
    {
    }
}

public record CurrencyQuestionDto : WeightedQuestionDto
{
    public CurrencyQuestionDto(CurrencyPropertyDefinition property, PercentageBasis basis) : base(property, basis)
    {
    }
}

public record FileQuestionDto : QuestionDto
{
    public FileQuestionDto(FilePropertyDefinition property) : base(property)
    {
        AllowedFileTypes = property.AllowedTypes;
        AllowedFileSize = property.MaximumSize;
    }

    public IReadOnlyList<string> AllowedFileTypes { get; init; }
    public int AllowedFileSize { get; init; }
}

public record UserQuestionDto : QuestionDto
{
    public UserQuestionDto(UserPropertyDefinition property) : base(property)
    {
        AllowsExternalUsers = property.AllowsExternalUsers == true;
    }

    public bool AllowsExternalUsers { get; init; }
}

public record ChoiceQuestionDto : WeightedQuestionDto
{
    public ChoiceQuestionDto(ChoicePropertyDefinition property, PercentageBasis basis) : base(property, basis)
    {
        Choices = (property.Values ?? []).Select(value => new ChoiceDto(
            value.Name, value.Text ?? value.Name, value.Description, value.Value)).ToArray();
        Control = property.Control;
        Rubric = property.Rubric?.Select(entry => RubricEntryDto.Create(entry, property.Values)).ToList();
        Sorting = property.Sorting;
    }

    public ChoiceDto[] Choices { get; init; }
    public ChoiceControl? Control { get; init; }
    public List<RubricEntryDto>? Rubric { get; init; }
    public ValueSetSorting? Sorting { get; init; }
}

public record ReferenceQuestionDto : QuestionDto
{
    public ReferenceQuestionDto(ReferencePropertyDefinition property) : base(property)
    {
        WorkflowDefinition = property.WorkflowDefinition?.Name;
        Control = property.Control;
    }

    public string? WorkflowDefinition { get; init; }
    public ChoiceControl? Control { get; init; }
}

public record ObjectQuestionDto : QuestionDto
{
    public ObjectQuestionDto(ObjectPropertyDefinition property, PercentageBasis basis) : base(property)
    {
        WorkflowDefinition = property.WorkflowDefinition?.Name;
        Control = property.Control;
        SubProperties = property.WorkflowDefinition?.Properties.Select(child => Create(child, basis)).ToArray();
    }

    public string? WorkflowDefinition { get; init; }
    public ObjectControl? Control { get; init; }
    public QuestionDto[]? SubProperties { get; init; }
}

public record ChoiceDto(string Name, BilingualString Text, BilingualString? Description, double? Value);

public record RubricEntryDto(string Name, BilingualString Description, List<RubricGradeDto> Grades)
{
    public static RubricEntryDto Create(RubricEntry entry, List<Choice>? choices)
    {
        // Grades reference choice names, so the localized label comes from the matching choice's bilingual text, falling back to the name.
        var labels = choices?.ToDictionary(c => c.Name, c => c.Text ?? c.Name);
        return new RubricEntryDto(
            entry.Name,
            entry.Description,
            entry.Grades
                .Select(g => new RubricGradeDto(
                    g,
                    labels != null && labels.TryGetValue(g, out var text) ? text : g))
                .ToList()
        );
    }
}

public record RubricGradeDto(string Name, BilingualString Text);