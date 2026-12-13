using System.Text;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Api.Commands;
using Api.Middleware;
using Api.Realtime;
using Api.Workers;
using Api.Security;
using Application;
using Application.Abstractions;
using Domain.Enums;
using Domain.Errors;
using Domain.Services;
using Infrastructure;
using Infrastructure.Persistence.Seed;
using Infrastructure.Security;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;
using Serilog;

public partial class Program
{
    private const string FrontCorsPolicy = "FrontHamburguesa";

    private static async Task Main(string[] args)
    {
        // Bootstrap logger: captures errors that happen BEFORE the host exists
        Log.Logger = new LoggerConfiguration()
            .WriteTo.Console()
            .CreateBootstrapLogger();

        try
        {
            Log.Information("BackHamburguesa API starting...");

            var builder = WebApplication.CreateBuilder(args);

            // Render/hosting dashboards often expose flat names (JWT_KEY); accept them as aliases
            // without overriding the canonical Jwt__Key / appsettings values.
            var envAliases = new Dictionary<string, string?>();
            void MapAlias(string envName, string configKey)
            {
                if (!string.IsNullOrWhiteSpace(builder.Configuration[configKey])) return;
                var value = Environment.GetEnvironmentVariable(envName);
                if (!string.IsNullOrWhiteSpace(value)) envAliases[configKey] = value;
            }
            MapAlias("JWT_KEY", "Jwt:Key");
            MapAlias("JWT_EXPIRATION_MINUTES", "Jwt:ExpirationMinutes");
            if (envAliases.Count > 0) builder.Configuration.AddInMemoryCollection(envAliases);

            builder.Host.UseSerilog((context, services, configuration) =>
            {
                configuration
                    .ReadFrom.Configuration(context.Configuration)
                    .Enrich.FromLogContext()
                    .WriteTo.Console(
                        outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}")
                    .WriteTo.File(
                        path: Path.Combine(
                            context.Configuration["Logging:FilePath"] ?? "logs",
                            "log-.txt"),
                        rollingInterval: RollingInterval.Day,
                        retainedFileCountLimit: 30,
                        outputTemplate:
                            "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} " +
                            "[{Level:u3}] {SourceContext} {Message:lj} " +
                            "{Properties:j}{NewLine}{Exception}");
            });

            // --- API layer services ---
            builder.Services
                .AddControllers()
                // Enums travel as text: "Admin", "Cook", "Delivery", "Cash", "Received"…
                .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
            builder.Services.AddProblemDetails(o => o.CustomizeProblemDetails = ctx =>
            {
                // Automatic [ApiController] 400s also get a stable code for the front
                if (ctx.ProblemDetails is ValidationProblemDetails)
                    ctx.ProblemDetails.Extensions.TryAdd("code", ErrorCodes.ValidationFailed);
            });
            builder.Services.AddExceptionHandler<AppExceptionHandler>();
            builder.Services.AddEndpointsApiExplorer();

            builder.Services.AddSwaggerGen(options =>
            {
                options.SwaggerDoc("v1", new OpenApiInfo
                {
                    Title = "BackHamburguesa API",
                    Version = "v1",
                    Description =
                        "Fast food store API: staff, customers, orders, automations (n8n) and e-invoicing (DIAN)"
                });

                // "Authorize" button to paste the JWT returned by the login endpoints
                options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
                {
                    Type = SecuritySchemeType.Http,
                    Scheme = "bearer",
                    BearerFormat = "JWT",
                    Description = "JWT from POST /api/auth/login"
                });
                // API key for the n8n integration endpoints
                options.AddSecurityDefinition(ApiKeyAuthenticationHandler.SchemeName, new OpenApiSecurityScheme
                {
                    Type = SecuritySchemeType.ApiKey,
                    In = ParameterLocation.Header,
                    Name = ApiKeyAuthenticationHandler.HeaderName,
                    Description = "n8n API key (N8n:ApiKey)"
                });
                options.AddSecurityRequirement(document => new OpenApiSecurityRequirement
                {
                    [new OpenApiSecuritySchemeReference("Bearer", document)] = [],
                    [new OpenApiSecuritySchemeReference(ApiKeyAuthenticationHandler.SchemeName, document)] = []
                });

                var xml = Path.Combine(AppContext.BaseDirectory, "Api.xml");
                if (File.Exists(xml)) options.IncludeXmlComments(xml);
            });

            // --- Layers (hexagonal architecture) ---
            builder.Services.AddApplication();
            builder.Services.AddInfrastructure(builder.Configuration, builder.Environment.IsDevelopment());

            // --- Real time (staff screens) + order notifications + background alerts ---
            builder.Services.AddSignalR()
                .AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
            builder.Services.AddScoped<IOrderEvents, OrderEventsPublisher>();
            builder.Services.AddSingleton<SessionConnectionRegistry>();
            builder.Services.AddSingleton<ISessionConnectionRegistry>(sp => sp.GetRequiredService<SessionConnectionRegistry>());
            builder.Services.AddHostedService<OrderMaintenanceWorker>();
            builder.Services.AddHostedService<SessionCleanupWorker>();

            // --- Authentication: JWT for staff, API key for n8n ---
            // JwtOptions is validated on start (see AddInfrastructure) so a missing/short key fails fast
            // in production without breaking design-time tooling (dotnet ef).
            var jwt = builder.Configuration.GetSection(JwtOptions.Section).Get<JwtOptions>() ?? new JwtOptions();

            builder.Services
                .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
                .AddJwtBearer(options =>
                {
                    options.MapInboundClaims = false;
                    options.TokenValidationParameters = new TokenValidationParameters
                    {
                        ValidateIssuer = true,
                        ValidIssuer = jwt.Issuer,
                        ValidateAudience = true,
                        ValidAudience = jwt.Audience,
                        ValidateIssuerSigningKey = true,
                        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.Key)),
                        ValidateLifetime = true,
                        ClockSkew = TimeSpan.FromMinutes(1),
                        NameClaimType = "name",
                        RoleClaimType = "role"
                    };
                    options.Events = new JwtBearerEvents
                    {
                        // Browsers cannot send headers on WebSockets: SignalR passes the token in the query string
                        OnMessageReceived = context =>
                        {
                            var token = context.Request.Query["access_token"];
                            if (!string.IsNullOrEmpty(token) && context.HttpContext.Request.Path.StartsWithSegments(OrdersHub.Path))
                                context.Token = token;
                            return Task.CompletedTask;
                        },
                        OnTokenValidated = async context =>
                        {
                            var services = context.HttpContext.RequestServices;
                            var claims = context.Principal;

                            // "Cerrar jornada" invalidates kitchen and delivery tokens issued before it (admin is never affected)
                            var revocation = services.GetRequiredService<ISessionRevocation>();
                            var revokedAt = await revocation.GetStaffSessionsRevokedAtAsync(context.HttpContext.RequestAborted);
                            if (context.SecurityToken is JsonWebToken token
                                && Enum.TryParse<UserRole>(claims?.FindFirst("role")?.Value, out var role)
                                && OrderTiming.IsSessionRevoked(role, token.IssuedAt, revokedAt))
                            {
                                context.Fail("Session closed by the administrator.");
                                return;
                            }

                            // The user was deactivated or got a new password/role after this token was issued
                            var userIdValue = claims?.FindFirst(JwtRegisteredClaimNames.Sub)?.Value;
                            var tokenStamp = claims?.FindFirst(SessionClaims.Stamp)?.Value;
                            var sessionIdValue = claims?.FindFirst(SessionClaims.SessionId)?.Value;
                            if (!int.TryParse(userIdValue, out var userId)
                                || tokenStamp is null
                                || !Guid.TryParse(sessionIdValue, out var sessionId))
                            {
                                context.Fail("Session no longer valid.");
                                return;
                            }

                            var stamps = services.GetRequiredService<IUserSessionStamps>();
                            if (tokenStamp != await stamps.GetAsync(userId, context.HttpContext.RequestAborted))
                            {
                                context.Fail("Session no longer valid.");
                                return;
                            }

                            // Only this device was signed out (logout or another device changed the password)
                            var sessions = services.GetRequiredService<IUserSessionStore>();
                            if (!await sessions.IsActiveAsync(userId, sessionId, context.HttpContext.RequestAborted))
                                context.Fail("Session no longer valid.");
                        }
                    };
                })
                .AddScheme<ApiKeyAuthenticationOptions, ApiKeyAuthenticationHandler>(
                    ApiKeyAuthenticationHandler.SchemeName,
                    o => o.ApiKey = builder.Configuration["N8n:ApiKey"] ?? string.Empty);

            builder.Services.AddAuthorizationBuilder()
                .AddPolicy(Policies.AdminOnly, p => p
                    .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
                    .RequireRole(nameof(UserRole.Admin)))
                .AddPolicy(Policies.Staff, p => p
                    .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
                    .RequireRole(Policies.StaffRoles))
                .AddPolicy(Policies.Kitchen, p => p
                    .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
                    .RequireRole(nameof(UserRole.Admin), nameof(UserRole.Cook)))
                .AddPolicy(Policies.Dispatch, p => p
                    .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
                    .RequireRole(nameof(UserRole.Admin), nameof(UserRole.Delivery)))
                .AddPolicy(Policies.N8n, p => p
                    .AddAuthenticationSchemes(ApiKeyAuthenticationHandler.SchemeName)
                    .RequireAuthenticatedUser());

            // Both Render and the Docker healthcheck sit behind a reverse proxy: without this every
            // client looks like the same "remote IP" and the per-IP rate limits throttle everyone at once.
            builder.Services.Configure<ForwardedHeadersOptions>(options =>
            {
                options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
                options.ForwardLimit = 1;
                options.KnownNetworks.Clear();
                options.KnownProxies.Clear();
            });

            // --- Rate limiting: sign-in, public orders and tracking, per IP ---
            builder.Services.AddRateLimiter(o =>
            {
                o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
                AddPerIpPolicy(o, RateLimits.Auth, 10);
                AddPerIpPolicy(o, RateLimits.Orders, 10);
                AddPerIpPolicy(o, RateLimits.Tracking, 30);
            });

            // --- CORS for Front-Hamburguesa ---
            var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
            builder.Services.AddCors(options =>
                options.AddPolicy(FrontCorsPolicy, policy => policy
                    .WithOrigins(allowedOrigins)
                    .AllowAnyHeader()
                    .AllowAnyMethod()
                    .AllowCredentials())); // SignalR negotiation

            var app = builder.Build();

            // Migrations + store settings (users are never created from configuration)
            await DatabaseInitializer.InitializeAsync(app.Services);

            // One-time console commands: run against the database, then exit (the web server is not started)
            var command = args.FirstOrDefault();
            if (command is not null && !command.StartsWith('-'))
            {
                Environment.ExitCode = command switch
                {
                    CreateAdminCommand.Name => await CreateAdminCommand.RunAsync(app.Services, args),
                    ResetPasswordCommand.Name => await ResetPasswordCommand.RunAsync(app.Services, args),
                    _ => UnknownCommand(command),
                };
                return;
            }

            // --- Pipeline (order matters) ---
            // Forwarded headers must run before anything that reads the scheme or client IP
            // (rate limiter, authentication, HSTS).
            app.UseForwardedHeaders();
            if (!app.Environment.IsDevelopment()) app.UseHsts();

            // The exception handler goes first so request logging
            // sees the exception and logs it with the request context.
            app.UseExceptionHandler();
            app.UseSerilogRequestLogging();

            // Swagger: always in Development, elsewhere only if Swagger:Enabled = true
            var enableSwagger = app.Environment.IsDevelopment()
                                || app.Configuration.GetValue<bool>("Swagger:Enabled");

            if (enableSwagger)
            {
                app.UseSwagger();
                app.UseSwaggerUI(options =>
                {
                    options.SwaggerEndpoint("/swagger/v1/swagger.json", "BackHamburguesa API v1");
                    options.RoutePrefix = "swagger";
                });
            }

            app.UseCors(FrontCorsPolicy);
            app.UseRateLimiter();
            app.UseAuthentication();
            app.UseAuthorization();

            app.MapHealthChecks("/health");
            app.MapControllers();
            app.MapHub<OrdersHub>(OrdersHub.Path);

            await app.RunAsync();
        }
        catch (Exception ex) when (ex is not HostAbortedException)
        {
            Log.Fatal(ex, "The API terminated unexpectedly");
            Environment.ExitCode = 1; // so Docker/CI notice the failure
        }
        finally
        {
            await Log.CloseAndFlushAsync();
        }
    }

    private static void AddPerIpPolicy(RateLimiterOptions options, string name, int permitLimit) =>
        options.AddPolicy(name, ctx => RateLimitPartition.GetFixedWindowLimiter(
            ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permitLimit,
                Window = TimeSpan.FromMinutes(1)
            }));

    private static int UnknownCommand(string command)
    {
        Console.Error.WriteLine($"Comando desconocido: '{command}'. Disponibles: {CreateAdminCommand.Name}, {ResetPasswordCommand.Name}.");
        return 2;
    }
}
