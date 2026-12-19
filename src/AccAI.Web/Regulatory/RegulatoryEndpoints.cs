using System.Security.Claims;
using AccAI.Data.Regulatory;

namespace AccAI.Web.Regulatory;

/// <summary>Serves the archived original of a regulatory document to regulatory administrators, after checking its SHA-256.</summary>
public static class RegulatoryEndpoints
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/admin/regulatory-center/documents/{id:int}/original", async (int id, HttpContext ctx, RegulatoryAccess access, RegulatoryCenterService center) =>
        {
            if (!access.IsAdministrator(ctx.User.FindFirstValue(ClaimTypes.Name))) return Results.Forbid();
            try
            {
                var (content, type, name) = await center.OriginalAsync(id, ctx.RequestAborted);
                // Shown as a download or as plain text, never rendered as HTML from the original site in our origin.
                ctx.Response.Headers["Content-Security-Policy"] = "default-src 'none'; sandbox";
                return Results.File(content, type, name);
            }
            catch (InvalidOperationException e) { return Results.Problem(e.Message, statusCode: 409); }
            catch (FileNotFoundException) { return Results.NotFound(); }
        }).RequireAuthorization();
    }
}
