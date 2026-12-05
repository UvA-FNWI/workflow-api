using System.Collections;
using System.Text.RegularExpressions;
using UvA.Workflow.Events;
using UvA.Workflow.Users;
using UvA.Workflow.WorkflowInstances;
using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Pdf;

public record ApplicationPdfApprovalLine(
    BilingualString Title,
    DateTime? EventDate,
    string? ApproverDisplayName);

public record ApplicationPdfVersionRow(
    string VersionLabel,
    string? ReleaseNote,
    DateTime? ReleasedAt,
    string? Approver);

public record ApplicationPdfMetadata(
    string? DocumentVersionLabel,
    string? ReleaseStatusRaw,
    IReadOnlyList<ApplicationPdfApprovalLine> ApprovalLines,
    IReadOnlyList<ApplicationPdfVersionRow> VersionHistory);

public static class ApplicationPdfMetadataBuilder
{
    private static readonly Regex ReleaseLogLine = new(
        @"^(?<version>(?:\d+)?\.\d+)\s*[—–-]\s*(?<note>.*)$",
        RegexOptions.Compiled);

    public static ApplicationPdfMetadata Build(
        WorkflowInstance instance,
        ObjectContext context,
        WorkflowDefinition definition,
        WorkflowInstanceHistory history,
        IReadOnlyDictionary<string, User> usersById)
    {
        var settings = definition.DocumentVersions;
        var versionLabel = context.Get(settings?.VersionLabelProperty ?? "DocumentVersionLabel")?.ToString();
        var status = context.Get(settings?.StatusBadgeProperty ?? "StatusBadge")?.ToString();

        var approvalEventIds = settings?.PdfApprovalEvents ?? [];
        var approvalLines = approvalEventIds
            .Select(eventId =>
            {
                var date = instance.GetEventDate(eventId);
                if (date == null)
                    return null;
                return new ApplicationPdfApprovalLine(
                    ResolveMilestoneTitle(definition, eventId),
                    date,
                    FindEventExecutor(history, eventId, usersById));
            })
            .Where(line => line != null)
            .Cast<ApplicationPdfApprovalLine>()
            .ToArray();

        var versionHistory = BuildDocumentVersionHistory(instance, context, definition, history, usersById);

        return new ApplicationPdfMetadata(versionLabel, status, approvalLines, versionHistory);
    }

    /// <summary>
    /// Release register rows from <c>DocumentReleaseLog</c> and <c>DocumentReleased</c> events (shared with instance/PDF UI).
    /// </summary>
    public static IReadOnlyList<ApplicationPdfVersionRow> BuildDocumentVersionHistory(
        WorkflowInstance instance,
        ObjectContext context,
        WorkflowDefinition definition,
        WorkflowInstanceHistory history,
        IReadOnlyDictionary<string, User> usersById)
    {
        if (definition.DocumentVersions is { } settings &&
            TryBuildFromRegister(context, settings) is { } registerRows)
            return registerRows;

        var logProperty = definition.DocumentVersions?.ReleaseLogProperty ?? "DocumentReleaseLog";
        var releaseLog = context.Get(logProperty)?.ToString() ?? "";
        return BuildVersionHistory(releaseLog, instance, context, history, usersById);
    }

    private static IReadOnlyList<ApplicationPdfVersionRow>? TryBuildFromRegister(
        ObjectContext context,
        DocumentVersionsConfiguration settings)
    {
        if (string.IsNullOrWhiteSpace(settings.ReleaseRegisterProperty))
            return null;

        var raw = context.Get(settings.ReleaseRegisterProperty);
        if (raw is not IEnumerable items)
            return null;

        var rows = new List<ApplicationPdfVersionRow>();
        foreach (var item in items)
        {
            if (item is not Dictionary<string, object?> dict)
                continue;

            var major = ReadInt(dict, "VersionMajor");
            var minor = ReadInt(dict, "VersionMinor");
            if (major <= 0)
                continue;

            var note = dict.GetValueOrDefault("ReleaseReason")?.ToString();
            var releasedAt = dict.GetValueOrDefault("ReleasedAt") as DateTime?;
            var approver = dict.GetValueOrDefault("ReleasedBy") switch
            {
                InstanceUser user => user.DisplayName,
                _ => null
            };

            rows.Add(new ApplicationPdfVersionRow(
                $"{major}.{minor}",
                string.IsNullOrWhiteSpace(note) ? null : note.Trim(),
                releasedAt,
                approver));
        }

        return rows.Count == 0 ? null : rows;
    }

    private static int ReadInt(IReadOnlyDictionary<string, object?> dict, string key)
    {
        var value = dict.GetValueOrDefault(key);
        return value switch
        {
            int i => i,
            long l => (int)l,
            double d => (int)d,
            string s when int.TryParse(s, out var parsed) => parsed,
            _ => 0
        };
    }

    private static BilingualString ResolveMilestoneTitle(WorkflowDefinition definition, string eventId)
    {
        var step = definition.AllSteps.FirstOrDefault(s =>
            string.Equals(s.Name, eventId, StringComparison.OrdinalIgnoreCase));
        if (step != null && step.Title != null)
            return step.DisplayTitle;

        var form = definition.Forms.FirstOrDefault(f =>
            string.Equals(f.Name, eventId, StringComparison.OrdinalIgnoreCase));
        if (form?.Title != null)
            return form.DisplayName;

        var evt = definition.Events.Find(e => e.Name == eventId);
        if (evt?.Label != null)
            return evt.Label;

        var mappedStep = definition.AllSteps.FirstOrDefault(s =>
            string.Equals(s.EndEvent, eventId, StringComparison.OrdinalIgnoreCase));
        if (mappedStep?.Title != null)
            return mappedStep.DisplayTitle;

        return new BilingualString(
            HumanizeIdentifier(eventId),
            HumanizeIdentifier(eventId));
    }

    private static string HumanizeIdentifier(string value)
        => string.IsNullOrWhiteSpace(value)
            ? value
            : string.Join(' ', Regex.Split(value, "(?<!^)(?=[A-Z])")).Trim();

    private static IReadOnlyList<ApplicationPdfVersionRow> BuildVersionHistory(
        string releaseLog,
        WorkflowInstance instance,
        ObjectContext context,
        WorkflowInstanceHistory history,
        IReadOnlyDictionary<string, User> usersById)
    {
        var releaseEvents = history.EventLogs
            .Where(log => log.EventId == "DocumentReleased" &&
                          log.Operation is EventLogOperation.Create or EventLogOperation.Update)
            .OrderBy(log => log.Timestamp)
            .ToArray();

        var logEntries = ParseReleaseLogEntries(releaseLog);
        if (releaseEvents.Length == 0 && logEntries.Count == 0 &&
            instance.GetEventDate("DocumentReleased") is { } firstRelease)
        {
            var major = context.Get("DocumentReleasedMajor")?.ToString() ?? "1";
            return [new ApplicationPdfVersionRow($"{major}.0", null, firstRelease, null)];
        }

        var releaseCount = Math.Max(releaseEvents.Length, logEntries.Count);
        if (releaseCount == 0)
            return [];

        var rows = new List<ApplicationPdfVersionRow>(releaseCount);
        for (var i = 0; i < releaseCount; i++)
        {
            var major = i + 1;
            var versionLabel = $"{major}.0";
            var note = ResolveReleaseNote(logEntries, i);

            DateTime? releasedAt = null;
            string? approver = null;
            if (i < releaseEvents.Length)
            {
                var log = releaseEvents[i];
                releasedAt = log.Timestamp;
                approver = usersById.GetValueOrDefault(log.ExecutedBy)?.DisplayName ?? log.ExecutedBy;
            }

            rows.Add(new ApplicationPdfVersionRow(
                versionLabel,
                string.IsNullOrWhiteSpace(note) ? null : note,
                releasedAt,
                approver));
        }

        return rows;
    }

    /// <summary>
    /// DocumentReleaseLog is newest-first. The i-th release (chronological) maps to the i-th line from the bottom,
    /// so reasons stay aligned even when stored version labels are wrong or duplicated.
    /// </summary>
    private static string? ResolveReleaseNote(IReadOnlyList<ReleaseLogEntry> entries, int releaseIndex)
    {
        if (entries.Count == 0)
            return null;

        var fromOldest = entries.Count - 1 - releaseIndex;
        if (fromOldest < 0 || fromOldest >= entries.Count)
            return null;

        return entries[fromOldest].Note;
    }

    private sealed record ReleaseLogEntry(string VersionLabel, string? Note);

    private static List<ReleaseLogEntry> ParseReleaseLogEntries(string log)
    {
        var rows = new List<ReleaseLogEntry>();
        if (string.IsNullOrWhiteSpace(log))
            return rows;

        // Newest releases are written first in DocumentReleaseLog.
        foreach (var line in log.Split(['\r', '\n'],
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var match = ReleaseLogLine.Match(line);
            if (!match.Success)
                continue;

            var note = match.Groups["note"].Value.Trim();
            if (note.Contains('\n'))
                note = note.Split('\n')[0].Trim();

            rows.Add(new ReleaseLogEntry(
                NormalizeReleaseLogVersionLabel(match.Groups["version"].Value),
                string.IsNullOrWhiteSpace(note) ? null : note));
        }

        return rows;
    }

    /// <summary>Repairs legacy log lines written as <c>.0 — …</c> when major was missing from the submit context.</summary>
    private static string NormalizeReleaseLogVersionLabel(string versionLabel)
        => versionLabel.StartsWith('.') ? $"1{versionLabel}" : versionLabel;

    private static string? FindEventExecutor(
        WorkflowInstanceHistory history,
        string eventId,
        IReadOnlyDictionary<string, User> usersById)
    {
        var log = history.EventLogs
            .Where(entry => entry.EventId == eventId &&
                            entry.Operation is EventLogOperation.Create or EventLogOperation.Update)
            .OrderBy(entry => entry.Timestamp)
            .LastOrDefault();
        if (log == null)
            return null;
        var user = usersById.GetValueOrDefault(log.ExecutedBy);
        return user?.DisplayName ?? log.ExecutedBy;
    }
}