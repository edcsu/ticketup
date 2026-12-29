using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace TicketUp.SharedKernel.Http;

/// <summary>One class per endpoint. The host finds and maps them all.</summary>
public interface IEndpoint
{
    void Map(IEndpointRouteBuilder app);
}

/// <summary>For endpoints that outside services call, so they don't get a version in the URL.</summary>
public interface IUnversionedEndpoint : IEndpoint;

public static class EndpointExtensions
{
    public static void MapEndpoints(this IEndpointRouteBuilder app, IEnumerable<Assembly> assemblies, bool versioned)
    {
        var endpoints = assemblies.SelectMany(a => a.GetTypes())
            .Where(t => t is { IsAbstract: false, IsInterface: false } && t.IsAssignableTo(typeof(IEndpoint)))
            .Where(t => t.IsAssignableTo(typeof(IUnversionedEndpoint)) != versioned)
            .OrderBy(t => t.FullName);

        foreach (var type in endpoints)
            ((IEndpoint)Activator.CreateInstance(type, nonPublic: true)!).Map(app);
    }

    /// <summary>Documents what an endpoint returns, plus the usual error shape.</summary>
    public static RouteHandlerBuilder Returns<T>(this RouteHandlerBuilder b, int status = StatusCodes.Status200OK)
        => b.Produces<T>(status).ProducesProblem(400).ProducesProblem(404);

    public static RouteHandlerBuilder ReturnsNothing(this RouteHandlerBuilder b)
        => b.Produces(StatusCodes.Status204NoContent).ProducesProblem(400).ProducesProblem(404);
}

public static class RateLimits
{
    public const string Login = "login";
    public const string WaitingList = "waiting-list";
    public const string Checkout = "checkout";
    public const string Upload = "upload";
    public const string Export = "export";
    public const string None = "none";
}

public static class Policies
{
    public const string Admin = "admin";
}
