using System.Text.Json;
using UvA.Workflow.Users.EntraId;

namespace UvA.Workflow.Tests.Users;

public class EntraDirectoryAttributesTests
{
    [Fact]
    public void ReadOrgHint_PrefersExchangeCustomAttributes()
    {
        using var doc = JsonDocument.Parse(
            """
            {
              "msExchExtensionCustomAttribute1": "FNWI",
              "msExchExtensionCustomAttribute2": "Dir&Dnst/FNW",
              "msExchExtensionCustomAttribute3": "Studieadvies",
              "onPremisesExtensionAttributes": {
                "extensionAttribute5": ";FDR;",
                "extensionAttribute6": ";Other;",
                "extensionAttribute7": ";Team;"
              }
            }
            """);

        Assert.Equal("FNWI · Dir&Dnst/FNW · Studieadvies",
            EntraDirectoryAttributes.ReadOrgHint(doc.RootElement));
    }

    [Fact]
    public void ReadOrgHint_FallsBackToOnPremisesExtensionAttributes()
    {
        using var doc = JsonDocument.Parse(
            """
            {
              "onPremisesExtensionAttributes": {
                "extensionAttribute5": ";FNWI;",
                "extensionAttribute6": ";Dir&Dnst/FNW;",
                "extensionAttribute7": ";Studieadvies;"
              }
            }
            """);

        Assert.Equal("FNWI · Dir&Dnst/FNW · Studieadvies",
            EntraDirectoryAttributes.ReadOrgHint(doc.RootElement));
    }

    [Fact]
    public void ReadOrgHint_ReturnsNull_WhenAttributesMissing()
    {
        using var doc = JsonDocument.Parse("""{ "displayName": "Ada" }""");
        Assert.Null(EntraDirectoryAttributes.ReadOrgHint(doc.RootElement));
    }
}