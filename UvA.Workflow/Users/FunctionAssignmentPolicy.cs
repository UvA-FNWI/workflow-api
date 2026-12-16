using UvA.Workflow.Infrastructure;
using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Users;

/// <summary>
/// Catalogue checks that stay in C# until the engine can do them without new DSL.
/// Institution required-when is YAML. OrgUnit is optional for ISO/PO/Viewer (ISO.UvA
/// office). Remaining deviations: unique person+function+institution+org unit; last
/// SystemAdmin; IM-function still needs an OrgUnit; department holders; copy
/// Institution from a faculty OrgUnit.
/// </summary>
/// <remarks>
/// TODO(engine): CurrentUser in ObjectContext if a local role (IM or other) should
/// grant ISO/PO/Viewer in their unit. Do not reintroduce IM listing/View/Function
/// filters in C# — that belongs in YAML once the engine can see the user.
/// </remarks>
public class FunctionAssignmentPolicy(IFunctionAssignmentStore store, IUserService userService)
    : IFunctionAssignmentPolicy
{
    public async Task ValidateAsync(WorkflowInstance instance, bool requireCompleteScope,
        CancellationToken ct = default)
    {
        if (!FunctionAssignmentNames.IsFunctionAssignment(instance.WorkflowDefinition))
            return;

        var record = FunctionAssignmentParser.Parse(instance);
        if (string.IsNullOrWhiteSpace(record.Function))
            return;

        EnsureStatus(record, requireCompleteScope);
        EnsureFunction(record);

        var current = await userService.GetCurrentUser(ct);
        var roles = current == null
            ? []
            : (await userService.GetRoles(current, ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var isSystemAdmin = roles.Contains(FunctionAssignmentNames.SystemAdmin);

        if (current == null)
        {
            if (!string.Equals(record.Function, FunctionAssignmentNames.SystemAdmin,
                    StringComparison.OrdinalIgnoreCase) ||
                !record.IsActive)
            {
                throw new ForbiddenWorkflowActionException(instance.Id, RoleAction.Edit, null);
            }

            await EnsureNotRegrantingRevokedSystemAdmin(record, ct);
            if (requireCompleteScope)
                await EnsureUniqueGrant(record, ct);
            return;
        }

        if (!isSystemAdmin)
            throw new ForbiddenWorkflowActionException(instance.Id, RoleAction.Edit, null);

        EnsureImHasOrgUnit(record, requireCompleteScope);
        await EnsureLastSystemAdmin(record, ct);
        if (requireCompleteScope)
            await EnsureUniqueGrant(record, ct);
    }

    public async Task PrepareStandingStepAsync(WorkflowInstance instance, CancellationToken ct = default)
    {
        if (!FunctionAssignmentNames.IsFunctionAssignment(instance.WorkflowDefinition))
            return;

        var record = FunctionAssignmentParser.Parse(instance);
        await CopyInstitutionFromOrgUnit(instance, record, ct);
        record = FunctionAssignmentParser.Parse(instance);

        if (!string.IsNullOrWhiteSpace(record.Status))
            return;

        if (!record.HasCompleteScope)
            return;

        instance.Properties[FunctionAssignmentNames.Status] = FunctionAssignmentNames.Active;
        try
        {
            await ValidateAsync(instance, requireCompleteScope: true, ct);
        }
        catch (InvalidWorkflowStateException ex) when (ex.Code is "DuplicateAssignment"
                                                           or "DuplicateAssignmentReactivate")
        {
            instance.Properties.Remove(FunctionAssignmentNames.Status);
            return;
        }
        catch
        {
            instance.Properties.Remove(FunctionAssignmentNames.Status);
            throw;
        }

        await store.SetAssignmentProperty(instance, FunctionAssignmentNames.Status,
            FunctionAssignmentNames.Active, ct);
    }

    public async Task AfterSaveAsync(WorkflowInstance instance, FunctionAssignmentRecord? previous,
        CancellationToken ct = default)
    {
        if (!FunctionAssignmentNames.IsFunctionAssignment(instance.WorkflowDefinition))
            return;

        var current = FunctionAssignmentParser.Parse(instance);
        await CopyInstitutionFromOrgUnit(instance, current, ct);
        current = FunctionAssignmentParser.Parse(instance);

        var functions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var departments = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Track(FunctionAssignmentRecord? row)
        {
            if (row?.Function == null || row.ScopeDepartmentId == null)
                return;
            functions.Add(row.Function);
            departments.Add(row.ScopeDepartmentId);
        }

        Track(previous);
        Track(current);

        // TODO(engine): department holder lists from YAML OnSave effects instead of this rebuild.
        foreach (var function in functions)
        foreach (var departmentId in departments)
            await store.RebuildDepartmentHolders(function, departmentId, ct);

        if (!string.IsNullOrWhiteSpace(current.PersonUserName))
            userService.InvalidateRoles(current.PersonUserName);
        if (!string.IsNullOrWhiteSpace(previous?.PersonUserName) &&
            !string.Equals(previous.PersonUserName, current.PersonUserName, StringComparison.OrdinalIgnoreCase))
            userService.InvalidateRoles(previous.PersonUserName);
    }

    // Faculties have Department.Institution UvA/HvA; copy onto the assignment.
    // Cross-institution units have no parent; leave the user's UvA/HvA pick.
    private async Task CopyInstitutionFromOrgUnit(WorkflowInstance instance, FunctionAssignmentRecord current,
        CancellationToken ct)
    {
        if (!FunctionAssignmentNames.UnitScopeFunctions.Contains(current.Function ?? ""))
            return;
        if (string.IsNullOrWhiteSpace(current.OrgUnitId))
            return;

        var institutionId = await store.FindInstitutionInstanceIdForOrgUnit(current.OrgUnitId, ct);
        if (string.IsNullOrWhiteSpace(institutionId) ||
            string.Equals(institutionId, current.InstitutionId, StringComparison.OrdinalIgnoreCase))
            return;

        await store.SetAssignmentProperty(instance, FunctionAssignmentNames.Institution, institutionId, ct);
    }

    private static void EnsureStatus(FunctionAssignmentRecord record, bool requireCompleteScope)
    {
        if (string.IsNullOrWhiteSpace(record.Status))
        {
            if (requireCompleteScope)
            {
                throw new InvalidWorkflowStateException(record.InstanceId, "AssignmentStatusRequired",
                    "Status must be Active or Revoked before the assignment can take effect.");
            }

            return;
        }

        if (record.IsActive || record.IsRevoked)
            return;
        throw new InvalidWorkflowStateException(record.InstanceId, "InvalidAssignmentStatus",
            "Status must be Active or Revoked.");
    }

    private static void EnsureFunction(FunctionAssignmentRecord record)
    {
        if (string.IsNullOrWhiteSpace(record.Function))
            throw new InvalidWorkflowStateException(record.InstanceId, "FunctionRequired", "Function is required.");
    }

    private static void EnsureImHasOrgUnit(FunctionAssignmentRecord record, bool requireCompleteScope)
    {
        if (!string.Equals(record.Function, FunctionAssignmentNames.IM, StringComparison.OrdinalIgnoreCase))
            return;
        if (!requireCompleteScope || !string.IsNullOrWhiteSpace(record.OrgUnitId))
            return;
        throw new InvalidWorkflowStateException(record.InstanceId, "OrgUnitRequired",
            "IM assignments require an organisational unit.");
    }

    // TODO(engine): named catalogue count / uniqueness so last-SystemAdmin is not C# DSL.
    private async Task EnsureLastSystemAdmin(FunctionAssignmentRecord record, CancellationToken ct)
    {
        if (!string.Equals(record.Function, FunctionAssignmentNames.SystemAdmin,
                StringComparison.OrdinalIgnoreCase))
            return;
        if (record.IsActive)
            return;

        var activeAdmins = (await store.GetAll(ct))
            .Where(a => a.IsActive &&
                        string.Equals(a.Function, FunctionAssignmentNames.SystemAdmin,
                            StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(a.InstanceId, record.InstanceId, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (activeAdmins.Count == 0)
        {
            throw new InvalidWorkflowStateException(record.InstanceId, "LastSystemAdmin",
                "Add another SystemAdmin before revoking this one (including before revoking your own assignment).");
        }
    }

    // TODO(engine): entity uniqueness: key on person+function+institution+orgUnit.
    // ADR 0031 exists() is related objects already on this instance, not catalogue search.
    private async Task EnsureUniqueGrant(FunctionAssignmentRecord record, CancellationToken ct)
    {
        if (!record.IsActive)
            return;
        if (string.IsNullOrWhiteSpace(record.PersonUserName) || string.IsNullOrWhiteSpace(record.Function))
            return;

        var function = record.Function ?? "";
        var needsScope = !string.Equals(function, FunctionAssignmentNames.SystemAdmin,
            StringComparison.OrdinalIgnoreCase);
        if (needsScope && string.IsNullOrWhiteSpace(record.ScopeDepartmentId))
            return;

        var duplicate = (await store.GetForPerson(record.PersonUserName, ct))
            .FirstOrDefault(a =>
                !string.Equals(a.InstanceId, record.InstanceId, StringComparison.OrdinalIgnoreCase) &&
                a.SameGrantAs(record));
        if (duplicate == null)
            return;

        if (duplicate.IsActive)
        {
            throw new InvalidWorkflowStateException(record.InstanceId, "DuplicateAssignment",
                "This person already has an active assignment for this function and scope.");
        }

        throw new InvalidWorkflowStateException(record.InstanceId, "DuplicateAssignmentReactivate",
            "This person already has this assignment. Reactivate that record instead of creating a new one.");
    }

    private async Task EnsureNotRegrantingRevokedSystemAdmin(FunctionAssignmentRecord record, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(record.PersonUserName))
            return;

        var existing = await store.GetForPerson(record.PersonUserName, ct);
        var revokedAdmin = existing.Any(a =>
            string.Equals(a.Function, FunctionAssignmentNames.SystemAdmin, StringComparison.OrdinalIgnoreCase) &&
            a.IsRevoked);
        if (revokedAdmin && !existing.Any(a =>
                a.IsActive &&
                string.Equals(a.Function, FunctionAssignmentNames.SystemAdmin, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidWorkflowStateException(record.InstanceId, "BootstrapRegrantBlocked",
                "This person was already revoked as SystemAdmin; bootstrap will not grant the role again.");
        }
    }
}