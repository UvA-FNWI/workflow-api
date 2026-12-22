using System.Text.Json;
using UvA.Workflow.Api.Submissions.Dtos;
using UvA.Workflow.Submissions;
using UvA.Workflow.Tools;
using UvA.Workflow.WorkflowInstances;

namespace UvA.Workflow.Tests;

public class DateBoundsTests
{
    [Theory]
    [InlineData(2, 28, 23, true)]
    [InlineData(3, 1, 0, false)]
    [InlineData(3, 31, 23, false)]
    [InlineData(4, 1, 0, true)]
    public void BoundsCompareInclusiveCalendarDays(int month, int day, int hour, bool invalid)
    {
        var (model, instance, form) = Create("Date!", "minDate: StartDate\nmaxDate: addDays(StartDate, 30)");
        instance.Properties["StartDate"] = new DateTime(2027, 3, 1, 12, 0, 0);
        instance.Properties["EndDate"] = new DateTime(2027, month, day, hour, 0, 0);

        var answer = Answer.Create(instance, form, model.GetQuestionStatus(instance, form, true))
            .Single(answer => answer.QuestionName == "EndDate");

        Assert.Equal(invalid, answer.ValidationError != null);
        var dto = new AnswerDtoFactory(null!).Create(answer);
        var json = JsonSerializer.SerializeToElement(dto, JsonSerializerOptions.Web);
        Assert.Equal("2027-03-01", json.GetProperty("minDate").GetString());
        Assert.Equal("2027-03-31", json.GetProperty("maxDate").GetString());
    }

    [Fact]
    public void ClearingComputedSourceReopensOnlyThatBoundAndKeepsTheAnswer()
    {
        var (model, instance, form) = Create("Date", "minDate: 2027-03-01\nmaxDate: Limit");
        var start = model.GetProperty(instance, "StartDate")!;
        Assert.Contains(start.DependentQuestions, question => question.Name == "EndDate");
        Assert.Contains((Lookup)"Limit", InstanceService.GetFormLookups(form));
        instance.Properties["StartDate"] = new DateTime(2027, 3, 1);
        var empty = Read();
        Assert.Null(empty.ValidationError);
        Assert.Equal("2027-03-31", Json(empty).GetProperty("maxDate").GetString());
        var preview = FormPreviewDto.Create(new(form, model.CreateContext(instance), [empty], [], []));
        var picker = Assert.Single(preview.Answers);
        Assert.Equal(empty.MinDate, picker.MinDate);
        Assert.Equal(empty.MaxDate, picker.MaxDate);

        instance.Properties["EndDate"] = new DateTime(2027, 4, 1);
        var invalid = Read();
        Assert.NotNull(invalid.ValidationError);
        instance.Properties.Remove("StartDate");
        var cleared = Read();
        Assert.Null(cleared.ValidationError);
        Assert.Equal(invalid.Value?.GetDateTime(), cleared.Value?.GetDateTime());
        Assert.False(Json(cleared).TryGetProperty("maxDate", out _));
        Assert.Equal("2027-03-01", Json(cleared).GetProperty("minDate").GetString());

        static JsonElement Json(Answer answer) => JsonSerializer.SerializeToElement(answer, JsonSerializerOptions.Web);

        Answer Read() => Answer.Create(instance, form, model.GetQuestionStatus(instance, form, true))
            .Single(answer => answer.QuestionName == "EndDate");
    }

    [Theory]
    [InlineData("minDate: 2027-04-02", "Choose a date on or after 02/04/2027.", "Kies een datum op of na 02-04-2027.")]
    [InlineData("minDate: 2027-04-01", null, null)]
    [InlineData("maxDate: 2027-04-01", null, null)]
    [InlineData("maxDate: 2027-03-31", "Choose a date on or before 31/03/2027.",
        "Kies een datum op of voor 31-03-2027.")]
    public void OptionalDateSupportsASingleFixedBound(string settings, string? english, string? dutch)
    {
        var (model, instance, form) = Create("Date", settings);
        Assert.Null(model.GetQuestionStatus(instance, form, true)["EndDate"].ValidationError);

        instance.Properties["EndDate"] = new DateTime(2027, 4, 1);
        var error = model.GetQuestionStatus(instance, form, true)["EndDate"].ValidationError;
        Assert.Equal(english, error?.En);
        Assert.Equal(dutch, error?.Nl);
    }

    [Fact]
    public void ClearingAnOptionalDurationReopensTheUpperBound()
    {
        var (model, instance, form) = Create("Date", "minDate: StartDate\nmaxDate: addDays(StartDate, Duration)");
        instance.Properties["StartDate"] = new DateTime(2027, 3, 1);
        instance.Properties["Duration"] = 14;
        instance.Properties["EndDate"] = new DateTime(2027, 3, 31);
        Assert.NotNull(model.GetQuestionStatus(instance, form, true)["EndDate"].ValidationError);

        instance.Properties.Remove("Duration");
        var status = model.GetQuestionStatus(instance, form, true)["EndDate"];
        Assert.Equal(new DateOnly(2027, 3, 1), status.MinDate);
        Assert.Null(status.MaxDate);
        Assert.Null(status.ValidationError);
    }

    [Fact]
    public void CustomValidationKeepsItsMessageAlongsideThePickerBounds()
    {
        var (model, instance, form) = Create("Date", """
                                                     minDate: 2027-04-02
                                                     validation:
                                                       value:
                                                         property: Approved
                                                         equal: true
                                                       message:
                                                         en: Approval required
                                                         nl: Goedkeuring vereist
                                                     """);
        instance.Properties["EndDate"] = new DateTime(2027, 4, 1);
        var status = model.GetQuestionStatus(instance, form, true)["EndDate"];
        Assert.Equal("Approval required", status.ValidationError?.En);
        Assert.Equal(new DateOnly(2027, 4, 2), status.MinDate);
    }

    [Theory]
    [InlineData("minDate: 2027-02-29")]
    [InlineData("minDate: Approved")]
    [InlineData("maxDate: daysUntil(StartDate, Limit)")]
    [InlineData("maxDate: Missing")]
    [InlineData("minDate: unknown(StartDate)")]
    [InlineData("maxDate: addDays(StartDate)")]
    [InlineData("minDate: 2027-03-02\nmaxDate: 2027-03-01")]
    [InlineData("minDate: StartDate", "[Date]")]
    public void RejectsInvalidConfiguration(string settings, string type = "Date")
    {
        var error = Assert.ThrowsAny<Exception>(() => Create(type, settings));
        Assert.Contains("EndDate", error.Message);
    }

    private static (ModelService, WorkflowInstance, Form) Create(string type, string settings)
    {
        var model = new ModelService(new ModelParser(new DictionaryProvider(new()
        {
            ["Project/Entity.yaml"] = $"""
                                       name: Project
                                       properties:
                                         - name: StartDate
                                           type: Date
                                         - name: Duration
                                           type: Int
                                         - name: Approved
                                           type: Check
                                         - name: Limit
                                           type: Date
                                           expression: addDays(StartDate, 30)
                                         - name: EndDate
                                           type: '{type}'
                                           {settings.Replace("\n", "\n    ")}
                                       """,
            ["Project/Forms/Plan.yaml"] = """
                                          name: Plan
                                          pages:
                                            - name: Dates
                                              elements:
                                                - question: StartDate
                                                - question: EndDate
                                          """
        })));
        var instance = new WorkflowInstance
            { Id = "project", WorkflowDefinition = "Project", Properties = [], Events = [] };
        return (model, instance, model.GetForm(instance, "Plan"));
    }
}