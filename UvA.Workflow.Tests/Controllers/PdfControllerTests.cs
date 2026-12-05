using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using UvA.Workflow.Api.Pdf;
using UvA.Workflow.Events;
using UvA.Workflow.Infrastructure;
using UvA.Workflow.Journaling;
using UvA.Workflow.Pdf;
using UvA.Workflow.Tests.Controllers.Helpers;
using UvA.Workflow.Tests.Helpers;
using UvA.Workflow.Users;
using UvA.Workflow.WorkflowInstances;

namespace UvA.Workflow.Tests.Controllers;

public class PdfControllerTests : ControllerTestsBase
{
    private PdfController CreateController()
        => new(
            _workflowInstanceRepoMock.Object,
            new PdfService(_modelService, _instanceService, _workflowInstanceRepoMock.Object, _rightsService,
                _artifactServiceMock.Object, _userRepoMock.Object,
                new WorkflowInstanceService(_modelService, _workflowInstanceRepoMock.Object,
                    Mock.Of<IInstanceJournalService>(),
                    Mock.Of<IInstanceEventRepository>(),
                    Mock.Of<IUserService>(),
                    _userRepoMock.Object)),
            _rightsService,
            _modelService,
            NullLogger<PdfController>.Instance);

    private WorkflowInstance CreateSubmittedInstance()
    {
        var instance = new WorkflowInstanceBuilder()
            .With(workflowDefinition: "Project", currentStep: "Subject")
            .WithProperties(
                ("Title", b => b.Value("My Thesis")),
                ("Subject", b => b.Value("Machine learning in education")))
            .WithEvent("Start", DateTime.UtcNow)
            .Build();
        MockInstance(instance);
        return instance;
    }

    [Fact]
    public async Task GetDocument_ReturnsPdf_WhenUserCanView()
    {
        var instance = CreateSubmittedInstance();
        MockCurrentUser("Examiner");

        var result = await CreateController().GetDocument(instance.Id, Language.En, _ct);

        var file = Assert.IsType<FileContentResult>(result);
        Assert.Equal("application/pdf", file.ContentType);
        Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString(file.FileContents[..4]));
        Assert.EndsWith(".pdf", file.FileDownloadName);
    }

    [Fact]
    public async Task GetDocument_ThrowsForbidden_WhenUserCannotExport()
    {
        var instance = CreateSubmittedInstance();
        MockCurrentUser("NotARole");

        await Assert.ThrowsAsync<ForbiddenWorkflowActionException>(() =>
            CreateController().GetDocument(instance.Id, Language.En, _ct));
    }

    [Fact]
    public async Task GetDocument_ThrowsForbidden_WhenPdfExportDisabledOnWorkflowType()
    {
        var instance = new WorkflowInstanceBuilder()
            .With(workflowDefinition: "Context", currentStep: "Start")
            .Build();
        MockInstance(instance);
        MockCurrentUser("Examiner");

        await Assert.ThrowsAsync<ForbiddenWorkflowActionException>(() =>
            CreateController().GetDocument(instance.Id, Language.En, _ct));
    }

    [Fact]
    public async Task GetDocument_ThrowsForbidden_WhenUserCanViewButNotExport()
    {
        var instance = CreateSubmittedInstance();
        MockCurrentUser("Coordinator");

        await Assert.ThrowsAsync<ForbiddenWorkflowActionException>(() =>
            CreateController().GetDocument(instance.Id, Language.En, _ct));
    }

    [Fact]
    public async Task GetDocument_ThrowsNotFound_WhenInstanceMissing()
    {
        MockCurrentUser("Examiner");

        await Assert.ThrowsAsync<EntityNotFoundException>(() =>
            CreateController().GetDocument("missing", Language.En, _ct));
    }
}