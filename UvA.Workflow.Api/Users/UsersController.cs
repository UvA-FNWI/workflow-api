using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Logging;
using UvA.Workflow.Api.Authentication;
using UvA.Workflow.Api.Infrastructure;
using UvA.Workflow.Api.Users.Dtos;
using UvA.Workflow.Users;

namespace UvA.Workflow.Api.Users;

public class UsersController(
    IUserService userService,
    IUserRepository userRepository,
    IWorkflowInstanceRepository workflowInstanceRepository,
    RightsService rightsService,
    IEduIdUserService eduIdUserService,
    IExternalUserService externalUserService,
    HttpContextCurrentUserAccessor realUserAccessor,
    UserImpersonationTokenService userImpersonationTokenService,
    ExternalUserEmailUpdateService externalUserEmailUpdateService,
    ILogger<UsersController> logger,
    UserImpersonationPolicy? impersonationPolicy = null) : ApiControllerBase
{
    private const string ValidEmailStatus = "Valid";
    private const string ManualUserInternalEmailCode = "ManualUserInternalEmail";
    private const string ManualUserEmailAlreadyExistsCode = "ManualUserEmailAlreadyExists";
    private const string InvalidEmailAddressCode = "InvalidEmailAddress";
    private const string ImpersonationTargetNotFoundCode = "ImpersonationTargetNotFound";
    private const string UserNotInAnswerCode = "UserNotInAnswer";

    private const string InternalEmailMessage = "Internal email address";
    private const string DuplicateEmailMessage = "Email already exists";
    private const string InvalidEmailMessage = "Invalid email address";
    private const string ImpersonationTargetNotFoundMessage = "User has no workflow account yet";

    private static readonly EmailAddressAttribute EmailAddressAttribute = new();

    /// <summary>
    /// Returns the currently authenticated user.
    /// </summary>
    [HttpGet("Me")]
    public async Task<ActionResult<UserDto>> GetLoggedInUser(CancellationToken ct)
    {
        var user = await userService.GetCurrentUser(ct);
        if (user == null)
            return UserNotFound;

        var roles = await userService.GetRolesOfCurrentUser(ct);
        return Ok(UserDto.Create(user, impersonationPolicy?.IsSuperAdmin(roles) == true));
    }

    [HttpPost]
    public async Task<ActionResult<UserDto>> Create([FromBody] CreateUserDto dto, CancellationToken ct)
    {
        await rightsService.EnsureAuthorizedForAction(RoleAction.ViewAdminTools);

        var emailValidationResult = await ValidateEmail(dto.Email, ct);
        if (emailValidationResult != null)
            return emailValidationResult;

        var user = new User
        {
            UserName = dto.UserName,
            DisplayName = dto.DisplayName,
            Email = dto.Email.Trim(),
            PreferredLanguage = dto.PreferredLanguage,
            Organization = dto.Organization
        };

        await userRepository.Create(user, ct);
        var userDto = UserDto.Create(user);

        return CreatedAtAction(nameof(GetById), new { id = user.Id }, userDto);
    }

    [HttpPost("VerifyEmail")]
    public async Task<ActionResult<VerifyEmailResponse>> VerifyEmail(
        [FromBody] VerifyEmailRequest? request,
        CancellationToken ct)
    {
        var email = request?.Email.Trim() ?? string.Empty;
        var emailValidationResult = await ValidateEmail(email, ct);
        if (emailValidationResult != null)
            return emailValidationResult;

        return Ok(new VerifyEmailResponse(email, ValidEmailStatus));
    }

    [HttpGet("{id}")]
    public async Task<ActionResult<UserDto>> GetById(string id, CancellationToken ct)
    {
        var user = await userRepository.GetById(id, ct);
        if (user == null)
            return UserNotFound;

        return Ok(UserDto.Create(user));
    }

    [HttpPut("{id}")]
    public async Task<ActionResult<UserDto>> UpdateExternalUser(
        string id,
        [FromBody] UpdateUserEmailDto dto,
        CancellationToken ct)
    {
        var instance = await workflowInstanceRepository.GetById(dto.InstanceId, ct);
        if (instance == null)
            return WorkflowInstanceNotFound;

        if (id != dto.ExternalUser.UserId)
            return Unprocessable("UserIdMismatch",
                "The user ID in the URL does not match the user ID in the request body");

        var user = await userRepository.GetById(id, ct);
        if (user == null)
            return UserNotFound;

        if (!UserProviderKeys.IsExternal(user.ProviderKey) || user.InvitationState is UserInvitationState.Completed)
        {
            return Unprocessable(
                "UserUpdateNotAllowed",
                "User information can only be updated for external users that do not have an active account");
        }

        var updatePlan = await externalUserEmailUpdateService.PrepareAnswerReferenceUpdate(instance, user, ct);
        switch (updatePlan.Result)
        {
            case ExternalUserEmailAnswerUpdateResult.UserNotInAnswer:
                return Unprocessable(UserNotInAnswerCode, UserNotInAnswerCode);
            case ExternalUserEmailAnswerUpdateResult.Forbidden:
                return Forbidden();
        }

        try
        {
            await externalUserService.CreateOrUpdateExternalUser(
                dto.ExternalUser.DisplayName, dto.ExternalUser.Email,
                dto.ExternalUser.Organization, dto.ExternalUser.UserId, ct);
        }
        catch (ExternalUserCreationException ex)
        {
            return MapExternalUserCreationError(ex);
        }

        var refreshedUser = await userRepository.GetById(id, ct);
        if (refreshedUser == null)
            return UserNotFound;

        await externalUserEmailUpdateService.UpdateAnswerReferences(updatePlan, refreshedUser, instance, ct);

        return Ok(UserDto.Create(refreshedUser));
    }

    [HttpGet("Find")]
    public async Task<ActionResult<IEnumerable<UserSearchResultDto>>> Find(string query,
        [FromQuery] bool includeExternalUsers = true, CancellationToken ct = default)
    {
        var searchResults = await userService.FindUsers(query, includeExternalUsers, ct);
        return Ok(searchResults.Select(UserSearchResultDto.Create));
    }

    [HttpGet("FindImpersonationTargets")]
    public async Task<ActionResult<IEnumerable<UserSearchResultDto>>> FindImpersonationTargets(string query,
        CancellationToken ct)
    {
        var realName = realUserAccessor.GetCurrentUserName();
        if (string.IsNullOrWhiteSpace(realName))
            return UserNotFound;
        if (impersonationPolicy == null || !await CanImpersonate(realName, ct))
            return Forbidden();

        var users = await impersonationPolicy.Provider.FindUsers(query, impersonationPolicy.SearchSource, ct);
        return Ok(users.Where(user => !user.IsExternal)
            .DistinctBy(user => user.UserName, StringComparer.OrdinalIgnoreCase)
            .Select(UserSearchResultDto.Create));
    }

    /// <summary>
    /// Starts impersonating another user. Returns a signed token the client sends back via
    /// the <c>X-User-Impersonation</c> header; from then on the API resolves the current user as the
    /// target. The real admin keeps their SurfConext identity, so authorisation here always checks the
    /// admin even when an impersonation is already active (enabling re-targeting, blocking escalation).
    /// </summary>
    [HttpPost("Impersonate")]
    public async Task<ActionResult<UserImpersonationStartedDto>> Impersonate(
        [FromBody] StartUserImpersonationDto dto, CancellationToken ct)
    {
        var realName = realUserAccessor.GetCurrentUserName();
        if (string.IsNullOrWhiteSpace(realName))
            return UserNotFound;

        if (!await CanImpersonate(realName, ct))
            return Forbidden();

        var target = await userService.GetUser(dto.UserName, ct);
        if (target == null)
            return NotFound(ImpersonationTargetNotFoundCode, ImpersonationTargetNotFoundMessage);

        var token = userImpersonationTokenService.CreateToken(realName, target.UserName);
        logger.LogInformation("{Admin} started impersonating {Target}", realName, target.UserName);

        return Ok(new UserImpersonationStartedDto(token.Value, token.ExpiresAtUtc));
    }

    private async Task<bool> CanImpersonate(string realName, CancellationToken ct)
    {
        if (impersonationPolicy == null)
            return false;

        var realUser = await userService.GetUser(realName, ct);
        return realUser != null && impersonationPolicy.IsSuperAdmin(await userService.GetRoles(realUser, ct));
    }

    private async Task<ObjectResult?> ValidateEmail(string email, CancellationToken ct)
    {
        var trimmedEmail = email.Trim();
        if (!EmailAddressAttribute.IsValid(trimmedEmail))
            return BadRequest(InvalidEmailAddressCode, InvalidEmailMessage);

        if (eduIdUserService.IsInternalEmailAddress(trimmedEmail))
            return BadRequest(ManualUserInternalEmailCode, InternalEmailMessage);

        var existingUser = await userRepository.GetByEmail(trimmedEmail, ct);
        if (existingUser != null)
            return Conflict(ManualUserEmailAlreadyExistsCode, DuplicateEmailMessage);

        return null;
    }
}