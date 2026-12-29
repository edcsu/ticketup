using FluentValidation;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace TicketUp.Web;

// These run in the order they are registered. The first one that knows the error answers it.

internal sealed class ValidationErrorHandler(IProblemDetailsService problems) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext http, Exception exception, CancellationToken ct)
    {
        if (exception is not ValidationException error) return false;
        http.Response.StatusCode = StatusCodes.Status400BadRequest;
        return await problems.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = http,
            ProblemDetails = new HttpValidationProblemDetails(error.Errors.GroupBy(e => e.PropertyName)
                .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).ToArray()))
        });
    }
}

/// <summary>A request the server could not read, such as broken JSON or a file that is too big.</summary>
internal sealed class BadRequestErrorHandler(IProblemDetailsService problems) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext http, Exception exception, CancellationToken ct)
    {
        if (exception is not BadHttpRequestException error) return false;
        http.Response.StatusCode = error.StatusCode;
        return await problems.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = http,
            ProblemDetails =
            {
                Status = error.StatusCode,
                Detail = error.StatusCode == 413 ? "That is too large." : "We could not read that request. Please check what you sent."
            }
        });
    }
}

/// <summary>Two people changed the same thing, or something must be unique and isn't.</summary>
internal sealed class DatabaseConflictHandler(IProblemDetailsService problems, ILogger<DatabaseConflictHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext http, Exception exception, CancellationToken ct)
    {
        var duplicate = exception is DbUpdateException { InnerException: PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } };
        if (!duplicate && exception is not DbUpdateConcurrencyException) return false;

        logger.LogWarning(exception, "Database conflict on {Path}", http.Request.Path);
        http.Response.StatusCode = StatusCodes.Status409Conflict;
        return await problems.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = http,
            ProblemDetails =
            {
                Status = 409,
                Detail = duplicate ? "That already exists." : "Someone else just changed this. Refresh and try again."
            }
        });
    }
}

/// <summary>Everything else. The details go to the log. The caller only gets a trace ID.</summary>
internal sealed class UnexpectedErrorHandler(IProblemDetailsService problems, ILogger<UnexpectedErrorHandler> logger) : IExceptionHandler
{
    private const int ClientLeft = 499;

    public async ValueTask<bool> TryHandleAsync(HttpContext http, Exception exception, CancellationToken ct)
    {
        if (exception is OperationCanceledException && http.RequestAborted.IsCancellationRequested)
        {
            http.Response.StatusCode = ClientLeft;
            return true;
        }

        logger.LogError(exception, "Unexpected error on {Method} {Path}", http.Request.Method, http.Request.Path);
        http.Response.StatusCode = StatusCodes.Status500InternalServerError;
        return await problems.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = http,
            ProblemDetails = { Status = 500, Detail = "Something went wrong on our side. Please try again." }
        });
    }
}
