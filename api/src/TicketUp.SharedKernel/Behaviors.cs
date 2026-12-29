using System.Diagnostics;
using Ardalis.Result;
using Ardalis.Result.FluentValidation;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;

namespace TicketUp.SharedKernel;

/// <summary>Logs the name and time of each request. Never its contents, which can hold passwords.</summary>
public sealed class LoggingBehavior<TRequest, TResponse>(ILogger<LoggingBehavior<TRequest, TResponse>> logger)
    : IPipelineBehavior<TRequest, TResponse> where TRequest : notnull
{
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        var response = await next(ct);
        var status = response is IResult result ? result.Status.ToString() : "Done";
        logger.LogInformation("{Request} finished with {Status} in {Ms} ms",
            typeof(TRequest).Name, status, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        return response;
    }
}

/// <summary>Runs FluentValidation first. Bad input becomes an Invalid result instead of an exception.</summary>
public sealed class ValidationBehavior<TRequest, TResponse>(IEnumerable<IValidator<TRequest>> validators)
    : IPipelineBehavior<TRequest, TResponse> where TRequest : notnull
{
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken ct)
    {
        List<ValidationError> errors = [];
        foreach (var validator in validators)
            errors.AddRange((await validator.ValidateAsync(request, ct)).AsErrors());

        if (errors.Count == 0) return await next(ct);

        var type = typeof(TResponse);
        if (type == typeof(Result)) return (TResponse)(object)Result.Invalid(errors);
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Result<>))
            return (TResponse)type.GetMethod(nameof(Result.Invalid), [typeof(IEnumerable<ValidationError>)])!.Invoke(null, [errors])!;

        throw new ValidationException(string.Join(" ", errors.Select(e => e.ErrorMessage)));
    }
}
