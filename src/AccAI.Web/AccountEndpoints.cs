using System.Security.Claims;
using AccAI.Core.Entities;
using AccAI.Data;
using AccAI.Data.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Web;

public sealed class SignUpOptions
{
    /// <summary>Turns public sign-up off, e.g. while the server is being tested.</summary>
    public bool Enabled { get; set; } = true;
}

/// <summary>Sign-in, sign-up and sign-out. They set the cookie, so they are plain form posts, not interactive pages.</summary>
public static class AccountEndpoints
{
    public const string OfficeClaim = "accai:office";

    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/account").RequireRateLimiting("account");

        g.MapPost("/login", async ([FromForm] string email, [FromForm] string password, [FromForm] string? returnUrl,
            HttpContext ctx, DbContextOptions<AccAIDbContext> options, LoginThrottle throttle) =>
        {
            email ??= "";
            if (throttle.IsLocked(email)) return Results.Redirect("/account/login?error=locked&email=" + Uri.EscapeDataString(email));
            await using var db = new AccAIDbContext(options);
            var user = await new OfficeService(db).AuthenticateAsync(email, password ?? "");
            if (user == null)
            {
                throttle.Failed(email);
                return Results.Redirect("/account/login?error=1&email=" + Uri.EscapeDataString(email));
            }
            throttle.Succeeded(email);
            await SignInAsync(ctx, user);
            return Results.LocalRedirect(SafeReturn(returnUrl));
        });

        g.MapPost("/signup", async ([FromForm] string office, [FromForm] string fullName, [FromForm] string email,
            [FromForm] string password, [FromForm] string confirm, [FromForm] string? terms,
            HttpContext ctx, DbContextOptions<AccAIDbContext> options, SignUpOptions signUp) =>
        {
            if (!signUp.Enabled) return Results.Redirect("/account/signup");
            var errors = new List<string>();
            if (password != confirm) errors.Add("Паролите не съвпадат.");
            if (terms != "on") errors.Add("Приемете условията за ползване и политиката за поверителност.");
            User? admin = null;
            if (errors.Count == 0)
            {
                try
                {
                    await using var db = new AccAIDbContext(options);
                    (_, admin) = await new OfficeService(db).SignUpAsync(office ?? "", email ?? "", fullName ?? "", password ?? "");
                }
                catch (ValidationFailedException e) { errors.AddRange(e.Errors); }
            }
            if (admin == null)
            {
                var q = $"?office={Uri.EscapeDataString(office ?? "")}&fullName={Uri.EscapeDataString(fullName ?? "")}&email={Uri.EscapeDataString(email ?? "")}" +
                        string.Concat(errors.Select(e => "&error=" + Uri.EscapeDataString(e)));
                return Results.Redirect("/account/signup" + q);
            }
            await SignInAsync(ctx, admin);
            return Results.LocalRedirect("/?welcome=1");
        });

        app.MapPost("/account/logout", async (HttpContext ctx) =>
        {
            await ctx.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.LocalRedirect("/account/login");
        }).DisableAntiforgery();

        // Used when a signed-in user turns out to be disabled. Signing someone out is harmless, so GET is fine.
        app.MapGet("/account/signout", async (HttpContext ctx) =>
        {
            await ctx.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.LocalRedirect("/account/login");
        });
    }

    private static string SafeReturn(string? url) =>
        !string.IsNullOrEmpty(url) && url.StartsWith('/') && !url.StartsWith("//") && !url.StartsWith("/\\") && !url.StartsWith("/account") ? url : "/";

    private static Task SignInAsync(HttpContext ctx, User user)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Name, user.UserName),
            new(ClaimTypes.Role, user.Role.ToString()),
            new(OfficeClaim, user.OfficeId!.Value.ToString()),
        };
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme));
        return ctx.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal, new AuthenticationProperties { IsPersistent = true });
    }
}
