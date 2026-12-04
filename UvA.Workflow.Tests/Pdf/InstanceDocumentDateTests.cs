using UvA.Workflow.Pdf;

namespace UvA.Workflow.Tests.Pdf;

public class InstanceDocumentDateTests
{
    [Fact]
    public void FormatExportDate_UsesAmsterdamDate_AfterUtcMidnight_InWinter()
    {
        // 23:30 UTC on 5 Nov is 00:30 on 6 Nov in Amsterdam (CET, UTC+1).
        var utc = new DateTime(2026, 11, 5, 23, 30, 0, DateTimeKind.Utc);

        Assert.Equal("6 November 2026", InstanceDocument.FormatExportDate(utc, Language.En));
        Assert.Equal("6 november 2026", InstanceDocument.FormatExportDate(utc, Language.Nl));
    }

    [Fact]
    public void FormatExportDate_UsesAmsterdamDate_InSummer()
    {
        // 22:30 UTC on 30 Jun is 00:30 on 1 Jul in Amsterdam (CEST, UTC+2).
        var utc = new DateTime(2026, 6, 30, 22, 30, 0, DateTimeKind.Utc);

        Assert.Equal("1 July 2026", InstanceDocument.FormatExportDate(utc, Language.En));
        Assert.Equal("1 juli 2026", InstanceDocument.FormatExportDate(utc, Language.Nl));
    }

    [Fact]
    public void FormatExportDate_HasNoUtcSuffix()
    {
        var utc = new DateTime(2026, 11, 6, 9, 0, 0, DateTimeKind.Utc);

        Assert.DoesNotContain("UTC", InstanceDocument.FormatExportDate(utc, Language.En));
        Assert.DoesNotContain("UTC", InstanceDocument.FormatExportDate(utc, Language.Nl));
    }
}