using UvA.Workflow.Api.Infrastructure;
using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Api.Admin;

public class AdminController(RightsService rightsService) : ApiControllerBase
{
    /// <summary>
    /// Retired. Organisational functions live on FunctionAssignment (ADR 0043).
    /// </summary>
    [HttpPost("SyncAppRoles")]
    public async Task<ActionResult> SyncAppRoles()
    {
        await rightsService.EnsureAuthorizedForAction(RoleAction.ViewAdminTools);
        return Gone("AppRoleSyncRemoved",
            "Organisational functions are assigned in this application (FunctionAssignment). Entra app-role sync is removed.");
    }
}