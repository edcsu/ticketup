using Ardalis.Result;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace TicketUp.SharedKernel.Features;

public interface IFeatureFlagProvider
{
    Task<bool> IsEnabledAsync(string flagName, FlagContext context, CancellationToken ct = default);
}

public sealed record FlagContext(Guid? UserId, string Environment);

public sealed record FeatureDefinition(string Name, string Description, bool SafeDefault);

/// <summary>Every flag the app knows. The safe default is used if we can't read the database.</summary>
public static class Features
{
    public const string NewOrders = "Ticketing.NewOrders";
    public const string DocumentUpload = "Documents.Upload";
    public const string ExportPdf = "Exports.Pdf";
    public const string ExportExcel = "Exports.Excel";
    public const string ExportCsv = "Exports.Csv";
    public const string PromoCodes = "Promotions.Codes";
    public const string Sms = "Notifications.Sms";

    public static string PaymentProvider(string provider) => $"Payments.{provider}";

    public static readonly IReadOnlyList<FeatureDefinition> All =
    [
        new(PaymentProvider("Flutterwave"), "Buyers can pay with Flutterwave", false),
        new(PaymentProvider("Mtn"), "Buyers can pay with MTN MoMo", false),
        new(PaymentProvider("Airtel"), "Buyers can pay with Airtel Money", false),
        new(PaymentProvider("Mpesa"), "Buyers can pay with M-Pesa", false),
        new(PaymentProvider("Paystack"), "Buyers can pay with Paystack", false),
        new(PaymentProvider("Stripe"), "Buyers can pay with Stripe", false),
        new(PaymentProvider("Wave"), "Buyers can pay with Wave", false),
        new(NewOrders, "New ticket orders and waiting list joins", true),
        new(DocumentUpload, "New file uploads. Downloads always work", true),
        new(ExportPdf, "PDF exports", true),
        new(ExportExcel, "Excel exports", true),
        new(ExportCsv, "CSV exports", true),
        new(PromoCodes, "Promo codes at checkout", true),
        new(Sms, "Text messages. Each one costs money", false)
    ];
}

/// <summary>Short way to check a flag for the person making this request.</summary>
public sealed class FeatureChecker(IFeatureFlagProvider provider, ICurrentUser user, IHostEnvironment env)
{
    public Task<bool> IsOnAsync(string flag, CancellationToken ct = default)
        => provider.IsEnabledAsync(flag, new FlagContext(user.Id, env.EnvironmentName), ct);
}

public static class FeatureEndpointExtensions
{
    /// <summary>Blocks an endpoint or group while a flag is off.</summary>
    public static TBuilder RequireFeature<TBuilder>(this TBuilder builder, string flag) where TBuilder : IEndpointConventionBuilder
        => builder.AddEndpointFilter(async (context, next) =>
        {
            var features = context.HttpContext.RequestServices.GetRequiredService<FeatureChecker>();
            return await features.IsOnAsync(flag, context.HttpContext.RequestAborted)
                ? await next(context)
                : Result.Unavailable("This feature is switched off right now.").ToApiResult();
        });
}
