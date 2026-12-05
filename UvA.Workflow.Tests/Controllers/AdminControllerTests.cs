using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using UvA.Workflow.Api.Admin;
using UvA.Workflow.Api.Infrastructure;
using UvA.Workflow.Tests.Controllers.Helpers;

namespace UvA.Workflow.Tests.Controllers;

public class AdminControllerTests : ControllerTestsBase
{
    [Fact]
    public async Task SyncAppRoles_ThrowsUnauthorized_WhenNoAdminRights()
    {
        var controller = BuildController(["Student"]);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => controller.SyncAppRoles());
    }

    [Fact]
    public async Task SyncAppRoles_ReturnsGone_WhenAuthorized()
    {
        var controller = BuildController(["Api"]);

        var result = await controller.SyncAppRoles();

        var objectResult = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status410Gone, objectResult.StatusCode);
        var error = Assert.IsType<Error>(objectResult.Value);
        Assert.Equal("AppRoleSyncRemoved", error.ErrorCode);
    }

    private AdminController BuildController(string[] roles)
    {
        MockCurrentUser(roles);
        return new AdminController(_rightsService);
    }
}