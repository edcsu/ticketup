using Asp.Versioning;
using Microsoft.OpenApi;
using Scalar.AspNetCore;

namespace TicketUp.Web;

internal static class ApiDocs
{
    public static void AddVersioningAndDocs(this IServiceCollection services)
    {
        services.AddApiVersioning(options =>
        {
            options.DefaultApiVersion = new ApiVersion(1);
            options.ReportApiVersions = true;
            options.ApiVersionReader = new UrlSegmentApiVersionReader();
        }).AddApiExplorer(options =>
        {
            options.GroupNameFormat = "'v'VVV";
            options.SubstituteApiVersionInUrl = true;
        }).AddOpenApi(options => options.Document.AddDocumentTransformer((document, _, _) =>
        {
            document.Info.Title = "TicketUp API";
            document.Servers = [];
            document.Components ??= new OpenApiComponents();
            document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
            document.Components.SecuritySchemes["Bearer"] = new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.Http,
                Scheme = "bearer",
                Description = "Get a token from POST /api/v1/auth/token."
            };
            return Task.CompletedTask;
        }));
    }

    public static void MapDocs(this WebApplication app)
    {
        app.MapOpenApi().WithDocumentPerVersion().DisableRateLimiting();
        app.MapScalarApiReference(options => options
            .WithTitle("TicketUp API")
            .AddPreferredSecuritySchemes("Bearer")).DisableRateLimiting();
    }
}
