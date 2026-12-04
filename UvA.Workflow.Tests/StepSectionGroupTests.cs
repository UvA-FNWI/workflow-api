using Moq;
using UvA.Workflow.Tests.Builders;
using UvA.Workflow.Tests.Controllers.Helpers;
using UvA.Workflow.WorkflowInstances;
using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Tests;

public class StepSectionGroupTests : ControllerTestsBase
{
    [Fact]
    public async Task StepDto_IncludesGroupFromWorkflowDefinition()
    {
        var definition = _modelService.WorkflowDefinitions["Project"];
        definition.Steps.Single(step => step.Name == "Upload").Group = "security";

        var instance = new WorkflowInstanceBuilder()
            .WithWorkflowDefinition("Project")
            .WithCurrentStep("Subject")
            .Build();
        var factory = StepHeaderStatusTests.CreateWorkflowInstanceDtoFactory(
            _modelService,
            new Mock<IWorkflowInstanceRepository>());

        var dto = await factory.Create(instance, CancellationToken.None);
        var upload = dto.Steps.Single(step => step.Id == "Upload");

        Assert.Equal("security", upload.Group);
    }

    [Fact]
    public void ResolveId_DefaultsMissingGroupToGeneral()
    {
        Assert.Equal(SectionGroups.DefaultId, SectionGroups.ResolveId(null));
        Assert.Equal("privacy", SectionGroups.ResolveId("privacy"));
    }
}