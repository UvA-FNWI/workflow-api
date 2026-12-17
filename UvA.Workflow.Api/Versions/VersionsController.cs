using Microsoft.AspNetCore.Authorization;
using UvA.Workflow.Api.Authentication;
using UvA.Workflow.Api.Infrastructure;

namespace UvA.Workflow.Api.Versions;

[ApiExplorerSettings(IgnoreApi = true)]
[Authorize(AuthenticationSchemes = WorkflowAuthenticationDefaults.AnyScheme)]
public class VersionsController(
    ModelServiceResolver modelServiceResolver,
    WorkflowConfigLoader configLoader,
    RightsService rightsService,
    IOptions<WorkflowSourceOptions> options,
    ConfigChangeFeed changeFeed,
    ILogger<VersionsController> logger,
    IEnumerable<UserSourceType> userSourceTypes)
    : ApiControllerBase
{
    /// Local development stream; sends the current revision and subsequent successful baseline installs.
    [HttpGet("Events")]
    public IResult Events(CancellationToken ct)
    {
        if (!options.Value.WatchLocalChanges || string.IsNullOrWhiteSpace(options.Value.LocalPath))
            return TypedResults.NotFound();

        Response.Headers.CacheControl = "no-cache";
        Response.Headers["X-Accel-Buffering"] = "no";
        return TypedResults.ServerSentEvents(changeFeed.Listen(ct), eventType: "config-changed");
    }

    /// Reload the default version from the configured source.
    [HttpPost("Reload")]
    public async Task<ActionResult> Reload(CancellationToken ct = default)
    {
        if (!await rightsService.Can(RoleAction.AccessGlobalAdminTools, ct))
            return Forbidden();
        try
        {
            await configLoader.LoadBaselineAsync();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error reloading baseline config");
            return BadRequest(ex.Message);
        }

        return Ok();
    }

    /// Load a branch as a named preview version; send it back in the Workflow-Version header to view it.
    [HttpPost("Branch")]
    public async Task<ActionResult<string>> LoadBranch([FromQuery] string @ref, CancellationToken ct = default)
    {
        if (!await rightsService.Can(RoleAction.AccessGlobalAdminTools, ct))
            return Forbidden();
        if (string.IsNullOrWhiteSpace(@ref))
            return BadRequest("ref is required");
        try
        {
            await configLoader.LoadBranchAsync(@ref);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error loading branch {Ref}", @ref);
            return BadRequest(ex.Message);
        }

        return Ok(@ref);
    }

    /// Upload checkout-relative yaml files and Layouts/default.html as a named preview version.
    [HttpPost("{version}")]
    public async Task<ActionResult> CreateVersion(string version, [FromBody] Dictionary<string, string> files,
        CancellationToken ct = default)
    {
        if (!await rightsService.Can(RoleAction.AccessGlobalAdminTools, ct))
            return Forbidden();
        try
        {
            var normalizedFiles = files.ToDictionary(
                entry => entry.Key.Replace('\\', '/').Trim('/'),
                entry => entry.Value,
                StringComparer.Ordinal);
            if (!normalizedFiles.TryGetValue(WorkflowConfigLoader.LayoutPath, out var layout) ||
                string.IsNullOrWhiteSpace(layout))
                return BadRequest($"Uploaded version must provide {WorkflowConfigLoader.LayoutPath}");

            var yamlFiles = normalizedFiles
                .Where(entry => entry.Key.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase))
                .ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
            if (yamlFiles.Count == 0)
                return BadRequest("Uploaded version must provide workflow .yaml files");

            var parser = new ModelParser(new DictionaryProvider(yamlFiles), userSourceTypes);
            modelServiceResolver.AddOrUpdate(version, parser, layout);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error parsing model for version {Version}", version);
            return BadRequest(ex.Message);
        }

        logger.LogInformation("Installed uploaded config version {Version}", version);
        return Ok();
    }

    /// Version names as a string[] (consumed by the workflow-ui version selector).
    [HttpGet]
    public ActionResult<IEnumerable<string>> GetVersions()
        => Ok(modelServiceResolver.GetVersions().Select(v => v.Name));

    /// Every config file for the version selected by the Workflow-Version header, keyed by
    /// repo-root-relative path. Feed the result straight back to POST /Versions/{version} to preview an edit.
    [HttpGet("Files")]
    public async Task<ActionResult<Dictionary<string, string>>> GetFiles(CancellationToken ct = default)
    {
        if (!await rightsService.Can(RoleAction.AccessGlobalAdminTools, ct))
            return Forbidden();
        return Ok(modelServiceResolver.ResolveFiles());
    }

    /// Version names plus provenance (commit + load time).
    [HttpGet("Details")]
    public ActionResult<IReadOnlyCollection<VersionInfo>> GetVersionDetails()
        => Ok(modelServiceResolver.GetVersions());
}