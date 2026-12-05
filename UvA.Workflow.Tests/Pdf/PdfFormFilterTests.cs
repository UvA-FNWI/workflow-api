using UvA.Workflow.Pdf;
using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Tests.Pdf;

public class PdfFormFilterTests
{
    private static WorkflowDefinition DefinitionWithExclusions() => new()
    {
        Name = "Test",
        TitlePlural = "Tests",
        PdfExport = new PdfExportConfiguration
        {
            Enabled = true,
            ExcludeForms = ["Start", "Bom"],
            ExcludeProperties = ["Editor"],
        },
    };

    [Theory]
    [InlineData("Start", false)]
    [InlineData("Bom", false)]
    [InlineData("Spine", true)]
    [InlineData("Privacy", true)]
    public void IncludeForm_RespectsEntityExclusions(string formName, bool expected)
    {
        var definition = DefinitionWithExclusions();
        Assert.Equal(expected, PdfFormFilter.IncludeForm(definition, formName));
    }

    [Theory]
    [InlineData("Editor", false)]
    [InlineData("Owner", true)]
    [InlineData("Institution", true)]
    public void IncludeProperty_RespectsEntityExclusions(string propertyName, bool expected)
    {
        var definition = DefinitionWithExclusions();
        Assert.Equal(expected, PdfFormFilter.IncludeProperty(definition, propertyName));
    }

    [Fact]
    public void IncludeForm_AllowsAllForms_WhenNoExclusionsConfigured()
    {
        var definition = new WorkflowDefinition
        {
            Name = "Plain",
            TitlePlural = "Plain",
            PdfExport = new PdfExportConfiguration { Enabled = true },
        };

        Assert.True(PdfFormFilter.IncludeForm(definition, "Start"));
    }
}