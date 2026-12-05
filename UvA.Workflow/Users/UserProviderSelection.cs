using Microsoft.Extensions.Configuration;

namespace UvA.Workflow.Users;

public enum SystemAdminSource
{
    Engine,
    Catalogue,
    Directory
}

public static class UserProviderSelection
{
    public static bool UsesEngineRoleDirectory(IConfiguration? config)
    {
        var value = config?["UserProvider"]
                    ?? Environment.GetEnvironmentVariable("USERPROVIDER")
                    ?? "internal";
        return value.Equals("entra", StringComparison.OrdinalIgnoreCase)
               || value.Equals("entra-id", StringComparison.OrdinalIgnoreCase);
    }
}