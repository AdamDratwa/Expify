using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Expify.Api.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Expify.Api.Auth;

public record AuthRequest(string? Email, string? Password);

public record AuthUserResponse(string Email);

// The smallest API the sign-in UI needs. Every message here is safe to show to the user.
public static class AuthEndpoints
{
    public const string DuplicateEmailMessage = "An account with this email already exists.";
    public const string InvalidCredentialsMessage = "Email or password is incorrect.";
    public const string LockedOutMessage = "Too many attempts. Try again in 15 minutes.";
    public const string TooManyRequestsMessage = "Too many requests. Try again in a minute.";

    // Rate-limiter policy for register and login (configured in Program.cs).
    public const string RateLimitPolicy = "auth";

    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/auth");

        group.MapPost("/register", RegisterAsync).WithName("AuthRegister").AllowAnonymous()
            .RequireRateLimiting(RateLimitPolicy);
        group.MapPost("/login", LoginAsync).WithName("AuthLogin").AllowAnonymous()
            .RequireRateLimiting(RateLimitPolicy);
        group.MapPost("/logout", LogoutAsync).WithName("AuthLogout").RequireAuthorization();
        group.MapGet("/me", MeAsync).WithName("AuthMe").RequireAuthorization();

        return app;
    }

    private static async Task<IResult> RegisterAsync(
        AuthRequest request,
        UserManager<AppUser> userManager,
        SignInManager<AppUser> signInManager)
    {
        var email = request.Email?.Trim() ?? string.Empty;
        var password = request.Password ?? string.Empty;

        var errors = new Dictionary<string, string[]>();
        if (email.Length == 0 || !new EmailAddressAttribute().IsValid(email))
        {
            errors["email"] = ["Enter a valid email address."];
        }
        if (password.Length == 0)
        {
            errors["password"] = ["Enter a password."];
        }
        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var user = new AppUser { UserName = email, Email = email };
        IdentityResult result;
        try
        {
            result = await userManager.CreateAsync(user, password);
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 })
        {
            // Two registrations for the same email at once: both pass Identity's uniqueness check,
            // and the unique username index rejects the second.
            return Results.Problem(DuplicateEmailMessage, statusCode: StatusCodes.Status409Conflict);
        }

        if (!result.Succeeded)
        {
            // The username is the email, so a taken email shows up as either error code.
            if (result.Errors.Any(e => e.Code is "DuplicateEmail" or "DuplicateUserName"))
            {
                return Results.Problem(DuplicateEmailMessage, statusCode: StatusCodes.Status409Conflict);
            }

            var validation = result.Errors
                .GroupBy(e => e.Code.StartsWith("Password", StringComparison.Ordinal) ? "password" : "email")
                .ToDictionary(g => g.Key, g => g.Select(e => e.Description).ToArray());
            return Results.ValidationProblem(validation);
        }

        await signInManager.SignInAsync(user, isPersistent: true);
        return Results.Created("/api/auth/me", new AuthUserResponse(user.Email!));
    }

    private static async Task<IResult> LoginAsync(
        AuthRequest request,
        UserManager<AppUser> userManager,
        SignInManager<AppUser> signInManager)
    {
        var email = request.Email?.Trim() ?? string.Empty;
        var password = request.Password ?? string.Empty;

        // Identity's normalized email makes the lookup case-insensitive. An unknown email gets the
        // same answer as a wrong password.
        var user = email.Length == 0 ? null : await userManager.FindByEmailAsync(email);
        if (user is null)
        {
            return Results.Problem(InvalidCredentialsMessage, statusCode: StatusCodes.Status401Unauthorized);
        }

        var result = await signInManager.PasswordSignInAsync(user, password, isPersistent: true, lockoutOnFailure: true);
        if (result.IsLockedOut)
        {
            return Results.Problem(LockedOutMessage, statusCode: StatusCodes.Status401Unauthorized);
        }
        if (!result.Succeeded)
        {
            return Results.Problem(InvalidCredentialsMessage, statusCode: StatusCodes.Status401Unauthorized);
        }

        return Results.Ok(new AuthUserResponse(user.Email!));
    }

    private static async Task<IResult> LogoutAsync(SignInManager<AppUser> signInManager)
    {
        await signInManager.SignOutAsync();
        return Results.NoContent();
    }

    private static async Task<IResult> MeAsync(ClaimsPrincipal principal, UserManager<AppUser> userManager)
    {
        // A valid cookie for an account that no longer exists is treated as signed out.
        var user = await userManager.GetUserAsync(principal);
        return user?.Email is { } email
            ? Results.Ok(new AuthUserResponse(email))
            : Results.Problem(statusCode: StatusCodes.Status401Unauthorized);
    }
}
