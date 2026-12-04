using UvA.Workflow.Pdf;
using UvA.Workflow.Tests.Builders;
using UvA.Workflow.Tests.Controllers.Helpers;
using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Tests.Pdf;

public class PdfExportQuestionsTests : ControllerTestsBase
{
    [Fact]
    public void ForForm_ExcludesHiddenQuestions_WhenUserLacksViewHidden()
    {
        var visible = new StringPropertyDefinition { Name = "Open", Type = "String", Text = "Open" };
        var hidden = new StringPropertyDefinition
        {
            Name = "Secret",
            Type = "String",
            Text = "Secret",
            Visibility = PropertyVisibility.Hidden,
        };
        var definition = _modelService.WorkflowDefinitions["Project"];
        var form = new Form
        {
            Name = "VisibilityTest",
            WorkflowDefinition = definition,
            Pages =
            [
                new Page
                {
                    Name = "Page",
                    PageElements =
                    [
                        new PageElement { QuestionDefinition = visible },
                        new PageElement { QuestionDefinition = hidden },
                    ],
                },
            ],
        };

        var instance = new WorkflowInstanceBuilder()
            .With(workflowDefinition: "Project", currentStep: "Start")
            .WithProperties(
                ("Open", b => b.Value("yes")),
                ("Secret", b => b.Value("no")))
            .Build();

        var withoutHidden = PdfExportQuestions.ForForm(instance, form, definition, _modelService, canViewHidden: false);

        Assert.Contains(withoutHidden, q => q.Name == "Open");
        Assert.DoesNotContain(withoutHidden, q => q.Name == "Secret");

        var withHidden = PdfExportQuestions.ForForm(instance, form, definition, _modelService, canViewHidden: true);

        Assert.Contains(withHidden, q => q.Name == "Secret");
    }
}