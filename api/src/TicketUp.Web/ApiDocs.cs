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
        }).AddOpenApi(options =>
        {
            options.Document.AddOperationTransformer((operation, context, _) =>
            {
                AddMissingRouteIds(operation, context.Description.RelativePath ?? "");
                return Task.CompletedTask;
            });
            options.Document.AddDocumentTransformer((document, _, _) =>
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
            });
        });
    }

    /// <summary>A few endpoints read an ID straight from the address, which the docs can't see by themselves.</summary>
    private static void AddMissingRouteIds(OpenApiOperation operation, string path)
    {
        operation.Parameters ??= [];
        foreach (var name in path.Split('/').Where(part => part.StartsWith('{')).Select(part => part.Trim('{', '}').Split(':')[0]))
        {
            if (operation.Parameters.Any(p => p.Name == name)) continue;
            operation.Parameters.Add(new OpenApiParameter
            {
                Name = name,
                In = ParameterLocation.Path,
                Required = true,
                Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uuid" }
            });
        }
    }

    public static void MapDocs(this WebApplication app)
    {
        app.MapOpenApi().WithDocumentPerVersion().DisableRateLimiting();
        app.MapScalarApiReference(options => options
            .WithTitle("TicketUp API")
            .AddPreferredSecuritySchemes("Bearer")).DisableRateLimiting();
    }
}
