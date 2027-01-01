using System.Diagnostics;
using System.Text.Json.Serialization;
using Asp.Versioning;
using Serilog;
using TicketUp.Auditing;
using TicketUp.Events;
using TicketUp.Exports;
using TicketUp.FeatureFlags;
using TicketUp.Notifications;
using TicketUp.Organizers;
using TicketUp.CheckIn;
using TicketUp.Documents;
using TicketUp.Payments;
using TicketUp.Reporting;
using TicketUp.Promotions;
using TicketUp.SharedKernel;
using TicketUp.SharedKernel.Data;
using TicketUp.SharedKernel.Http;
using TicketUp.Ticketing;
using TicketUp.Users;
using TicketUp.Web;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;
var services = builder.Services;

services.AddSerilog((_, log) => log.ReadFrom.Configuration(config).Enrich.FromLogContext().HidePrivateAddresses().AlsoSendToDashboard(config));
services.AddTelemetry(config);
services.AddSingleton(TimeProvider.System);
services.AddHttpContextAccessor();
services.AddScoped<ICurrentUser, HttpCurrentUser>();

// Modules. Auditing goes first because its migration creates the table the others write to.
var modules = new ModuleRegistry();
services.AddAuditingModule(config, modules);
services.AddFeatureFlagsModule(config, modules);
services.AddUsersModule(config, modules, builder.Environment);
services.AddOrganizersModule(config, modules);
services.AddEventsModule(config, modules);
services.AddTicketingModule(config, modules);
services.AddPromotionsModule(config, modules);
services.AddPaymentsModule(config, modules, builder.Environment);
services.AddDocumentsModule(config, modules);
services.AddCheckInModule(config, modules);
services.AddReportingModule(config, modules);
services.AddNotificationsModule(config, modules);
services.AddExports();
services.AddSharedKernel(modules);
services.AddSingleton(modules);

services.AddAuthorizationBuilder().AddPolicy(Policies.Admin, p => p.RequireRole(Roles.Admin));

services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
{
    context.ProblemDetails.Instance = context.HttpContext.Request.Path;
    context.ProblemDetails.Extensions["traceId"] = Activity.Current?.TraceId.ToString() ?? context.HttpContext.TraceIdentifier;
});
services.AddExceptionHandler<ValidationErrorHandler>();
services.AddExceptionHandler<BadRequestErrorHandler>();
services.AddExceptionHandler<DatabaseConflictHandler>();
services.AddExceptionHandler<UnexpectedErrorHandler>();
// Without this, bad JSON is only an exception in development.
services.Configure<RouteHandlerOptions>(o => o.ThrowOnBadRequest = true);

services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
    // Numbers must be real numbers, not text. This also keeps the generated web types simple.
    o.SerializerOptions.NumberHandling = JsonNumberHandling.Strict;
});

services.AddVersioningAndDocs();
services.AddTicketUpRateLimits();
services.AddTicketUpHeaders();
services.AddTrustedProxies(config);
services.AddSignalR();
services.AddSingleton<ILiveUpdates, LiveUpdates>();
services.AddHealthChecks().AddCheck<DatabaseHealth>("database");

var app = builder.Build();

if (config.GetValue("Database:MigrateOnStart", app.Environment.IsDevelopment()))
    await app.Services.MigrateAllAsync(modules);

// Order matters here.
app.UseSecurityHeaders();
app.UseForwardedHeaders();
app.UseSerilogRequestLogging();
app.UseExceptionHandler();
app.UseStatusCodePages();
if (!app.Environment.IsDevelopment()) app.UseHsts();
app.UseRouting();
app.UseAuthentication();
app.UseRateLimiter();
app.UseCsrfCheck();
app.UseAuthorization();

var versions = app.NewApiVersionSet().HasApiVersion(new ApiVersion(1)).ReportApiVersions().Build();
app.MapGroup("/api/v{version:apiVersion}").WithApiVersionSet(versions).MapEndpoints(modules.Assemblies, versioned: true);
app.MapEndpoints(modules.Assemblies, versioned: false);
app.MapHub<LiveHub>("/hubs/live");
app.MapHealthChecks("/health").DisableRateLimiting();
if (app.Environment.IsDevelopment()) app.MapDocs();

await app.RunAsync();
