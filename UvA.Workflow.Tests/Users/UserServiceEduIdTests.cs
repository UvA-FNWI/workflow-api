using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using Moq;
using UvA.Workflow.Api.Authentication;
using UvA.Workflow.Api.Users;
using UvA.Workflow.Organizations;
using UvA.Workflow.Tests.Helpers;
using UvA.Workflow.Users;
using UvA.Workflow.Users.DataNose;
using UvA.Workflow.Users.EduId;
using UvA.Workflow.WorkflowInstances;

namespace UvA.Workflow.Tests.Users;

public class UserServiceEduIdTests
{
    [Fact]
    public async Task RegisteredProvider_UsesItsYamlSettings()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["DataNoseApi:BaseAddress"] = "https://example.test/",
            ["DataNoseApi:ApiKey"] = "test"
        }).Build();
        var client = new Mock<IDataNoseApiClient>(MockBehavior.Strict);
        client.Setup(c => c.SearchPeople("student", new UserSearchScope(false, true), CancellationToken.None))
            .ReturnsAsync([new UserSearchResult("0123456", "Student", "student@example.test", "datanose")]);
        var registrations = new ServiceCollection().AddWorkflowUserSources(config);
        registrations.AddScoped(_ => client.Object);
        using var services = registrations.BuildServiceProvider();
        using var scope = services.CreateScope();
        var sourceTypes = scope.ServiceProvider.GetServices<UserSourceType>();
        var searchProvider = Assert.Single(scope.ServiceProvider.GetServices<IUserSearchProvider>());
        var parser = new ModelParser(new DictionaryProvider(new Dictionary<string, string>
        {
            ["Project/Entity.yaml"] = """
                                      name: Project
                                      properties:
                                        - name: Contact
                                          type: User
                                          userSources:
                                            - type: Service
                                              name: DataNose
                                              searchOptions:
                                                include: [Students]
                                      """
        }), sourceTypes);
        var property = Assert.IsType<UserPropertyDefinition>(
            Assert.Single(parser.WorkflowDefinitions["Project"].Properties));
        var source = Assert.IsAssignableFrom<ServiceUserSource>(Assert.Single(property.UserSources!));

        var result = Assert.Single(await searchProvider.FindUsersForSource("student", source, CancellationToken.None));

        Assert.Equal(Assert.Single(sourceTypes).DefinitionType, source.GetType());
        Assert.Equal(source.Name, searchProvider.Name);
        Assert.Equal("0123456", result.UserName);
    }

    private static UserService CreateService(
        Mock<IDataNoseApiClient> dataNoseApiClientMock,
        Mock<IUserRepository> userRepositoryMock,
        Mock<IOrganizationService> organizationServiceMock,
        ILogger<UserService>? logger = null,
        IMemoryCache? cache = null,
        ModelService? model = null)
        => new(Mock.Of<ICurrentUserAccessor>(),
            userRepositoryMock.Object,
            organizationServiceMock.Object,
            cache ?? new MemoryCache(new MemoryCacheOptions()),
            [
                new DataNoseUserDirectory(dataNoseApiClientMock.Object),
                new EduIdUserDirectory()
            ],
            [
                new DataNoseUserSearchProvider(dataNoseApiClientMock.Object),
                new RepositoryUserSearchProvider(userRepositoryMock.Object)
            ],
            Mock.Of<IWorkflowInstanceRepository>(),
            model ?? new ModelService(UnitTestsHelpers.CreateModelParser()),
            logger ?? Mock.Of<ILogger<UserService>>());

    [Fact]
    public async Task GetRoles_EduIdUser_ReturnsEmpty_WithoutCallingDataNose()
    {
        var dataNoseApiClientMock = new Mock<IDataNoseApiClient>();
        var userRepositoryMock = new Mock<IUserRepository>();
        var organizationServiceMock = new Mock<IOrganizationService>();
        var service = CreateService(dataNoseApiClientMock, userRepositoryMock, organizationServiceMock);
        var user = new User
        {
            UserName = "eduid-123",
            DisplayName = "External User",
            Email = "external@example.org",
            ProviderKey = EduIdDirectoryKeys.ProviderKey,
            IsActive = true
        };

        var roles = await service.GetRoles(user, CancellationToken.None);

        Assert.Empty(roles);
        dataNoseApiClientMock.Verify(c => c.GetActionsByUser(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task FindUsers_MergesEduIdUsers_AndDedupesByEmailThenUserName()
    {
        var dataNoseApiClientMock = new Mock<IDataNoseApiClient>();
        var userRepositoryMock = new Mock<IUserRepository>();
        var organizationServiceMock = new Mock<IOrganizationService>();

        dataNoseApiClientMock.Setup(c => c.SearchPeople("query", null, CancellationToken.None))
            .ReturnsAsync([
                new UserSearchResult("internal-1", "Internal One", "duplicate@example.org",
                    DataNoseDirectoryKeys.SourceKey),
                new UserSearchResult("internal-2", "Internal Two", "internal2@example.org",
                    DataNoseDirectoryKeys.SourceKey)
            ]);
        userRepositoryMock.Setup(r => r.SearchByQueryAndProvider("query", "eduid", CancellationToken.None))
            .ReturnsAsync([
                new User
                {
                    UserName = "external-duplicate",
                    DisplayName = "External Duplicate",
                    Email = "duplicate@example.org",
                    ProviderKey = EduIdDirectoryKeys.ProviderKey
                },
                new User
                {
                    UserName = "external-unique",
                    DisplayName = "External Unique",
                    Email = "unique@example.org",
                    ProviderKey = EduIdDirectoryKeys.ProviderKey
                },
                new User
                {
                    UserName = "internal-2",
                    DisplayName = "External Username Duplicate",
                    Email = "other@example.org",
                    ProviderKey = EduIdDirectoryKeys.ProviderKey
                }
            ]);

        var service = CreateService(dataNoseApiClientMock, userRepositoryMock, organizationServiceMock);
        var results = (await service.FindUsers("query", true, ct: CancellationToken.None)).ToArray();

        Assert.Collection(results,
            result =>
            {
                Assert.Equal("internal-1", result.UserName);
                Assert.Equal("duplicate@example.org", result.Email);
                Assert.Equal(DataNoseDirectoryKeys.SourceKey, result.SourceKey);
                Assert.False(result.IsExternal);
            },
            result =>
            {
                Assert.Equal("internal-2", result.UserName);
                Assert.Equal("internal2@example.org", result.Email);
                Assert.Equal(DataNoseDirectoryKeys.SourceKey, result.SourceKey);
                Assert.False(result.IsExternal);
            },
            result =>
            {
                Assert.Equal("external-unique", result.UserName);
                Assert.Equal("unique@example.org", result.Email);
                Assert.Equal(UserSearchSources.Repository, result.SourceKey);
                Assert.True(result.IsExternal);
            });
    }

    [Fact]
    public async Task FindUsers_IncludingStudentsAndEmployees_KeepsDistinctLoginsWithSameEmail()
    {
        var client = new Mock<IDataNoseApiClient>();
        var scope = new UserSearchScope(IncludeEmployees: true, IncludeStudents: true);
        client.Setup(c => c.SearchPeople("dual", scope, CancellationToken.None))
            .ReturnsAsync([
                new UserSearchResult("employee-login", "Dual Identity", "dual@uva.nl", DataNoseDirectoryKeys.SourceKey),
                new UserSearchResult("student-login", "Dual Identity", "dual@uva.nl", DataNoseDirectoryKeys.SourceKey)
            ]);
        var service = CreateService(client, new Mock<IUserRepository>(), new Mock<IOrganizationService>());

        var users = await service.FindUsers("dual", false, scope, CancellationToken.None);

        Assert.Equal(["employee-login", "student-login"], users.Select(user => user.UserName));
    }

    [Fact]
    public async Task FindUsers_PassesQueryThroughToRepositorySearch()
    {
        var dataNoseApiClientMock = new Mock<IDataNoseApiClient>();
        var userRepositoryMock = new Mock<IUserRepository>();
        var organizationServiceMock = new Mock<IOrganizationService>();
        var query = "Doctor";
        dataNoseApiClientMock.Setup(c => c.SearchPeople(query, null, CancellationToken.None))
            .ReturnsAsync([]);
        userRepositoryMock.Setup(r => r.SearchByQueryAndProvider(query, "eduid", CancellationToken.None))
            .ReturnsAsync([
                new User
                {
                    UserName = "eduid-123",
                    DisplayName = "Doctor Name",
                    Email = "doctor@amsterdamumc.nl",
                    ProviderKey = EduIdDirectoryKeys.ProviderKey
                }
            ]);
        var service = CreateService(dataNoseApiClientMock, userRepositoryMock, organizationServiceMock);

        var result = Assert.Single(await service.FindUsers(query, true, ct: CancellationToken.None));

        Assert.Equal("doctor@amsterdamumc.nl", result.Email);
        userRepositoryMock.Verify(r => r.SearchByQueryAndProvider(query, "eduid", CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task FindUsers_PartialEmailAddressQuery_DoesNotReturnStaleInternalRepositoryUser()
    {
        var dataNoseApiClientMock = new Mock<IDataNoseApiClient>();
        var userRepositoryMock = new Mock<IUserRepository>();
        var organizationServiceMock = new Mock<IOrganizationService>();
        var query = "student@uv";
        dataNoseApiClientMock.Setup(c => c.SearchPeople(query, null, CancellationToken.None))
            .ReturnsAsync([]);
        userRepositoryMock.Setup(r => r.SearchByQueryAndProvider(query, "eduid", CancellationToken.None))
            .ReturnsAsync([]);
        var service = CreateService(dataNoseApiClientMock, userRepositoryMock, organizationServiceMock);

        Assert.Empty(await service.FindUsers(query, true, ct: CancellationToken.None));

        userRepositoryMock.Verify(r => r.SearchByQueryAndProvider(query, "eduid", CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task FindUsers_EmailAddressQuery_DedupesRepositoryUserWhenSearchSourceAlreadyReturnedEmail()
    {
        var dataNoseApiClientMock = new Mock<IDataNoseApiClient>();
        var userRepositoryMock = new Mock<IUserRepository>();
        var organizationServiceMock = new Mock<IOrganizationService>();
        var query = "uva.nl";
        dataNoseApiClientMock.Setup(c => c.SearchPeople(query, null, CancellationToken.None))
            .ReturnsAsync([
                new UserSearchResult("student-123",
                    "Student Name",
                    "student@uva.nl",
                    DataNoseDirectoryKeys.SourceKey)
            ]);
        userRepositoryMock.Setup(r => r.SearchByQueryAndProvider(query, "eduid", CancellationToken.None))
            .ReturnsAsync([]);
        var service = CreateService(dataNoseApiClientMock, userRepositoryMock, organizationServiceMock);

        var result = Assert.Single(await service.FindUsers(query, true, ct: CancellationToken.None));

        Assert.Equal(DataNoseDirectoryKeys.SourceKey, result.SourceKey);
    }

    [Fact]
    public async Task FindUsers_FiltersExternalUsersAfterMergeAndDedupe_WhenRequested()
    {
        var dataNoseApiClientMock = new Mock<IDataNoseApiClient>();
        var userRepositoryMock = new Mock<IUserRepository>();
        var organizationServiceMock = new Mock<IOrganizationService>();
        dataNoseApiClientMock.Setup(c => c.SearchPeople("query", null, CancellationToken.None))
            .ReturnsAsync([
                new UserSearchResult("internal-1", "Internal One", "duplicate@example.org",
                    DataNoseDirectoryKeys.SourceKey),
                new UserSearchResult("internal-2", "Internal Two", "internal2@example.org",
                    DataNoseDirectoryKeys.SourceKey)
            ]);
        userRepositoryMock.Setup(r => r.SearchByQueryAndProvider("query", "eduid", CancellationToken.None))
            .ReturnsAsync([
                new User
                {
                    UserName = "external-duplicate",
                    DisplayName = "External Duplicate",
                    Email = "duplicate@example.org",
                    ProviderKey = EduIdDirectoryKeys.ProviderKey
                },
                new User
                {
                    UserName = "external-unique",
                    DisplayName = "External Unique",
                    Email = "unique@example.org",
                    ProviderKey = EduIdDirectoryKeys.ProviderKey
                }
            ]);
        var service = CreateService(dataNoseApiClientMock, userRepositoryMock, organizationServiceMock);

        var results = (await service.FindUsers("query", false, ct: CancellationToken.None)).ToArray();

        Assert.Collection(results,
            result => Assert.Equal("internal-1", result.UserName),
            result => Assert.Equal("internal-2", result.UserName));
    }

    [Fact]
    public async Task FindUsers_DoesNotSurfaceInternalRepositoryUsers_WhenDataNoseReturnsNoMatches()
    {
        var dataNoseApiClientMock = new Mock<IDataNoseApiClient>();
        var userRepositoryMock = new Mock<IUserRepository>();
        var organizationServiceMock = new Mock<IOrganizationService>();
        var query = "student@uv";
        dataNoseApiClientMock.Setup(c => c.SearchPeople(query, null, CancellationToken.None))
            .ReturnsAsync([]);
        userRepositoryMock.Setup(r => r.SearchByQueryAndProvider(query, "eduid", CancellationToken.None))
            .ReturnsAsync([]);
        var service = CreateService(dataNoseApiClientMock, userRepositoryMock, organizationServiceMock);

        Assert.Empty(await service.FindUsers(query, true, ct: CancellationToken.None));

        userRepositoryMock.Verify(r => r.SearchByQueryAndProvider(query, "eduid", CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task GetOrganizationForUser_ReturnsOrganization_FromDataNoseLookup()
    {
        var dataNodeOrganization = new Organization { Id = ObjectId.GenerateNewId().ToString(), Name = "FNWI" };
        var dataNoseApiClientMock = new Mock<IDataNoseApiClient>();
        var userRepositoryMock = new Mock<IUserRepository>();
        var organizationServiceMock = new Mock<IOrganizationService>();

        organizationServiceMock.Setup(s => s.GetOrCreateOrganization(dataNodeOrganization.Name, CancellationToken.None))
            .ReturnsAsync(dataNodeOrganization);

        dataNoseApiClientMock.Setup(c => c.GetOrganizationForUser("jdoe", CancellationToken.None))
            .ReturnsAsync(dataNodeOrganization);
        var service = CreateService(dataNoseApiClientMock, userRepositoryMock, organizationServiceMock);

        var organization = await service.GetOrganizationForUser("jdoe", CancellationToken.None);

        Assert.NotNull(organization);
        Assert.Equal(dataNodeOrganization.Id, organization!.Id);
        Assert.Equal(dataNodeOrganization.Name, organization.Name);
        dataNoseApiClientMock.Verify(c => c.GetOrganizationForUser("jdoe", CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task GetOrganizationForUser_ReturnsNull_WhenDataNoseHasNoOrganization()
    {
        var dataNoseApiClientMock = new Mock<IDataNoseApiClient>();
        var userRepositoryMock = new Mock<IUserRepository>();
        var organizationServiceMock = new Mock<IOrganizationService>();
        dataNoseApiClientMock.Setup(c => c.GetOrganizationForUser("jdoe", CancellationToken.None))
            .ReturnsAsync((Organization?)null);
        var service = CreateService(dataNoseApiClientMock, userRepositoryMock, organizationServiceMock);

        var organization = await service.GetOrganizationForUser("jdoe", CancellationToken.None);

        Assert.Null(organization);
    }

    [Fact]
    public async Task AddOrUpdateUser_ExternalUser_CreatesWithEduIdProviderKey()
    {
        var userRepositoryMock = new Mock<IUserRepository>();
        var organizationServiceMock = new Mock<IOrganizationService>();

        User? createdUser = null;
        userRepositoryMock.Setup(r => r.GetByExternalId("external-123", CancellationToken.None))
            .ReturnsAsync((User?)null);
        userRepositoryMock.Setup(r => r.Create(It.IsAny<User>(), CancellationToken.None))
            .Callback<User, CancellationToken>((user, _) => createdUser = user)
            .Returns(Task.CompletedTask);
        var service = new UserService(Mock.Of<ICurrentUserAccessor>(),
            userRepositoryMock.Object,
            organizationServiceMock.Object,
            new MemoryCache(new MemoryCacheOptions()),
            [],
            [],
            Mock.Of<IWorkflowInstanceRepository>(),
            new ModelService(UnitTestsHelpers.CreateModelParser()),
            Mock.Of<ILogger<UserService>>());

        var result = await service.AddOrUpdateUser("external-123",
            "External User",
            "external@example.org",
            EduIdDirectoryKeys.ProviderKey,
            null,
            null,
            CancellationToken.None);

        Assert.Same(createdUser, result);
        Assert.Equal(EduIdDirectoryKeys.ProviderKey, createdUser?.ProviderKey);
    }

    [Fact]
    public async Task AddOrUpdateUser_ExistingExternalUser_UpdatesProviderKey()
    {
        var user = new User
        {
            UserName = "external-123",
            DisplayName = "External User",
            Email = "external@example.org",
            ProviderKey = UserProviderKeys.Internal
        };
        var userRepositoryMock = new Mock<IUserRepository>();
        userRepositoryMock.Setup(r => r.GetByExternalId("external-123", CancellationToken.None))
            .ReturnsAsync(user);
        var organizationServiceMock = new Mock<IOrganizationService>();
        var service = new UserService(Mock.Of<ICurrentUserAccessor>(),
            userRepositoryMock.Object,
            organizationServiceMock.Object,
            new MemoryCache(new MemoryCacheOptions()),
            [],
            [],
            Mock.Of<IWorkflowInstanceRepository>(),
            new ModelService(UnitTestsHelpers.CreateModelParser()),
            Mock.Of<ILogger<UserService>>());

        await service.AddOrUpdateUser("external-123",
            "External User",
            "external@example.org",
            EduIdDirectoryKeys.ProviderKey,
            null,
            null,
            CancellationToken.None);

        Assert.Equal(EduIdDirectoryKeys.ProviderKey, user.ProviderKey);
        userRepositoryMock.Verify(r => r.Update(user, CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task GetRoles_InternalUser_UsesDataNoseRoleSource()
    {
        var dataNoseApiClientMock = new Mock<IDataNoseApiClient>();
        var userRepositoryMock = new Mock<IUserRepository>();
        var organizationServiceMock = new Mock<IOrganizationService>();
        dataNoseApiClientMock.Setup(c => c.GetActionsByUser("internal-123", CancellationToken.None))
            .ReturnsAsync(["ManageWorkflows"]);
        var model = new ModelService(UnitTestsHelpers.CreateModelParser(), [new Role { Name = "ManageWorkflows" }]);
        var service = CreateService(dataNoseApiClientMock, userRepositoryMock, organizationServiceMock, model: model);
        var user = new User
        {
            UserName = "internal-123",
            DisplayName = "Internal User",
            Email = "internal@example.org",
            ProviderKey = UserProviderKeys.Internal,
            IsActive = true
        };

        var roles = (await service.GetRoles(user, CancellationToken.None)).ToArray();

        Assert.Equal(["ManageWorkflows"], roles);
        dataNoseApiClientMock.Verify(c => c.GetActionsByUser("internal-123", CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task GetRoles_InternalUser_MatchesCachedActionsAgainstTheCurrentBaseline()
    {
        var client = new Mock<IDataNoseApiClient>();
        var repository = new Mock<IUserRepository>();
        var organizations = new Mock<IOrganizationService>();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var user = new User { UserName = "internal-123", ProviderKey = UserProviderKeys.Internal };
        client.Setup(c => c.GetActionsByUser(user.UserName, CancellationToken.None))
            .ReturnsAsync(["manageworkflows", "ApiSearchPeople"]);

        var before = CreateService(client, repository, organizations, cache: cache);
        Assert.Empty(await before.GetRoles(user));

        var model = new ModelService(UnitTestsHelpers.CreateModelParser(),
            [new Role { Name = "ManageWorkflows" }]);
        var after = CreateService(client, repository, organizations, cache: cache, model: model);
        Assert.Equal(["ManageWorkflows"], await after.GetRoles(user));
        client.Verify(c => c.GetActionsByUser(user.UserName, CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task GetRoles_EduIdUser_DoesNotReuseCachedDataNoseRoles()
    {
        var client = new Mock<IDataNoseApiClient>();
        var model = new ModelService(UnitTestsHelpers.CreateModelParser(), [new Role { Name = "ManageWorkflows" }]);
        var service = CreateService(client, new Mock<IUserRepository>(), new Mock<IOrganizationService>(),
            model: model);
        const string userName = "same-user-name";
        client.Setup(c => c.GetActionsByUser(userName, CancellationToken.None)).ReturnsAsync(["ManageWorkflows"]);

        var internalUser = new User { UserName = userName, ProviderKey = UserProviderKeys.Internal };
        var externalUser = new User { UserName = userName, ProviderKey = EduIdDirectoryKeys.ProviderKey };
        Assert.Equal(["ManageWorkflows"], await service.GetRoles(internalUser));
        Assert.Empty(await service.GetRoles(externalUser));
    }

    [Fact]
    public async Task GetRoles_InternalUser_ReturnsEmpty_WhenDataNoseFails()
    {
        var dataNoseApiClientMock = new Mock<IDataNoseApiClient>();
        var userRepositoryMock = new Mock<IUserRepository>();
        var organizationServiceMock = new Mock<IOrganizationService>();
        dataNoseApiClientMock.Setup(c => c.GetActionsByUser("internal-123", CancellationToken.None))
            .ThrowsAsync(new HttpRequestException("GetRolesForUser failed: 401 Unauthorized. Body:"));
        var logger = new Mock<ILogger<UserService>>();
        var service = CreateService(dataNoseApiClientMock, userRepositoryMock, organizationServiceMock, logger.Object);
        var user = new User
        {
            UserName = "internal-123",
            DisplayName = "Internal User",
            Email = "internal@example.org",
            ProviderKey = UserProviderKeys.Internal,
            IsActive = true
        };

        var roles = await service.GetRoles(user, CancellationToken.None);

        Assert.Empty(roles);
        logger.Verify(
            x => x.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((state, _) => state.ToString()!.Contains("GetRoles")),
                It.IsAny<HttpRequestException>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    [Fact]
    public async Task GetRoles_UnknownProvider_ReturnsEmpty_WhenNoSourceResolves()
    {
        var dataNoseApiClientMock = new Mock<IDataNoseApiClient>();
        var userRepositoryMock = new Mock<IUserRepository>();
        var organizationServiceMock = new Mock<IOrganizationService>();
        var service = new UserService(Mock.Of<ICurrentUserAccessor>(),
            userRepositoryMock.Object,
            organizationServiceMock.Object,
            new MemoryCache(new MemoryCacheOptions()),
            [new EduIdUserDirectory()],
            [],
            Mock.Of<IWorkflowInstanceRepository>(),
            new ModelService(UnitTestsHelpers.CreateModelParser()),
            Mock.Of<ILogger<UserService>>());

        var user = new User
        {
            UserName = "unknown-123",
            DisplayName = "Unknown User",
            Email = "unknown@example.org",
            ProviderKey = "other-provider",
            IsActive = true
        };

        var roles = await service.GetRoles(user, CancellationToken.None);

        Assert.Empty(roles);
        dataNoseApiClientMock.Verify(c => c.GetActionsByUser(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }
}