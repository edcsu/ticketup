using Microsoft.AspNetCore.HttpOverrides;
using NetEscapades.AspNetCore.SecurityHeaders.Infrastructure;

namespace TicketUp.Web;

internal static class WebSecurity
{
    public const string CsrfHeader = "X-TicketUp";

    public static void AddTicketUpHeaders(this IServiceCollection services) => services.AddSecurityHeaderPolicies()
        .SetPolicySelector(context => context.HttpContext.Request.Path.StartsWithSegments("/scalar") ? DocsHeaders : ApiHeaders);

    private static readonly HeaderPolicyCollection ApiHeaders = new HeaderPolicyCollection()
        .AddDefaultApiSecurityHeaders()
        .RemoveServerHeader();

    // The docs page needs its own scripts and styles. It only exists in development.
    private static readonly HeaderPolicyCollection DocsHeaders = new HeaderPolicyCollection()
        .AddContentTypeOptionsNoSniff()
        .AddFrameOptionsDeny()
        .RemoveServerHeader();

    /// <summary>
    /// The API sits behind Next.js, so the caller's real address comes in a header.
    /// We only believe that header from proxies listed in config. This computer is always trusted.
    /// </summary>
    public static void AddTrustedProxies(this IServiceCollection services, IConfiguration config)
        => services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            foreach (var network in config.GetSection("TrustedProxies").Get<string[]>() ?? [])
                options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
        });

    /// <summary>
    /// Browsers send cookies by themselves, so another site could trigger a request as you.
    /// Other sites can't add our custom header, so we ask for it on every change made with a cookie.
    /// </summary>
    public static void UseCsrfCheck(this IApplicationBuilder app) => app.Use(async (http, next) =>
    {
        var changesThings = !HttpMethods.IsGet(http.Request.Method) && !HttpMethods.IsHead(http.Request.Method) && !HttpMethods.IsOptions(http.Request.Method);
        var usesCookie = http.Request.Cookies.Count > 0 && !http.Request.Headers.ContainsKey("Authorization");

        if (changesThings && usesCookie && http.Request.Path.StartsWithSegments("/api") && !http.Request.Headers.ContainsKey(CsrfHeader))
        {
            await Results.Problem($"Send the {CsrfHeader} header with this request.", statusCode: 400).ExecuteAsync(http);
            return;
        }
        await next(http);
    });
}
