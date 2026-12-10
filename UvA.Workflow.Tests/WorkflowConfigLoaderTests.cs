using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using UvA.Workflow.Api.Infrastructure;
using UvA.Workflow.Api.Migrations;
using UvA.Workflow.Api.Versions;
using UvA.Workflow.Migrations;
using UvA.Workflow.Notifications;
using UvA.Workflow.Tests.Helpers;
using UvA.Workflow.Users;
using UvA.Workflow.WorkflowInstances;
using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Tests;

public class WorkflowConfigLoaderTests
{
    // The fixtures dir mirrors a config-repo checkout root (Common/, Layouts/, workflow folders).
    private static readonly string FixturesRoot = UnitTestsHelpers.FixturesPath;

    private static ModelServiceResolver CreateResolver(IHttpContextAccessor? accessor = null)
        => new(accessor ?? new Mock<IHttpContextAccessor>().Object);

    private static WorkflowConfigLoader CreateLoader(ModelServiceResolver resolver, WorkflowSourceOptions opts,
        HttpMessageHandler? handler = null, IConfiguredMigrationRunner? migrationRunner = null,
        bool migrationsEnabled = true, ConfigChangeFeed? changeFeed = null)
    {
        var factory = new Mock<IHttpClientFactory>();
        if (handler is not null)
            factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(new HttpClient(handler));

        migrationRunner ??= Mock.Of<IConfiguredMigrationRunner>(runner =>
            runner.Run(It.IsAny<ModelParser>(), It.IsAny<CancellationToken>()) == Task.CompletedTask);
        return new WorkflowConfigLoader(factory.Object, resolver, migrationRunner,
            Options.Create(new ConfiguredMigrationOptions { Enabled = migrationsEnabled }), Options.Create(opts),
            changeFeed ?? new ConfigChangeFeed(),
            NullLogger<WorkflowConfigLoader>.Instance, []);
    }

    private static WorkflowSourceOptions RepoOptions()
        => new() { RepoUrl = "https://github.com/owner/repo", Ref = "main" };

    [Theory]
    [InlineData("AccessGlobalAdminTools", "condition: { name: Restricted }")]
    [InlineData("ImpersonateUsers", "workflowDefinition: Project")]
    [InlineData("ImpersonateUsers", "steps: [Start]")]
    [InlineData("AccessGlobalAdminTools", "form: Example")]
    public void GlobalAdminActions_RejectConditionsAndScope(string action, string restriction)
    {
        var provider = new DictionaryProvider(new Dictionary<string, string>
        {
            ["Common/Roles/Admin.yaml"] = $"name: Admin\nactions:\n  - type: {action}\n    {restriction}\n"
        });

        var error = Assert.Throws<InvalidOperationException>(() => new ModelParser(provider));

        Assert.Contains(action, error.Message);
        Assert.Contains("unconditional", error.Message);
    }

    [Fact]
    public async Task LocalBaseline_NotifiesOnlyAfterSuccessfulInstallAndRecoversAfterInvalidYaml()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "Projects", "Project");
        Directory.CreateDirectory(project);
        Directory.CreateDirectory(Path.Combine(root, "Layouts"));
        var entity = Path.Combine(project, "Entity.yaml");
        const string validYaml = "name: Project\ntitlePlural: Projects\nproperties: []\n";
        await File.WriteAllTextAsync(entity, validYaml);
        await File.WriteAllTextAsync(Path.Combine(root, "Layouts", "default.html"), "<html></html>");
        try
        {
            var feed = new ConfigChangeFeed();
            var resolver = CreateResolver();
            var loader = CreateLoader(resolver,
                new WorkflowSourceOptions { LocalPath = root, WatchLocalChanges = true }, changeFeed: feed);
            using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await using var browser = feed.Listen(ct.Token).GetAsyncEnumerator();
            Assert.True(await browser.MoveNextAsync());
            var initial = browser.Current;

            await loader.LoadBaselineAsync();
            Assert.True(await browser.MoveNextAsync());
            Assert.NotEqual(initial, browser.Current);
            Assert.True(resolver.Contains(""));
            var previousModel = resolver.Resolve().ModelService.WorkflowDefinitions;
            var previous = browser.Current;

            var pending = browser.MoveNextAsync().AsTask();
            await File.WriteAllTextAsync(entity, "invalid: [");
            await Assert.ThrowsAnyAsync<Exception>(() => loader.LoadBaselineAsync());
            Assert.False(pending.IsCompleted);
            Assert.Same(previousModel, resolver.Resolve().ModelService.WorkflowDefinitions);

            await File.WriteAllTextAsync(entity, validYaml);
            await loader.LoadBaselineAsync();
            Assert.True(await pending);
            Assert.NotEqual(previous, browser.Current);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task LocalBaseline_DoesNotNotifyWhenWatchingIsDisabled()
    {
        var feed = new ConfigChangeFeed();
        using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var browser = feed.Listen(ct.Token).GetAsyncEnumerator();
        Assert.True(await browser.MoveNextAsync());
        var pending = browser.MoveNextAsync().AsTask();

        await CreateLoader(CreateResolver(), new WorkflowSourceOptions { LocalPath = FixturesRoot },
            changeFeed: feed).LoadBaselineAsync();

        Assert.False(pending.IsCompleted);
        ct.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
    }

    [Theory]
    [InlineData(false, "local-checkout")]
    [InlineData(true, null)]
    [InlineData(true, " ")]
    public void Events_RequiresWatchingAndLocalCheckout(bool watching, string? localPath)
    {
        var controller = CreateVersionsController(CreateResolver(), new WorkflowSourceOptions
        {
            WatchLocalChanges = watching,
            LocalPath = localPath
        });

        Assert.IsType<Microsoft.AspNetCore.Http.HttpResults.NotFound>(controller.Events(CancellationToken.None));
    }

    [Fact]
    public void Events_Enabled_ReturnsAnUnbufferedSseStream()
    {
        var controller = CreateVersionsController(CreateResolver(), new WorkflowSourceOptions
        {
            WatchLocalChanges = true,
            LocalPath = FixturesRoot
        });
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };

        Assert.IsType<Microsoft.AspNetCore.Http.HttpResults.ServerSentEventsResult<string>>(
            controller.Events(CancellationToken.None));
        Assert.Equal("no-cache", controller.Response.Headers.CacheControl);
        Assert.Equal("no", controller.Response.Headers["X-Accel-Buffering"]);
    }

    [Fact]
    public async Task LoadBaseline_FromLocalCheckout_LoadsProjectsAndLayout()
    {
        var resolver = CreateResolver();

        await CreateLoader(resolver, new WorkflowSourceOptions { LocalPath = FixturesRoot }).LoadBaselineAsync();

        var config = resolver.Resolve();
        Assert.True(config.ModelService.WorkflowDefinitions.ContainsKey("Project"));
        Assert.Contains(resolver.GetVersions(), v => v.Name == "");
        Assert.Equal(File.ReadAllText(Path.Combine(FixturesRoot, "Layouts", "default.html")),
            config.DefaultMailLayout);
    }

    [Fact]
    public async Task LoadBaseline_RunsConfiguredMigrationsBeforeInstallingModel()
    {
        var runner = new Mock<IConfiguredMigrationRunner>();
        runner.Setup(value => value.Run(It.IsAny<ModelParser>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        var resolver = CreateResolver();

        await CreateLoader(resolver, new WorkflowSourceOptions { LocalPath = FixturesRoot },
            migrationRunner: runner.Object).LoadBaselineAsync();

        runner.Verify(value => value.Run(It.IsAny<ModelParser>(), It.IsAny<CancellationToken>()),
            Times.Once);
        Assert.True(resolver.Contains(""));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MigrationFailure_PreservesPreviousBaselineAndKeepsRevisionEligibleForRetry(bool exhausted)
    {
        Exception error = exhausted
            ? new MigrationRetryLimitException("Project:rename-title", 3, 3)
            : new TimeoutException("Migration timed out");
        var runner = new Mock<IConfiguredMigrationRunner>();
        runner.SetupSequence(value => value.Run(It.IsAny<ModelParser>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask).ThrowsAsync(error).ThrowsAsync(error);
        var github = new FakeGitHub("sha-1");
        var resolver = CreateResolver();
        var loader = CreateLoader(resolver, RepoOptions(), github.Handler(), runner.Object);
        await loader.LoadBaselineAsync();
        var previous = resolver.Resolve();
        github.Sha = "sha-2";

        for (var attempt = 0; attempt < 2; attempt++)
        {
            Assert.Same(error, await Assert.ThrowsAnyAsync<Exception>(() => loader.ReloadBaselineIfChangedAsync()));
            Assert.Equal("sha-1", Assert.Single(resolver.GetVersions()).Commit);
            Assert.Same(previous.ModelService.WorkflowDefinitions, resolver.Resolve().ModelService.WorkflowDefinitions);
        }

        runner.Verify(value => value.Run(It.IsAny<ModelParser>(), It.IsAny<CancellationToken>()), Times.Exactly(3));
    }

    [Fact]
    public async Task LoadBranch_DoesNotRunConfiguredMigrations()
    {
        var runner = new Mock<IConfiguredMigrationRunner>();
        var resolver = CreateResolver();

        await CreateLoader(resolver, RepoOptions(), new FakeGitHub("sha-1").Handler(), runner.Object)
            .LoadBranchAsync("feature/x");

        runner.Verify(value => value.Run(It.IsAny<ModelParser>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task LoadBaseline_WhenConfiguredMigrationsAreDisabled_DoesNotRunThem()
    {
        var runner = new Mock<IConfiguredMigrationRunner>();
        var resolver = CreateResolver();

        await CreateLoader(resolver, new WorkflowSourceOptions { LocalPath = FixturesRoot },
            migrationRunner: runner.Object, migrationsEnabled: false).LoadBaselineAsync();

        runner.Verify(value => value.Run(It.IsAny<ModelParser>(), It.IsAny<CancellationToken>()),
            Times.Never);
        Assert.True(resolver.Contains(""));
    }

    [Fact]
    public void Resolve_SelectsLayoutByWorkflowVersionAndFallsBackToBaseline()
    {
        var context = new DefaultHttpContext();
        var resolver = CreateResolver(new HttpContextAccessor { HttpContext = context });
        var parser = UnitTestsHelpers.CreateModelParser();
        resolver.AddOrUpdate("", parser, "baseline layout", kind: VersionKind.Baseline);
        resolver.AddOrUpdate("feature/x", parser, "branch layout", kind: VersionKind.Branch);

        context.Request.Headers[ModelServiceResolver.VersionHeader] = "feature/x";
        Assert.Equal("branch layout", resolver.Resolve().DefaultMailLayout);

        context.Request.Headers[ModelServiceResolver.VersionHeader] = "missing";
        Assert.Equal("baseline layout", resolver.Resolve().DefaultMailLayout);

        context.Request.Headers.Remove(ModelServiceResolver.VersionHeader);
        Assert.Equal("baseline layout", resolver.Resolve().DefaultMailLayout);
    }

    [Fact]
    public void ResolveFiles_ReturnsYamlAndSelectedVersionLayout()
    {
        var context = new DefaultHttpContext();
        var resolver = CreateResolver(new HttpContextAccessor { HttpContext = context });
        var parser = UnitTestsHelpers.CreateModelParser();
        resolver.AddOrUpdate("", parser, "baseline layout", kind: VersionKind.Baseline);
        resolver.AddOrUpdate("feature/x", parser, "branch layout", kind: VersionKind.Branch);
        context.Request.Headers["Workflow-Version"] = "feature/x";

        var files = resolver.ResolveFiles();

        Assert.Contains("Project/Entity.yaml", files.Keys);
        Assert.Equal("branch layout", files[WorkflowConfigLoader.LayoutPath]);
    }

    [Fact]
    public void ApiScope_UsesResolvedModelAndLayoutFromSameVersion()
    {
        var services = new ServiceCollection();
        services.AddWorkflowCore(new ConfigurationBuilder().Build());
        services.AddWorkflowApiCore();
        using var provider = services.BuildServiceProvider();
        var parser = UnitTestsHelpers.CreateModelParser();
        provider.GetRequiredService<ModelServiceResolver>()
            .AddOrUpdate("", parser, "baseline layout", kind: VersionKind.Baseline);

        using var scope = provider.CreateScope();

        Assert.Same(parser.WorkflowDefinitions,
            scope.ServiceProvider.GetRequiredService<ModelService>().WorkflowDefinitions);
        Assert.Equal("baseline layout",
            scope.ServiceProvider.GetRequiredService<MailTemplateStore>().Default);
    }

    [Fact]
    public async Task LoadBaseline_NoSourceConfigured_Throws()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CreateLoader(CreateResolver(), new WorkflowSourceOptions()).LoadBaselineAsync());
    }

    [Fact]
    public async Task LoadBranch_WithoutUsableRepo_Throws()
    {
        // LocalPath takes precedence over RepoUrl but cannot resolve refs.
        var localPathAndRepo = RepoOptions();
        localPathAndRepo.LocalPath = FixturesRoot;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CreateLoader(CreateResolver(), new WorkflowSourceOptions()).LoadBranchAsync("feature/x"));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CreateLoader(CreateResolver(), localPathAndRepo).LoadBranchAsync("feature/x"));
    }

    [Fact]
    public async Task LoadBranch_InvalidRef_Throws()
    {
        var loader = CreateLoader(CreateResolver(), RepoOptions());

        await Assert.ThrowsAsync<ArgumentException>(() => loader.LoadBranchAsync("x/../../other/repo"));
    }

    [Fact]
    public async Task Startup_ResolvesRefThenDownloadsResolvedCommit()
    {
        var requests = new List<Uri?>();
        var github = new FakeGitHub("sha-1", r => requests.Add(r.RequestUri));
        var resolver = CreateResolver();
        var loader = CreateLoader(resolver, RepoOptions(), github.Handler());

        Assert.True(await loader.LoadBaselineAsync());

        var version = Assert.Single(resolver.GetVersions());
        Assert.Equal("sha-1", version.Commit);
        Assert.True(loader.CanPoll);
        // First a ref -> SHA resolve on the API, then the resolved commit from codeload.
        Assert.Equal("api.github.com", requests[0]?.Host);
        Assert.Equal("codeload.github.com", requests[1]?.Host);
        Assert.EndsWith("/sha-1", requests[1]?.AbsolutePath);
    }

    [Fact]
    public async Task UnchangedBaseline_SkipsDownloadAndPreservesLoadedAt()
    {
        var hosts = new List<string>();
        var github = new FakeGitHub("sha-1", r => hosts.Add(r.RequestUri!.Host));
        var resolver = CreateResolver();
        var loader = CreateLoader(resolver, RepoOptions(), github.Handler());
        await loader.LoadBaselineAsync();
        var loadedAt = Assert.Single(resolver.GetVersions()).LoadedAt;
        hosts.Clear();

        Assert.False(await loader.ReloadBaselineIfChangedAsync());

        // Reload still resolves the SHA (which counts) but skips re-downloading the unchanged commit.
        Assert.Contains("api.github.com", hosts);
        Assert.DoesNotContain("codeload.github.com", hosts);
        Assert.Equal(loadedAt, Assert.Single(resolver.GetVersions()).LoadedAt);
    }

    [Fact]
    public async Task ChangedBaseline_InstallsNewCommit()
    {
        var github = new FakeGitHub("sha-1");
        var resolver = CreateResolver();
        var loader = CreateLoader(resolver, RepoOptions(), github.Handler());
        await loader.LoadBaselineAsync();

        github.Sha = "sha-2";
        Assert.True(await loader.ReloadBaselineIfChangedAsync());

        Assert.Equal("sha-2", Assert.Single(resolver.GetVersions()).Commit);
    }

    [Fact]
    public async Task ChangedBaseline_WithRenamedProperty_IsInstalledNormally()
    {
        var github = new FakeGitHub("sha-1")
        {
            Archive = () => CreatePropertyArchive("Title")
        };
        var resolver = CreateResolver();
        var loader = CreateLoader(resolver, RepoOptions(), github.Handler());
        await loader.LoadBaselineAsync();

        github.Sha = "sha-2";
        github.Archive = () => CreatePropertyArchive("ProjectTitle");

        Assert.True(await loader.ReloadBaselineIfChangedAsync());

        Assert.Equal("sha-2", Assert.Single(resolver.GetVersions()).Commit);
        Assert.Contains(resolver.Resolve().ModelService.WorkflowDefinitions["Project"].Properties,
            property => property.Name == "ProjectTitle");
    }

    [Fact]
    public async Task InvalidChangedArchive_PreservesPreviousModel()
    {
        var github = new FakeGitHub("sha-1");
        var resolver = CreateResolver();
        var loader = CreateLoader(resolver, RepoOptions(), github.Handler());
        await loader.LoadBaselineAsync();
        var previous = Assert.Single(resolver.GetVersions());
        var previousConfig = resolver.Resolve();

        github.Sha = "sha-2";
        github.Archive = CreateInvalidArchive;
        // The bad install never advances the stored SHA, so each retry re-resolves against the last good one.
        await Assert.ThrowsAnyAsync<Exception>(() => loader.ReloadBaselineIfChangedAsync());
        var retained = Assert.Single(resolver.GetVersions());
        await Assert.ThrowsAnyAsync<Exception>(() => loader.ReloadBaselineIfChangedAsync());

        Assert.Equal(previous, retained);
        Assert.Same(previousConfig.ModelService.WorkflowDefinitions,
            resolver.Resolve().ModelService.WorkflowDefinitions);
        Assert.Equal(previousConfig.DefaultMailLayout, resolver.Resolve().DefaultMailLayout);
    }

    [Theory]
    [InlineData("feature/x")]
    [InlineData("v1.2.3")]
    [InlineData("0123456789abcdef0123456789abcdef01234567")]
    public async Task LoadRef_ResolvesRefThenDownloadsResolvedCommit(string @ref)
    {
        var requests = new List<Uri?>();
        var github = new FakeGitHub("resolved-sha", r => requests.Add(r.RequestUri));
        var resolver = CreateResolver();

        await CreateLoader(resolver, RepoOptions(), github.Handler()).LoadBranchAsync(@ref);

        // The ref is resolved on the API (ref stays in the path)...
        Assert.Contains(requests, u => u!.Host == "api.github.com" && u.AbsolutePath.EndsWith($"/commits/{@ref}"));
        // ...then the resolved commit, not the ref, is what we download.
        Assert.Contains(requests, u => u!.Host == "codeload.github.com" && u.AbsolutePath.EndsWith("/resolved-sha"));
        Assert.Contains(resolver.GetVersions(), v => v.Name == @ref && v.Commit == "resolved-sha");
    }

    [Fact]
    public async Task LoadRef_PercentEncodesReservedCharactersInRef()
    {
        Uri? apiUri = null;
        var github = new FakeGitHub("resolved-sha",
            r =>
            {
                if (r.RequestUri!.Host == "api.github.com") apiUri = r.RequestUri;
            });

        await CreateLoader(CreateResolver(), RepoOptions(), github.Handler()).LoadBranchAsync("feature/#123");

        // '#' must be encoded, else the URL treats it as a fragment and GitHub only sees "feature/".
        Assert.EndsWith("/commits/feature/%23123", apiUri?.AbsoluteUri);
        Assert.Empty(apiUri?.Fragment ?? "");
    }

    [Fact]
    public async Task LoadBranch_StoresItsOwnLayout()
    {
        var context = new DefaultHttpContext();
        var resolver = CreateResolver(new HttpContextAccessor { HttpContext = context });
        var loader = CreateLoader(resolver, RepoOptions(), new FakeGitHub("sha-1").Handler());

        await loader.LoadBranchAsync("feature/x");
        context.Request.Headers[ModelServiceResolver.VersionHeader] = "feature/x";

        Assert.Equal(File.ReadAllText(Path.Combine(FixturesRoot, "Layouts", "default.html")),
            resolver.Resolve().DefaultMailLayout);
    }

    [Fact]
    public async Task LoadBranch_WithoutLayout_IsRejected()
    {
        var github = new FakeGitHub("sha-1") { Archive = CreateInvalidArchive };
        var resolver = CreateResolver();

        await Assert.ThrowsAsync<FileNotFoundException>(() =>
            CreateLoader(resolver, RepoOptions(), github.Handler()).LoadBranchAsync("feature/x"));

        Assert.DoesNotContain(resolver.GetVersions(), version => version.Name == "feature/x");
    }

    [Fact]
    public async Task Upload_CheckoutRelativeFiles_InstallsProjectsAndLayout()
    {
        var context = new DefaultHttpContext();
        var resolver = CreateResolver(new HttpContextAccessor { HttpContext = context });

        var result = await CreateVersionsController(resolver).CreateVersion("upload", UploadFiles());
        context.Request.Headers[ModelServiceResolver.VersionHeader] = "upload";
        var config = resolver.Resolve();

        Assert.IsType<OkResult>(result);
        Assert.Contains("Project", config.ModelService.WorkflowDefinitions.Keys);
        Assert.Equal(File.ReadAllText(Path.Combine(FixturesRoot, "Layouts", "default.html")),
            config.DefaultMailLayout);
    }

    [Fact]
    public async Task Upload_WithoutLayout_IsRejected()
    {
        var resolver = CreateResolver();
        var files = UploadFiles();
        files.Remove("Layouts/default.html");

        var result = await CreateVersionsController(resolver).CreateVersion("upload", files);

        Assert.IsType<BadRequestObjectResult>(result);
        Assert.DoesNotContain(resolver.GetVersions(), version => version.Name == "upload");
    }

    [Theory]
    [InlineData("Coordinator")]
    [InlineData("LocalAdmin")]
    public async Task ConfigurationTools_WorkflowAdmin_CannotReadOrChangeConfiguration(string role)
    {
        var context = Request("preview");
        var resolver = CreateResolver(new HttpContextAccessor { HttpContext = context });
        var preview = new ModelParser(new DictionaryProvider(new Dictionary<string, string>
        {
            [$"Common/Roles/{role}.yaml"] = $"name: {role}\nactions:\n  - type: AccessGlobalAdminTools\n"
        }));
        resolver.AddOrUpdate("preview", preview, "preview layout");
        var controller = CreateVersionsController(resolver, role: role);

        var upload = await controller.CreateVersion("upload", UploadFiles());
        var read = await controller.GetFiles();
        var reload = await controller.Reload();
        var branch = await controller.LoadBranch("feature/x");

        Assert.All(new[] { upload, read.Result, reload, branch.Result }, result =>
            Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<ObjectResult>(result).StatusCode));
        Assert.False(resolver.Contains("upload"));
    }

    [Fact]
    public async Task UnchangedPreview_SkipsDownloadAndPreservesLoadedAt()
    {
        var hosts = new List<string>();
        var github = new FakeGitHub("sha-1", r => hosts.Add(r.RequestUri!.Host));
        var resolver = CreateResolver();
        var loader = CreateLoader(resolver, RepoOptions(), github.Handler());
        await loader.LoadBranchAsync("feature/x");
        var loadedAt = Assert.Single(resolver.GetVersions()).LoadedAt;
        hosts.Clear();

        await loader.LoadBranchAsync("feature/x");

        Assert.DoesNotContain("codeload.github.com", hosts);
        Assert.Equal(loadedAt, Assert.Single(resolver.GetVersions()).LoadedAt);
    }

    [Fact]
    public async Task ManualAndBackgroundBaselineReloads_AreSerialized()
    {
        var active = 0;
        var maxActive = 0;
        var call = 0;
        var gate = new object();
        // The first resolve (call 1) installs sha-1; the concurrent reloads re-resolve, and we hold those
        // resolves open long enough to detect any overlap between the two reloads.
        var handler = new StubHttpMessageHandler(async (request, _) =>
        {
            if (request.RequestUri!.Host == "codeload.github.com")
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(CreateArchive()) };

            if (Interlocked.Increment(ref call) > 1)
            {
                lock (gate)
                    maxActive = Math.Max(maxActive, ++active);
                await Task.Delay(50);
                lock (gate)
                    active--;
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("sha-1") };
        });
        var loader = CreateLoader(CreateResolver(), RepoOptions(), handler);
        await loader.LoadBaselineAsync();

        await Task.WhenAll(loader.LoadBaselineAsync(), loader.ReloadBaselineIfChangedAsync());

        Assert.Equal(1, maxActive);
    }

    [Fact]
    public async Task LocalPathBaseline_DisablesPolling()
    {
        var loader = CreateLoader(CreateResolver(), new WorkflowSourceOptions { LocalPath = FixturesRoot });

        await loader.LoadBaselineAsync();

        Assert.False(loader.CanPoll);
    }

    [Fact]
    public async Task FetchFailure_ExposesRetryAfter()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(17));
            return Task.FromResult(response);
        });
        var loader = CreateLoader(CreateResolver(), RepoOptions(), handler);

        var exception = await Assert.ThrowsAsync<WorkflowConfigFetchException>(() => loader.LoadBaselineAsync());

        Assert.Equal(TimeSpan.FromSeconds(17), exception.RetryAfter);
    }

    [Fact]
    public async Task ReloadBaselineIfChanged_NoRepoUrl_ReturnsFalse()
    {
        var loader = CreateLoader(CreateResolver(), new WorkflowSourceOptions { LocalPath = FixturesRoot });

        Assert.False(await loader.ReloadBaselineIfChangedAsync());
    }

    [Fact]
    public async Task VersionFilter_UnknownRef_LoadsItAndContinues()
    {
        var resolver = CreateResolver();
        var loader = CreateLoader(resolver, RepoOptions(), new FakeGitHub("sha-1").Handler());
        var called = false;

        await RunFilter(resolver, loader, Request("feature/x"), () => called = true);

        Assert.True(called);
        Assert.True(resolver.Contains("feature/x"));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.UnprocessableEntity)] // what GitHub actually answers for an unknown ref
    public async Task VersionFilter_MissingRef_ThrowsMissingWithoutRunningTheAction(HttpStatusCode status)
    {
        var resolver = CreateResolver();
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(status)));
        var loader = CreateLoader(resolver, RepoOptions(), handler);
        var called = false;

        var exception = await Assert.ThrowsAsync<WorkflowVersionLoadException>(() =>
            RunFilter(resolver, loader, Request("feature/gone"), () => called = true));

        Assert.True(exception.Missing);
        Assert.False(called);
    }

    [Fact]
    public async Task VersionFilter_GitHubUnavailable_ThrowsNotMissing()
    {
        var resolver = CreateResolver();
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
        var loader = CreateLoader(resolver, RepoOptions(), handler);

        var exception = await Assert.ThrowsAsync<WorkflowVersionLoadException>(() =>
            RunFilter(resolver, loader, Request("feature/x")));

        Assert.False(exception.Missing);
    }

    [Theory]
    [InlineData("feature/x")] // already loaded
    [InlineData("")] // baseline
    public async Task VersionFilter_NothingToLoad_MakesNoRequests(string version)
    {
        var requests = new List<Uri?>();
        var resolver = CreateResolver();
        var loader = CreateLoader(resolver, RepoOptions(),
            new FakeGitHub("sha-1", r => requests.Add(r.RequestUri)).Handler());
        await loader.LoadBranchAsync("feature/x");
        requests.Clear();

        await RunFilter(resolver, loader, Request(version));

        Assert.Empty(requests);
    }

    [Fact]
    public async Task VersionFilter_AnonymousRequest_MakesNoRequests()
    {
        var requests = new List<Uri?>();
        var resolver = CreateResolver();
        var loader = CreateLoader(resolver, RepoOptions(),
            new FakeGitHub("sha-1", r => requests.Add(r.RequestUri)).Handler());

        await RunFilter(resolver, loader, Request("feature/x", authenticated: false));

        Assert.Empty(requests);
    }

    [Fact]
    public async Task EnsureLoaded_ConcurrentFirstHitsOnSameRef_FetchOnce()
    {
        var gate = new TaskCompletionSource();
        var refResolutions = 0;
        // Keep all calls in flight long enough to expose duplicate ref lookups.
        var handler = new StubHttpMessageHandler(async (request, _) =>
        {
            if (request.RequestUri!.Host != "api.github.com")
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(CreateArchive()) };
            Interlocked.Increment(ref refResolutions);
            await gate.Task;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("sha-1") };
        });
        var loader = CreateLoader(CreateResolver(), RepoOptions(), handler);

        var loads = Enumerable.Range(0, 5).Select(_ => loader.EnsureLoadedAsync("feature/x")).ToArray();
        gate.SetResult();
        await Task.WhenAll(loads);

        Assert.Equal(1, refResolutions);
    }

    private static async Task RunFilter(ModelServiceResolver resolver, WorkflowConfigLoader loader,
        HttpContext httpContext, System.Action? onNext = null)
    {
        var context = new ResourceExecutingContext(
            new ActionContext(httpContext, new RouteData(), new ActionDescriptor()), [], []);
        await new WorkflowVersionFilter(resolver, loader).OnResourceExecutionAsync(context, () =>
        {
            onNext?.Invoke();
            return Task.FromResult(new ResourceExecutedContext(context, []));
        });
    }

    private static HttpContext Request(string version, bool authenticated = true)
    {
        var context = new DefaultHttpContext();
        context.Request.Headers[ModelServiceResolver.VersionHeader] = version;
        if (authenticated)
            context.User = new ClaimsPrincipal(new ClaimsIdentity("test"));
        return context;
    }

    private static VersionsController CreateVersionsController(ModelServiceResolver resolver,
        WorkflowSourceOptions? options = null, string role = "SystemAdmin")
    {
        var userService = new Mock<IUserService>();
        userService.Setup(service => service.GetRolesOfCurrentUser(It.IsAny<CancellationToken>()))
            .ReturnsAsync([role]);
        userService.Setup(service => service.GetRealUser(It.IsAny<CancellationToken>()))
            .ReturnsAsync(UnitTestsHelpers.AdminUser);
        userService.Setup(service => service.GetRoles(UnitTestsHelpers.AdminUser, It.IsAny<CancellationToken>()))
            .ReturnsAsync([role]);
        if (!resolver.Contains(""))
        {
            var parser = UnitTestsHelpers.CreateModelParser();
            parser.GlobalRoles.Single(item => item.Name == "SystemAdmin").Actions
                .Add(new() { Type = RoleAction.AccessGlobalAdminTools });
            resolver.AddOrUpdate("", parser, "baseline layout", kind: VersionKind.Baseline);
        }

        var model = resolver.Resolve().ModelService;
        var repository = Mock.Of<IWorkflowInstanceRepository>();
        var rightsService = new RightsService(model, userService.Object, repository,
            UnitTestsHelpers.CreateStateResolver(model, repository));
        return new VersionsController(resolver,
            CreateLoader(resolver, new WorkflowSourceOptions { LocalPath = FixturesRoot }),
            rightsService,
            Options.Create(options ?? new WorkflowSourceOptions { LocalPath = FixturesRoot }),
            new ConfigChangeFeed(), NullLogger<VersionsController>.Instance, []);
    }

    private static Dictionary<string, string> UploadFiles()
        => Directory.EnumerateFiles(FixturesRoot, "*.yaml", SearchOption.AllDirectories)
            .Append(Path.Combine(FixturesRoot, "Layouts", "default.html"))
            .ToDictionary(
                file => Path.GetRelativePath(FixturesRoot, file).Replace('\\', '/'),
                File.ReadAllText,
                StringComparer.Ordinal);

    // Stands in for GitHub: api.github.com resolves the ref to Sha (returned in the body); codeload.github.com
    // serves the current Archive for the resolved commit.
    private sealed class FakeGitHub(string sha, Action<HttpRequestMessage>? observe = null)
    {
        public string Sha { get; set; } = sha;
        public Func<byte[]> Archive { get; set; } = CreateArchive;

        public HttpMessageHandler Handler() => new StubHttpMessageHandler((request, _) =>
        {
            observe?.Invoke(request);
            return Task.FromResult(request.RequestUri!.Host == "api.github.com"
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Sha) }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Archive()) });
        });
    }

    private static byte[] CreateArchive()
    {
        using var result = new MemoryStream();
        using (var gzip = new GZipStream(result, CompressionMode.Compress, leaveOpen: true))
            TarFile.CreateFromDirectory(FixturesRoot, gzip, includeBaseDirectory: true);
        return result.ToArray();
    }

    private static byte[] CreateInvalidArchive()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var workflow = Path.Combine(root, "archive", "Invalid");
        Directory.CreateDirectory(workflow);
        File.WriteAllText(Path.Combine(workflow, "Entity.yaml"), "invalid: [");
        try
        {
            using var result = new MemoryStream();
            using (var gzip = new GZipStream(result, CompressionMode.Compress, leaveOpen: true))
                TarFile.CreateFromDirectory(Path.Combine(root, "archive"), gzip, includeBaseDirectory: true);
            return result.ToArray();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static byte[] CreatePropertyArchive(string propertyName)
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var archive = Path.Combine(root, "archive");
        var project = Path.Combine(archive, "Projects", "Project");
        Directory.CreateDirectory(project);
        Directory.CreateDirectory(Path.Combine(archive, "Layouts"));
        File.WriteAllText(Path.Combine(project, "Entity.yaml"), $$"""
                                                                  name: Project
                                                                  titlePlural: Projects
                                                                  properties:
                                                                    - name: {{propertyName}}
                                                                      type: String
                                                                  """);
        File.WriteAllText(Path.Combine(archive, "Layouts", "default.html"), "<html></html>");
        try
        {
            using var result = new MemoryStream();
            using (var gzip = new GZipStream(result, CompressionMode.Compress, leaveOpen: true))
                TarFile.CreateFromDirectory(archive, gzip, includeBaseDirectory: true);
            return result.ToArray();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class StubHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken) => responder(request, cancellationToken);
    }
}