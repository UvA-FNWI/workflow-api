using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Users;

public class FunctionAssignmentBootstrapService(
    IOptions<FunctionAssignmentOptions> options,
    IFunctionAssignmentStore store,
    IUserService userService,
    WorkflowInstanceService workflowInstanceService,
    IFunctionAssignmentStepCompletion stepCompletion,
    ModelService modelService,
    ILogger<FunctionAssignmentBootstrapService> logger,
    ISystemAdminGrantStore? grants = null,
    IConfiguration? config = null)
    : IFunctionAssignmentBootstrapService
{
    public const string PlaceholderEmailDomain = "users.invalid";

    public async Task ApplyAsync(CancellationToken ct = default)
    {
        var uids = options.Value.ParseBootstrapUids();
        if (uids.Count == 0)
            return;

        if (modelService.WorkflowDefinitions.ContainsKey(FunctionAssignmentNames.WorkflowDefinition))
        {
            await ApplyCatalogueAsync(uids, ct);
            return;
        }

        if (!UserProviderSelection.UsesEngineRoleDirectory(config) || grants == null)
        {
            logger.LogInformation(
                "Skipping SystemAdmin bootstrap; roles come from the directory and FunctionAssignment is not in this config");
            return;
        }

        await ApplyEngineAsync(uids, ct);
    }

    private async Task ApplyCatalogueAsync(IReadOnlyList<string> uids, CancellationToken ct)
    {
        var existing = await store.GetAll(ct);
        if (existing.Any(a =>
                string.Equals(a.Function, FunctionAssignmentNames.SystemAdmin,
                    StringComparison.OrdinalIgnoreCase)))
        {
            logger.LogInformation(
                "Skipping SystemAdmin bootstrap; an assignment row already exists (break-glass is first login only)");
            return;
        }

        foreach (var uid in uids)
        {
            var user = await userService.AddOrUpdateUser(uid, uid, PlaceholderEmail(uid),
                UserProviderKeys.Internal, null, null, ct);

            var instance = await workflowInstanceService.Create(
                FunctionAssignmentNames.WorkflowDefinition,
                createdBy: null,
                ct,
                initialProperties: new Dictionary<string, BsonValue>
                {
                    [FunctionAssignmentNames.Person] = InstanceUser.FromUser(user).ToBsonDocument(),
                    [FunctionAssignmentNames.Function] = FunctionAssignmentNames.SystemAdmin,
                    [FunctionAssignmentNames.Status] = FunctionAssignmentNames.Active
                });

            await stepCompletion.TryCompleteAssignmentStepAsync(instance, user, ct);

            logger.LogInformation("Bootstrapped SystemAdmin assignment for {Uid}", uid);
        }
    }

    private async Task ApplyEngineAsync(IReadOnlyList<string> uids, CancellationToken ct)
    {
        if (await grants!.HasAny(ct))
        {
            logger.LogInformation(
                "Skipping SystemAdmin bootstrap; an engine grant already exists (break-glass is first login only)");
            return;
        }

        if (!modelService.Roles.ContainsKey(FunctionAssignmentNames.SystemAdmin))
        {
            logger.LogWarning(
                "Bootstrap uids are set but this config has no Common/Roles/{Role}.yaml; the grant has no actions until that role exists",
                FunctionAssignmentNames.SystemAdmin);
        }

        foreach (var uid in uids)
        {
            await userService.AddOrUpdateUser(uid, uid, PlaceholderEmail(uid),
                UserProviderKeys.Internal, null, null, ct);
            await grants.Add(uid, createdBy: null, ct);
            userService.InvalidateRoles(uid);
            logger.LogInformation("Bootstrapped engine SystemAdmin grant for {Uid}", uid);
        }
    }

    internal static string PlaceholderEmail(string uid) => $"{uid}@{PlaceholderEmailDomain}";
}