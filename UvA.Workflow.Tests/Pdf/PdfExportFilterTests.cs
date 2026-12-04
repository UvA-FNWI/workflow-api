using MongoDB.Bson;
using Moq;
using UvA.Workflow.Pdf;
using UvA.Workflow.Tests.Builders;
using UvA.Workflow.Tests.Controllers.Helpers;
using UvA.Workflow.Tools;
using UvA.Workflow.WorkflowInstances;
using UvA.Workflow.WorkflowModel;
using ModelLookup = UvA.Workflow.Tools.Lookup;

namespace UvA.Workflow.Tests.Pdf;

public class PdfLogoResolverTests
{
    [Fact]
    public void GetLogoUrl_UsesExternalIdWhenInstitutionIsTop()
    {
        var context = new ObjectContext(new Dictionary<ModelLookup, object?>
        {
            ["Institution"] = new Dictionary<ModelLookup, object>
            {
                ["ExternalId"] = "UvA",
                ["Institution"] = "Top",
                ["NameDutch"] = "Universiteit van Amsterdam"
            }
        });

        Assert.Equal(
            "https://content.datanose.nl/uvalogo_regular_p_nl.jpg",
            PdfLogoResolver.GetLogoUrl(context));
    }

    [Fact]
    public async Task GetLogoUrlAsync_LoadsDepartmentInstitutionFromRepository()
    {
        var department = new WorkflowInstance
        {
            Id = "dept-1",
            Properties = new Dictionary<string, BsonValue>
            {
                ["ExternalId"] = "ICTS",
                ["Institution"] = "HvA"
            },
            Events = []
        };
        var instance = new WorkflowInstance
        {
            Id = "app-1",
            Properties = new Dictionary<string, BsonValue> { ["OrgUnit"] = "dept-1" },
            Events = []
        };

        var repo = new Mock<IWorkflowInstanceRepository>();
        repo.Setup(r => r.GetByIds(It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([department]);

        var context = new ObjectContext([]);
        var url = await PdfLogoResolver.GetLogoUrlAsync(instance, context, repo.Object, CancellationToken.None);

        Assert.Equal("https://content.datanose.nl/hvalogo.png", url);
    }
}

public class PdfFormSelectorTests : ControllerTestsBase
{
    [Fact]
    public void ShouldInclude_UnsubmittedForm_WhenItHasSavedAnswers()
    {
        var instance = new WorkflowInstanceBuilder()
            .With(workflowDefinition: "Project", currentStep: "Start")
            .WithProperties(("Subject", b => b.Value("Chapter outline")))
            .Build();

        var definition = _modelService.WorkflowDefinitions[instance.WorkflowDefinition];
        var form = _modelService.GetForm(instance, "Start");

        Assert.True(PdfFormSelector.ShouldInclude(instance, form, definition, _modelService));
    }

    [Fact]
    public void SelectForms_IncludesUnsubmittedStartFormWithAnswers()
    {
        var instance = new WorkflowInstanceBuilder()
            .With(workflowDefinition: "Project", currentStep: "Start")
            .WithProperties(("Subject", b => b.Value("Chapter outline")))
            .Build();

        var definition = _modelService.WorkflowDefinitions[instance.WorkflowDefinition];
        var forms = PdfFormSelector.SelectForms(
            instance,
            definition,
            _modelService,
            ["Start"]);

        Assert.Single(forms);
        Assert.Equal("Start", forms[0].Name);
    }
}

public class PdfFormOrderingTests
{
    [Fact]
    public void OrderForms_MatchesStepTreeOrder()
    {
        var classification = new Step { Name = "Classification" };
        var privacy = new Step { Name = "Privacy" };
        var details = new Step
        {
            Name = "Details",
            HierarchyMode = StepHierarchyMode.Parallel,
            Children = [classification, privacy]
        };
        var definition = new WorkflowDefinition
        {
            Name = "Test",
            TitlePlural = "Tests",
            Forms = [],
            Steps =
            [
                new Step { Name = "Start" },
                new Step { Name = "Spine" },
                new Step { Name = "Documents" },
                details,
                new Step { Name = "Bom" },
                new Step { Name = "Review" },
                new Step { Name = "Approved" }
            ]
        };

        Form Form(string name, string step) => new()
        {
            Name = name,
            Step = step,
            WorkflowDefinition = definition
        };

        var ordered = PdfFormOrdering.OrderForms(definition,
        [
            Form("Privacy", "Privacy"),
            Form("Spine", "Spine"),
            Form("Classification", "Classification"),
            Form("Documents", "Documents")
        ]);

        Assert.Equal(["Spine", "Documents", "Classification", "Privacy"],
            ordered.Select(f => f.Name).ToArray());
    }
}