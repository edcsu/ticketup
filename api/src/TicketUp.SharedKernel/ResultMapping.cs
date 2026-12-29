using Ardalis.Result;
using Ardalis.Result.AspNetCore;
using Microsoft.AspNetCore.Http;
using HttpResult = Microsoft.AspNetCore.Http.IResult;
using ArdalisResult = Ardalis.Result.IResult;

namespace TicketUp.SharedKernel;

public static class ResultMapping
{
    /// <summary>
    /// Turns our result into an HTTP response. The library does the rest, but it returns bad input
    /// as a bare list and adds filler text to errors, so those become plain ProblemDetails here.
    /// </summary>
    public static HttpResult ToApiResult<T>(this Result<T> result) => result.Status switch
    {
        ResultStatus.Ok => Results.Ok(result.Value),
        ResultStatus.Created => Results.Created(string.IsNullOrEmpty(result.Location) ? null : result.Location, result.Value),
        _ => Failure(result) ?? result.ToMinimalApiResult()
    };

    public static HttpResult ToApiResult(this Result result) => result.Status switch
    {
        ResultStatus.Ok or ResultStatus.NoContent => Results.NoContent(),
        _ => Failure(result) ?? result.ToMinimalApiResult()
    };

    private static HttpResult? Failure(ArdalisResult result)
    {
        var detail = result.Errors.Any() ? string.Join(" ", result.Errors) : null;
        return result.Status switch
        {
            ResultStatus.Invalid => Invalid(result.ValidationErrors),
            ResultStatus.Unauthorized => Results.Problem(detail ?? "Please sign in.", statusCode: 401),
            ResultStatus.Forbidden => Results.Problem(detail ?? "You are not allowed to do this.", statusCode: 403),
            ResultStatus.NotFound => Results.Problem(detail ?? "We could not find that.", statusCode: 404),
            ResultStatus.Conflict => Results.Problem(detail, statusCode: 409),
            ResultStatus.Error => Results.Problem(detail, statusCode: 422),
            ResultStatus.Unavailable => Results.Problem(detail, statusCode: 503),
            _ => null
        };
    }

    private static HttpResult Invalid(IEnumerable<ValidationError> errors) => Results.ValidationProblem(errors
        .GroupBy(e => string.IsNullOrEmpty(e.Identifier) ? "general" : char.ToLowerInvariant(e.Identifier[0]) + e.Identifier[1..])
        .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).ToArray()));

    /// <summary>One field, one message.</summary>
    public static ValidationError Error(string field, string message) => new() { Identifier = field, ErrorMessage = message };
}
