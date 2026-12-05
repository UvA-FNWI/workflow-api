using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Tests;

public class DocumentVersionsConfigurationTests
{
    [Fact]
    public void ModelParser_LoadsDocumentVersionsOnEntity()
    {
        var parser = new ModelParser(new DictionaryProvider(new()
        {
            ["Demo/Entity.yaml"] = """
                                   name: Demo
                                   documentVersions:
                                     releaseStep: Gate
                                     releaseForm: Release
                                     pdfApprovalEvents:
                                       - Spine
                                       - Security
                                   properties: []
                                   """,
        }));

        var definition = parser.WorkflowDefinitions["Demo"];

        Assert.True(definition.IsDocumentVersionsEnabled);
        Assert.Equal("Gate", definition.DocumentVersions!.ReleaseStep);
        Assert.Equal(["Spine", "Security"], definition.DocumentVersions.PdfApprovalEvents);
    }
}