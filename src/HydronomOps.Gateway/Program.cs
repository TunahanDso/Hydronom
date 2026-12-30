using HydronomOps.Gateway.BackgroundJobs;
using HydronomOps.Gateway.Configuration;
using HydronomOps.Gateway.Endpoints;
using HydronomOps.Gateway.Infrastructure.Broadcast;
using HydronomOps.Gateway.Infrastructure.CommandBridge;
using HydronomOps.Gateway.Infrastructure.TcpIngress;
using HydronomOps.Gateway.Infrastructure.Time;
using HydronomOps.Gateway.Security;
using HydronomOps.Gateway.Services.Commissioning;
using HydronomOps.Gateway.Services.Health;
using HydronomOps.Gateway.Services.Mapping;
using HydronomOps.Gateway.Services.RuntimeOps;
using HydronomOps.Gateway.Services.State;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

GatewayHostSetup.ConfigureServices(builder.Services, builder.Configuration);

var app = builder.Build();

GatewayHostSetup.ConfigurePipeline(app);

if (string.Equals(Environment.GetEnvironmentVariable("HYDRONOM_STOP_ON_STDIN_EOF"), "1", StringComparison.Ordinal))
{
    _ = Task.Run(async () =>
    {
        try
        {
            var buf = new char[16];
            while (await Console.In.ReadAsync(buf, 0, buf.Length) > 0) { }
        }
        catch
        {
            // Pipe closed -> request graceful shutdown
        }
        app.Lifetime.StopApplication();
    });
}

app.Run();

/// <summary>
/// Shared Gateway service & middleware composition used by both Program and integration tests.
/// </summary>
public static class GatewayHostSetup
{
    public const string HydronomOpsCorsPolicy = "HydronomOpsCorsPolicy";

    public static void ConfigureServices(
        IServiceCollection services,
        IConfiguration configuration,
        bool enableBackgroundIngress = true)
    {
        services.Configure<GatewayOptions>(
            configuration.GetSection(GatewayOptions.SectionName));

        services.Configure<RuntimeTcpOptions>(
            configuration.GetSection(RuntimeTcpOptions.SectionName));

        services.Configure<GatewayCommandBridgeOptions>(
            configuration.GetSection(GatewayCommandBridgeOptions.SectionName));

        services.Configure<HydronomOps.Gateway.Configuration.WebSocketOptions>(
            configuration.GetSection(HydronomOps.Gateway.Configuration.WebSocketOptions.SectionName));

        services.Configure<GatewayAuthOptions>(
            configuration.GetSection(GatewayAuthOptions.SectionName));

        var initialAuthOptions = new GatewayAuthOptions();
        configuration.GetSection(GatewayAuthOptions.SectionName).Bind(initialAuthOptions);
        var allowedOrigins = initialAuthOptions.GetValidatedAllowedOrigins();

        services.AddCors(options =>
        {
            options.AddPolicy(HydronomOpsCorsPolicy, policy =>
            {
                if (allowedOrigins.Length > 0)
                {
                    policy
                        .WithOrigins(allowedOrigins)
                        .AllowAnyHeader()
                        .AllowAnyMethod();
                }
            });
        });

        services.AddSingleton<HydronomOps.Gateway.Infrastructure.Time.ISystemClock>(_ => new HydronomOps.Gateway.Infrastructure.Time.SystemClock());
        services.AddSingleton<IAuditLogService, AuditLogService>();
        services.AddSingleton<IGatewayCommandRateLimiter, GatewayCommandRateLimiter>();
        services.AddSingleton<IVehicleOperatorLeaseManager, VehicleOperatorLeaseManager>();
        services.AddSingleton<IRuntimeCommandBridge, MultiVehicleRuntimeCommandBridge>();

        services
            .AddAuthentication(OperatorRolePolicy.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, TokenAuthenticationHandler>(
                OperatorRolePolicy.SchemeName,
                _ => { });

        services.AddAuthorization(options =>
        {
            options.AddPolicy(OperatorRolePolicy.RequireObserverPolicy, p =>
                p.RequireAssertion(c => OperatorRolePolicy.HasAtLeastRole(c.User, GatewayOperatorRole.Observer)));
            options.AddPolicy(OperatorRolePolicy.RequireOperatorPolicy, p =>
                p.RequireAssertion(c => OperatorRolePolicy.HasAtLeastRole(c.User, GatewayOperatorRole.Operator)));
            options.AddPolicy(OperatorRolePolicy.RequireSafetyOfficerPolicy, p =>
                p.RequireAssertion(c => OperatorRolePolicy.HasAtLeastRole(c.User, GatewayOperatorRole.SafetyOfficer)));
            options.AddPolicy(OperatorRolePolicy.RequireAdminPolicy, p =>
                p.RequireAssertion(c => OperatorRolePolicy.HasAtLeastRole(c.User, GatewayOperatorRole.Admin)));
        });

        services.AddSingleton<IGatewayStateStore, GatewayStateStore>();
        services.AddSingleton<IGatewayHardwareTelemetryStore, GatewayHardwareTelemetryStore>();
        services.AddSingleton<RuntimeToGatewayMapper>();
        services.Configure<FleetTcpOptions>(configuration.GetSection(FleetTcpOptions.SectionName));
        services.AddSingleton<GatewayFleetStore>();
        services.AddSingleton<IGatewayHealthService, GatewayHealthService>();
        services.AddSingleton<IGatewayRuntimeOpsProjectionService, GatewayRuntimeOpsProjectionService>();

        services.AddSingleton<GatewayWebSocketConnectionManager>();
        services.AddSingleton<GatewayBroadcastService>();
        services.AddSingleton<GatewayCommissioningService>();

        services.AddSingleton<RuntimeFrameParser>();
        services.AddSingleton<RuntimeTcpClientService>();

        if (enableBackgroundIngress)
        {
            services.AddHostedService<RuntimeIngressHostedService>();
            services.AddHostedService<HeartbeatBroadcastWorker>();
            services.AddHostedService<FleetIngressHostedService>();
        }

        services.AddEndpointsApiExplorer();
    }

    public static void ConfigurePipeline(WebApplication app)
    {
        app.UseCors(HydronomOpsCorsPolicy);
        app.UseAuthentication();
        app.UseAuthorization();

        // Enforce transport TLS and read-only authentication boundary before endpoint execution.
        app.Use(async (ctx, next) =>
        {
            var opts = ctx.RequestServices.GetRequiredService<IOptionsMonitor<GatewayAuthOptions>>().CurrentValue;
            bool isLoopback = GatewayCommandEndpointExtensions.IsLoopbackRequest(ctx, opts);

            // Command, audit, lease, and commissioning mutation endpoints handle their own detailed audit-logged auth/RBAC decisions.
            bool isCommandOrAuditPath =
                ctx.Request.Path.StartsWithSegments(GatewayCommandEndpointExtensions.CommandsPath, StringComparison.OrdinalIgnoreCase) ||
                ctx.Request.Path.StartsWithSegments(GatewayCommandEndpointExtensions.AuditPath, StringComparison.OrdinalIgnoreCase) ||
                ctx.Request.Path.StartsWithSegments(GatewayCommandEndpointExtensions.LeasesPath, StringComparison.OrdinalIgnoreCase) ||
                (ctx.Request.Path.StartsWithSegments(CommissioningEndpointExtensions.BasePath, StringComparison.OrdinalIgnoreCase) &&
                 !HttpMethods.IsGet(ctx.Request.Method));

            if (!isCommandOrAuditPath)
            {
                if (opts.RequireTlsOutsideLoopback && !isLoopback && !ctx.Request.IsHttps)
                {
                    ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                    await ctx.Response.WriteAsJsonAsync(new { error = "TLS_REQUIRED_OUTSIDE_LOOPBACK" });
                    return;
                }

                bool allowAnonRead = isLoopback && opts.AllowAnonymousLoopbackReadOnly && HttpMethods.IsGet(ctx.Request.Method);
                if (!allowAnonRead && ctx.User?.Identity?.IsAuthenticated != true)
                {
                    var reason = ctx.Items.TryGetValue(TokenAuthenticationHandler.AuthFailureReasonItemKey, out var r) && r is string s
                        ? s
                        : "AUTHENTICATION_REQUIRED";
                    ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    await ctx.Response.WriteAsJsonAsync(new { error = reason });
                    return;
                }
            }

            await next();
        });

        app.UseWebSockets();

        app.MapGet("/", () => Results.Ok(new
        {
            service = "HydronomOps.Gateway",
            status = "running",
            utc = DateTime.UtcNow
        }));

        app.MapStatusEndpoints();
        app.MapRuntimeStatusV1();
        app.MapFleetV1();
        app.MapHardwareTelemetryEndpoints();
        app.MapSnapshotEndpoints();
        app.MapRuntimeOpsEndpoints();
        app.MapWebSocketEndpoints();
        app.MapGatewayCommandEndpoints();
        app.MapCommissioningEndpoints();
    }
}

public partial class Program { }
