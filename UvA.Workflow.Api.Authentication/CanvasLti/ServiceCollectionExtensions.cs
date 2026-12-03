using System.Text;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.IdentityModel.Tokens;
using UvA.LTI;
using UvA.Workflow.Api.Authentication;

namespace UvA.Workflow.Api.Authentication.CanvasLti;

public static class ServiceCollectionExtensions
{
    private const string EnabledSetting = $"{CanvasLtiOptions.Section}:Enabled";

    public static IServiceCollection AddWorkflowCanvasLtiAuthentication(this IServiceCollection services,
        IConfiguration configuration)
    {
        services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            options.KnownIPNetworks.Clear();
            options.KnownProxies.Clear();
        });

        if (!configuration.GetValue<bool>(EnabledSetting))
            return services;

        services.Configure<CanvasLtiOptions>(configuration.GetSection(CanvasLtiOptions.Section));
        services.AddScoped<ILtiClaimsResolver, CanvasClaimsResolver>();
        services.AddScoped<CanvasLaunchTargetResolver>();
        services.AddSingleton<IAuthenticationSchemeProbe, CanvasLtiAuthenticationProbe>();

        services.AddAuthentication()
            .AddJwtBearer(CanvasLtiDefaults.AuthenticationScheme,
                options =>
                {
                    var ltiOptions = configuration.GetSection(CanvasLtiOptions.Section).Get<CanvasLtiOptions>()
                                     ?? throw new InvalidOperationException(
                                         $"Missing {CanvasLtiOptions.Section} configuration");

                    options.MapInboundClaims = false;
                    options.TokenValidationParameters = new TokenValidationParameters
                    {
                        ValidateIssuer = true,
                        ValidateAudience = false,
                        ValidIssuer = CanvasLtiDefaults.Issuer,
                        IssuerSigningKey = new SymmetricSecurityKey(Encoding.ASCII.GetBytes(ltiOptions.Key)),
                        NameClaimType = CanvasClaimTypes.UvanetId,
                        RoleClaimType = CanvasClaimTypes.Role
                    };
                });

        return services;
    }

    public static IApplicationBuilder UseWorkflowCanvasLti(this IApplicationBuilder app, IConfiguration config)
    {
        app.UseForwardedHeaders();

        if (!config.GetValue<bool>(EnabledSetting))
            return app;

        var ltiOptions = config.GetSection(CanvasLtiOptions.Section).Get<CanvasLtiOptions>()
                         ?? throw new InvalidOperationException(
                             $"Missing {CanvasLtiOptions.Section} configuration");

        app.UseLti(new LtiOptions
        {
            ClientId = ltiOptions.ClientId,
            AuthenticateUrl = ltiOptions.AuthenticateUrl,
            JwksUrl = ltiOptions.JwksUrl,
            SigningKey = ltiOptions.Key,
            TokenLifetime = ltiOptions.TokenLifetime,
            RedirectUrl = $"{config["FrontendBaseUrl"]?.TrimEnd('/')}/canvas",
            RedirectFunction = form => IsCanvasProduction(form) ? null : ltiOptions.TestRedirectUrl
        });

        return app;
    }

    private static bool IsCanvasProduction(IFormCollection parameters)
        => parameters["canvas_environment"].FirstOrDefault()?.StartsWith("prod", StringComparison.OrdinalIgnoreCase) ==
           true;
}