using UvA.LTI;

namespace UvA.Workflow.Api.Authentication.CanvasLti;

public class CanvasClaimsResolver(
    IUserService userService,
    CanvasLaunchTargetResolver targetResolver)
    : ILtiClaimsResolver
{
    public async Task<Dictionary<string, object>> ResolveClaims(LtiPrincipal principal)
    {
        var launchInfo = CanvasLaunchInfo.FromPrincipal(principal);
        var organization = await userService.GetOrganizationForUser(launchInfo.UvanetId);

        var existingUser = await userService.GetUser(launchInfo.UvanetId, CancellationToken.None);
        var existingPicture = existingUser?.Picture;
        var displayName = launchInfo.DisplayName;
        if (string.Equals(displayName, launchInfo.UvanetId, StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(existingUser?.DisplayName))
            displayName = existingUser.DisplayName;

        var user = await userService.AddOrUpdateUser(
            launchInfo.UvanetId,
            displayName,
            launchInfo.Email,
            UserProviderKeys.Internal,
            organization,
            launchInfo.Picture);

        if (launchInfo.Picture != null && existingPicture != launchInfo.Picture)
            await userService.SyncUserInInstances(user, [u => u.Picture!], CancellationToken.None);

        var target = await targetResolver.ResolveTarget(user, launchInfo, CancellationToken.None);

        return new Dictionary<string, object>
        {
            [CanvasClaimTypes.Email] = user.Email,
            [CanvasClaimTypes.FamilyName] = "",
            [CanvasClaimTypes.GivenName] = user.DisplayName,
            [CanvasClaimTypes.Locale] = launchInfo.Locale,
            [CanvasClaimTypes.Name] = user.DisplayName,
            [CanvasClaimTypes.Role] = launchInfo.IsTeacher ? "Teacher" : "Student",
            [CanvasClaimTypes.Target] = target,
            [CanvasClaimTypes.UvanetId] = launchInfo.UvanetId
        };
    }
}