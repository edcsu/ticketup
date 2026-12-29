using Ardalis.Result;
using FluentValidation;
using Microsoft.AspNetCore.Identity;
using TicketUp.SharedKernel;

namespace TicketUp.Users;

internal static class IdentityErrors
{
    /// <summary>Links Identity's messages to the form field they belong to.</summary>
    public static Result ToInvalid(this IdentityResult result) => Result.Invalid(result.Errors
        // The username is the email, so a taken email would be reported twice.
        .Where(e => e.Code != nameof(IdentityErrorDescriber.DuplicateUserName))
        .Select(e => ResultMapping.Error(FieldFor(e.Code), e.Code switch
        {
            nameof(IdentityErrorDescriber.DuplicateEmail) => "This email already has an account.",
            nameof(IdentityErrorDescriber.InvalidToken) => "This link is wrong or has expired. Ask for a new one.",
            nameof(IdentityErrorDescriber.PasswordMismatch) => "That is not your current password.",
            _ => e.Description
        })).ToArray());

    private static string FieldFor(string code) => code switch
    {
        nameof(IdentityErrorDescriber.PasswordMismatch) => "currentPassword",
        _ when code.StartsWith("Password") => "password",
        _ when code.Contains("Email") || code.Contains("UserName") => "email",
        nameof(IdentityErrorDescriber.InvalidToken) => "token",
        _ => "general"
    };
}

internal static class UserRules
{
    public static IRuleBuilderOptions<T, string> IsEmail<T>(this IRuleBuilder<T, string> rule)
        => rule.NotEmpty().EmailAddress().MaximumLength(256).WithName("Email");

    /// <summary>Numbers must include the country code, so we know which network to text.</summary>
    public static IRuleBuilderOptions<T, string?> IsPhone<T>(this IRuleBuilder<T, string?> rule)
        => rule.Matches(@"^\+[1-9]\d{7,14}$").WithMessage("Use the full number with country code, like +256700123456.");
}
