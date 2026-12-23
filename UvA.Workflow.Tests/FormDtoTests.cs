using System.Text.Json;
using System.Text.Json.Serialization;
using UvA.Workflow.Api.Infrastructure;
using UvA.Workflow.Api.Submissions.Dtos;
using UvA.Workflow.Tests.Helpers;

namespace UvA.Workflow.Tests;

public class FormDtoTests
{
    [Fact]
    public void Create_CalculatesQuestionPercentagesAcrossAllPages()
    {
        var definition = new WorkflowDefinition { Name = "Assessment" };
        var quality = Question("Quality", definition, 2);
        var depth = Question("Depth", definition, 1);
        var comments = Question("Comments", definition);

        var form = new Form
        {
            Name = "Review",
            WorkflowDefinition = definition,
            Pages =
            [
                new Page
                {
                    Name = "Report",
                    PageElements =
                    [
                        new PageElement { Question = quality.Name, QuestionDefinition = quality },
                        new PageElement { Question = comments.Name, QuestionDefinition = comments },
                    ]
                },
                new Page
                {
                    Name = "Process",
                    PageElements = [new PageElement { Question = depth.Name, QuestionDefinition = depth }]
                }
            ]
        };

        var result = FormDto.Create(form, new ObjectContext([]));

        Assert.Equal(2m / 3m * 100m,
            Assert.IsType<DoubleQuestionDto>(result.Pages[0].Elements.Single(q => q.Question!.Name == "Quality")
                .Question).Percentage);
        Assert.Equal(1m / 3m * 100m,
            Assert.IsType<DoubleQuestionDto>(result.Pages[1].Elements.Single(q => q.Question!.Name == "Depth").Question)
                .Percentage);
        Assert.Null(Assert
            .IsType<DoubleQuestionDto>(result.Pages[0].Elements.Single(q => q.Question!.Name == "Comments").Question)
            .Percentage);
    }

    [Fact]
    public void Create_IncludesConfiguredFileTypesAndDefaultsToPdf()
    {
        var definition = new WorkflowDefinition { Name = "Documents" };
        var configured = new FilePropertyDefinition
        {
            Name = "Archive",
            Type = "File",
            ParentType = definition,
            AllowedTypes = ["zip", "tar.gz"],
            MaximumSize = 25_000_000
        };
        var defaulted = new FilePropertyDefinition
        {
            Name = "Report",
            Type = "File",
            ParentType = definition
        };

        var configuredDto = Assert.IsType<FileQuestionDto>(QuestionDto.Create(configured, 0));
        var defaultedDto = Assert.IsType<FileQuestionDto>(QuestionDto.Create(defaulted, 0));

        Assert.Equal(["zip", "tar.gz"], configuredDto.AllowedFileTypes);
        Assert.Equal(["pdf"], defaultedDto.AllowedFileTypes);
        Assert.Equal(25_000_000, configuredDto.AllowedFileSize);
        Assert.Equal(10_000_000, defaultedDto.AllowedFileSize);
    }

    [Fact]
    public void Create_SetsMessagesOnlyForEnabledFields()
    {
        var definition = new WorkflowDefinition
        {
            Name = "Application",
            Messages = new MessagesSettings { Enabled = true }
        };
        var name = new StringPropertyDefinition { Name = "Name", Type = "String", ParentType = definition };
        var hidden = new StringPropertyDefinition
        {
            Name = "Internal",
            Type = "String",
            ParentType = definition,
            Visibility = PropertyVisibility.Hidden
        };
        var excluded = new StringPropertyDefinition
        {
            Name = "StatusBadge",
            Type = "String",
            ParentType = definition,
            Messages = false
        };
        definition.Properties = [name, hidden, excluded];

        var form = FormWithQuestions(definition, name, hidden, excluded);
        var questions = FormDto.Create(form, new ObjectContext([]), "instance", []).Pages[0].Elements
            .Select(element => element.Question!)
            .ToDictionary(question => question.Name);

        Assert.Equal(new QuestionMessagesDto("instance", "Name", CanView: false, CanAdd: false),
            questions["Name"].Messages);
        Assert.Null(questions["Internal"].Messages);
        Assert.Null(questions["StatusBadge"].Messages);
        Assert.Null(FormDto.Create(form, new ObjectContext([])).Pages[0].Elements[0].Question!.Messages);
    }

    [Fact]
    public void Create_KeepsInheritedQuestionIdAndUsesFormDefinitionForMessages()
    {
        var parent = new WorkflowDefinition { Name = "Thesis-Base" };
        var title = new StringPropertyDefinition { Name = "Title", Type = "String", ParentType = parent };
        parent.Properties = [title];

        var child = new WorkflowDefinition
        {
            Name = "Project-Playground",
            Messages = new MessagesSettings { Enabled = true }
        };
        var subject = new StringPropertyDefinition { Name = "Subject", Type = "String", ParentType = child };
        child.Properties = [title, subject];
        var form = FormWithQuestions(child, title, subject);

        var result = FormDto.Create(form, new ObjectContext([]), "instance",
        [
            new() { Type = RoleAction.ViewMessages },
            new() { Type = RoleAction.AddMessages, PropertyDefinition = "Subject" }
        ]);
        var questions = result.Pages[0].Elements
            .Select(element => element.Question!)
            .ToDictionary(question => question.Name);

        Assert.Equal("Thesis-Base_Title", questions["Title"].Id);
        Assert.Equal(new QuestionMessagesDto("instance", "Title", CanView: true, CanAdd: false),
            questions["Title"].Messages);
        Assert.Equal(new QuestionMessagesDto("instance", "Subject", CanView: true, CanAdd: true),
            questions["Subject"].Messages);

        var json = JsonSerializer.SerializeToElement(result, CreateJsonOptions());
        var titleQuestion = json.GetProperty("pages")[0].GetProperty("elements")[0].GetProperty("question");
        var messages = titleQuestion.GetProperty("messages");
        Assert.Equal("instance", messages.GetProperty("instanceId").GetString());
        Assert.Equal("Title", messages.GetProperty("questionName").GetString());
        Assert.True(messages.GetProperty("canView").GetBoolean());
        Assert.False(messages.GetProperty("canAdd").GetBoolean());
    }

    [Fact]
    public void Create_KeepsNestedQuestionIdAndUsesFullMessagePath()
    {
        var assessment = new WorkflowDefinition { Name = "Assessment", IsEmbedded = true };
        var consent = new StringPropertyDefinition { Name = "Consent", Type = "String", ParentType = assessment };
        var hiddenNote = new StringPropertyDefinition
        {
            Name = "HiddenNote",
            Type = "String",
            ParentType = assessment,
            Visibility = PropertyVisibility.Hidden
        };
        assessment.Properties = [consent, hiddenNote];

        var project = new WorkflowDefinition
        {
            Name = "Project",
            Messages = new MessagesSettings { Enabled = true }
        };
        var supervisorProperty = new ObjectPropertyDefinition
        {
            Name = "AssessmentSupervisor",
            Type = "Assessment",
            ParentType = project,
            WorkflowDefinition = assessment
        };
        var courseType = new WorkflowDefinition { Name = "Context" };
        courseType.Properties.Add(new StringPropertyDefinition
        {
            Name = "Name", Type = "String", ParentType = courseType
        });
        var course = new ReferencePropertyDefinition
        {
            Name = "Course",
            Type = "Context",
            ParentType = project,
            WorkflowDefinition = courseType
        };
        project.Properties = [supervisorProperty, course];

        var form = FormWithQuestions(project, supervisorProperty);
        var result = FormDto.Create(form, new ObjectContext([]), "instance",
        [
            new() { Type = RoleAction.ViewMessages, PropertyDefinition = "AssessmentSupervisor.Consent" }
        ]);
        var nested = Assert.IsType<ObjectQuestionDto>(Assert.Single(result.Pages[0].Elements).Question);
        var nestedConsent = Assert.Single(nested.SubProperties!, question => question.Name == "Consent");
        var nestedNote = Assert.Single(nested.SubProperties!, question => question.Name == "HiddenNote");

        Assert.Equal("Assessment_Consent", nestedConsent.Id);
        Assert.Equal(new QuestionMessagesDto("instance", "AssessmentSupervisor.Consent", CanView: true, CanAdd: false),
            nestedConsent.Messages);
        Assert.Null(nestedNote.Messages);
        Assert.False(project.AllowsMessages("Consent"));
        Assert.False(project.AllowsMessages("Course.Name"));
    }

    [Fact]
    public void TextSettings_SerializeDirectlyOnQuestion()
    {
        var parent = new WorkflowDefinition { Name = "Project" };
        var property = new StringPropertyDefinition
        {
            Name = "Notes",
            Type = "String",
            ParentType = parent,
            Control = StringControl.TextArea
        };
        var question = QuestionDto.Create(property, 0);
        var json = JsonSerializer.SerializeToElement(question, CreateJsonOptions());

        Assert.False(json.TryGetProperty("multiline", out _));
        Assert.False(json.TryGetProperty("allowAttachments", out _));
        Assert.Equal("TextArea", json.GetProperty("control").GetString());
        Assert.False(json.TryGetProperty("layout", out _));
        Assert.False(json.TryGetProperty("variant", out _));
    }

    [Fact]
    public void FormSerialization_IncludesOnlyTheSettingsForEachQuestionType()
    {
        var definition = new WorkflowDefinition { Name = "Project" };
        var childDefinition = new WorkflowDefinition { Name = "Assessment", IsEmbedded = true };
        childDefinition.Properties.Add(new StringPropertyDefinition
        {
            Name = "Comments", Type = "String", ParentType = childDefinition
        });
        PropertyDefinition[] properties =
        [
            new DatePropertyDefinition { Name = "Due", Type = "Date" },
            new DateTimePropertyDefinition { Name = "Appointment", Type = "DateTime" },
            new IntPropertyDefinition { Name = "Count", Type = "Int" },
            new DoublePropertyDefinition { Name = "Score", Type = "Double" },
            new CheckPropertyDefinition { Name = "Confirmed", Type = "Check" },
            new CurrencyPropertyDefinition { Name = "Amount", Type = "Currency" },
            new FilePropertyDefinition { Name = "Report", Type = "File" },
            new StringPropertyDefinition { Name = "Title", Type = "String" },
            new UserPropertyDefinition
            {
                Name = "Supervisor", Type = "User", AllowsExternalUsers = true,
                UserSources = [new CampusUserSource(), new PropertyUserSource { Property = "Coordinator" }]
            },
            new ChoicePropertyDefinition
            {
                Name = "Grade", Type = "Grade", Values = [new Choice { Name = "Pass" }],
                Control = ChoiceControl.RadioList
            },
            new ReferencePropertyDefinition
            {
                Name = "Course", Type = "Context", WorkflowDefinition = new WorkflowDefinition { Name = "Context" },
                Control = ChoiceControl.ComboBox
            },
            new ObjectPropertyDefinition
            {
                Name = "Assessment", Type = "Assessment", WorkflowDefinition = childDefinition,
                Control = ObjectControl.Modal
            }
        ];
        foreach (var property in properties)
            property.ParentType = definition;
        var form = new Form
        {
            Name = "Edit",
            WorkflowDefinition = definition,
            Pages =
            [
                new Page
                {
                    PageElements = properties.Select(property => new PageElement
                    {
                        Question = property.Name, QuestionDefinition = property
                    }).ToArray()
                }
            ]
        };
        var json = JsonSerializer.SerializeToElement(FormDto.Create(form, new ObjectContext([])), CreateJsonOptions());
        var questions = json.GetProperty("pages")[0].GetProperty("elements").EnumerateArray()
            .Select(element => element.GetProperty("question"))
            .ToDictionary(question => question.GetProperty("type").GetString()!);

        var settings = new Dictionary<string, string[]>
        {
            ["Date"] = [],
            ["DateTime"] = [],
            ["Int"] = ["weight", "percentage"],
            ["Double"] = ["weight", "percentage"],
            ["Check"] = [],
            ["Currency"] = ["weight", "percentage"],
            ["File"] = ["allowedFileTypes", "allowedFileSize"],
            ["String"] = ["control", "minLength", "maxLength"],
            ["User"] = ["allowsExternalUsers"],
            ["Choice"] = ["weight", "percentage", "control", "choices", "rubric", "sorting"],
            ["Reference"] = ["control", "workflowDefinition"],
            ["Object"] = ["control", "workflowDefinition", "subProperties"]
        };
        Assert.Equal(properties.Length, questions.Count);
        foreach (var (type, question) in questions)
        {
            Assert.False(question.TryGetProperty("$type", out _));
            Assert.False(question.TryGetProperty("messages", out _));
            foreach (var setting in settings.Values.SelectMany(fields => fields).Distinct())
                Assert.Equal(settings[type].Contains(setting), question.TryGetProperty(setting, out _));
        }

        Assert.Equal("pdf", questions["File"].GetProperty("allowedFileTypes")[0].GetString());
        Assert.True(questions["User"].GetProperty("allowsExternalUsers").GetBoolean());
        Assert.False(questions["User"].TryGetProperty("sources", out _));
        Assert.Equal("Pass", questions["Choice"].GetProperty("choices")[0].GetProperty("name").GetString());
        Assert.Equal("RadioList", questions["Choice"].GetProperty("control").GetString());
        Assert.Equal("ComboBox", questions["Reference"].GetProperty("control").GetString());
        Assert.Equal("Modal", questions["Object"].GetProperty("control").GetString());
        var child = questions["Object"].GetProperty("subProperties")[0];
        Assert.Equal("String", child.GetProperty("type").GetString());
        Assert.True(child.TryGetProperty("maxLength", out _));
        Assert.False(child.TryGetProperty("allowAttachments", out _));
        Assert.Equal(JsonValueKind.Null, child.GetProperty("control").ValueKind);
        Assert.False(child.TryGetProperty("allowedFileTypes", out _));
        Assert.False(child.TryGetProperty("weight", out _));
        Assert.False(child.TryGetProperty("percentage", out _));
    }

    private static Form FormWithQuestions(WorkflowDefinition definition, params PropertyDefinition[] properties)
        => new()
        {
            Name = "Edit",
            WorkflowDefinition = definition,
            Pages =
            [
                new Page
                {
                    Name = "Questions",
                    PageElements = properties.Select(property => new PageElement
                    {
                        Question = property.Name, QuestionDefinition = property
                    }).ToArray()
                }
            ]
        };

    private static JsonSerializerOptions CreateJsonOptions() => new(JsonSerializerDefaults.Web)
    {
        TypeInfoResolver = new QuestionJsonTypeInfoResolver(),
        Converters = { new JsonStringEnumConverter() }
    };

    private static DoublePropertyDefinition Question(string name, WorkflowDefinition parent, decimal? weight = null) =>
        new()
        {
            Name = name,
            Type = "Double",
            ParentType = parent,
            Calculation = weight == null ? null : new CalculationSettings { Weight = weight }
        };
}