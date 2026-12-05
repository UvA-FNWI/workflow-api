using UvA.Workflow.Events;
using UvA.Workflow.Pdf;
using UvA.Workflow.Users;
using UvA.Workflow.WorkflowInstances;
using UvA.Workflow.WorkflowModel;
using ModelLookup = UvA.Workflow.Tools.Lookup;

namespace UvA.Workflow.Tests.Pdf;

public class ApplicationPdfMetadataTests
{
    [Fact]
    public void FormatReleaseStatus_StripsChoicePrefix()
    {
        Assert.Equal("Approved", InstanceDocument.FormatReleaseStatus("=Approved", Language.En));
        Assert.Equal("Goedgekeurd", InstanceDocument.FormatReleaseStatus("Approved", Language.Nl));
    }

    [Fact]
    public void BuildVersionHistory_PairsOldestReleaseWithBottomLogLine()
    {
        var log = """
                  1.0 — Updating hosting location
                  1.0 — Initial release
                  """;
        var instance = new WorkflowInstance
        {
            WorkflowDefinition = "Application",
            Events = new Dictionary<string, InstanceEvent>(StringComparer.OrdinalIgnoreCase)
        };
        var context = new ObjectContext(new Dictionary<ModelLookup, object?>
        {
            [(ModelLookup)"DocumentReleaseLog"] = log
        });
        var history = new WorkflowInstanceHistory(null,
        [
            new InstanceEventLogEntry
            {
                EventId = "DocumentReleased",
                Operation = EventLogOperation.Create,
                Timestamp = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc),
                ExecutedBy = "user-1"
            },
            new InstanceEventLogEntry
            {
                EventId = "DocumentReleased",
                Operation = EventLogOperation.Create,
                Timestamp = new DateTime(2026, 2, 1, 12, 0, 0, DateTimeKind.Utc),
                ExecutedBy = "user-1"
            }
        ]);

        var metadata = ApplicationPdfMetadataBuilder.Build(
            instance,
            context,
            new WorkflowDefinition { Name = "Application" },
            history,
            new Dictionary<string, UvA.Workflow.Users.User>());

        Assert.Collection(metadata.VersionHistory,
            row =>
            {
                Assert.Equal("1.0", row.VersionLabel);
                Assert.Equal("Initial release", row.ReleaseNote);
            },
            row =>
            {
                Assert.Equal("2.0", row.VersionLabel);
                Assert.Equal("Updating hosting location", row.ReleaseNote);
            });
    }

    [Fact]
    public void BuildVersionHistory_RepairsLegacyLogLineMissingMajorDigit()
    {
        var log = ".0 — Initial version";
        var instance = new WorkflowInstance
        {
            WorkflowDefinition = "Application",
            Events = new Dictionary<string, InstanceEvent>(StringComparer.OrdinalIgnoreCase)
        };
        var context = new ObjectContext(new Dictionary<ModelLookup, object?>
        {
            [(ModelLookup)"DocumentReleaseLog"] = log
        });
        var history = new WorkflowInstanceHistory(null,
        [
            new InstanceEventLogEntry
            {
                EventId = "DocumentReleased",
                Operation = EventLogOperation.Create,
                Timestamp = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc),
                ExecutedBy = "user-1"
            }
        ]);

        var definition = new WorkflowDefinition
        {
            Name = "Application",
            DocumentVersions = new DocumentVersionsConfiguration { ReleaseLogProperty = "DocumentReleaseLog" }
        };

        var rows = ApplicationPdfMetadataBuilder.BuildDocumentVersionHistory(
            instance,
            context,
            definition,
            history,
            new Dictionary<string, UvA.Workflow.Users.User>());

        var row = Assert.Single(rows);
        Assert.Equal("Initial version", row.ReleaseNote);
    }

    [Fact]
    public void Build_UsesPdfApprovalEventsFromDocumentVersionsConfig()
    {
        var spineAt = new DateTime(2026, 1, 2, 9, 0, 0, DateTimeKind.Utc);
        var instance = new WorkflowInstance
        {
            WorkflowDefinition = "Application",
            Events = new Dictionary<string, InstanceEvent>(StringComparer.OrdinalIgnoreCase)
            {
                ["Spine"] = new() { Date = spineAt },
            }
        };
        var context = new ObjectContext(new Dictionary<ModelLookup, object?>
        {
            [(ModelLookup)"DocumentVersionLabel"] = "1.0",
            [(ModelLookup)"StatusBadge"] = "Approved",
        });
        var definition = new WorkflowDefinition
        {
            Name = "Application",
            Forms = [],
            Events = [],
            AllSteps =
            [
                new Step { Name = "Spine", Title = new BilingualString("Spine track", "Spoor wervel") }
            ],
            Steps =
            [
                new Step { Name = "Spine", Title = new BilingualString("Spine track", "Spoor wervel") }
            ],
            DocumentVersions = new DocumentVersionsConfiguration
            {
                PdfApprovalEvents = ["Spine", "Security"],
            },
        };

        var metadata = ApplicationPdfMetadataBuilder.Build(
            instance,
            context,
            definition,
            new WorkflowInstanceHistory(null, []),
            new Dictionary<string, User>());

        var line = Assert.Single(metadata.ApprovalLines);
        Assert.Equal("Spine track", line.Title.En);
        Assert.Equal(spineAt, line.EventDate);
    }

    [Fact]
    public void BuildVersionHistory_PrefersStructuredRegisterOverLog()
    {
        var releasedAt = new DateTime(2026, 3, 1, 10, 0, 0, DateTimeKind.Utc);
        var context = new ObjectContext(new Dictionary<ModelLookup, object?>
        {
            [(ModelLookup)"DocumentReleaseLog"] = "9.9 — ignored log line",
            [(ModelLookup)"DocumentVersionRegister"] = new object[]
            {
                new Dictionary<string, object?>
                {
                    ["VersionMajor"] = 1,
                    ["VersionMinor"] = 0,
                    ["ReleaseReason"] = "From register",
                    ["ReleasedAt"] = releasedAt,
                    ["ReleasedBy"] = new InstanceUser { DisplayName = "Release Owner" }
                }
            }
        });
        var definition = new WorkflowDefinition
        {
            Name = "Application",
            DocumentVersions = new DocumentVersionsConfiguration
            {
                ReleaseLogProperty = "DocumentReleaseLog",
                ReleaseRegisterProperty = "DocumentVersionRegister"
            }
        };

        var rows = ApplicationPdfMetadataBuilder.BuildDocumentVersionHistory(
            new WorkflowInstance { WorkflowDefinition = "Application" },
            context,
            definition,
            new WorkflowInstanceHistory(null, []),
            new Dictionary<string, UvA.Workflow.Users.User>());

        var row = Assert.Single(rows);
        Assert.Equal("1.0", row.VersionLabel);
        Assert.Equal("From register", row.ReleaseNote);
        Assert.Equal(releasedAt, row.ReleasedAt);
        Assert.Equal("Release Owner", row.Approver);
    }
}