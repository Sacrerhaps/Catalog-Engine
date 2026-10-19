using CatalogEngine.Studio.Infrastructure;
using Microsoft.AspNetCore.Localization;

namespace CatalogEngine.Studio;

/// <summary>The few endpoints that are not pages: the language switch and rendered PDF pages.</summary>
public static class StudioEndpoints
{
    public static void MapStudioEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.MapGet("/culture/{culture}", (string culture, string? returnUrl, HttpContext context) =>
        {
            if (culture is "en" or "tr")
            {
                context.Response.Cookies.Append(
                    CookieRequestCultureProvider.DefaultCookieName,
                    CookieRequestCultureProvider.MakeCookieValue(new RequestCulture(culture)),
                    new CookieOptions { MaxAge = TimeSpan.FromDays(365), IsEssential = true, HttpOnly = true, SameSite = SameSiteMode.Lax });
            }

            return Results.LocalRedirect(returnUrl is { Length: > 0 } && returnUrl.StartsWith('/') && !returnUrl.StartsWith("//", StringComparison.Ordinal) && !returnUrl.StartsWith("/\\", StringComparison.Ordinal) ? returnUrl : "/");
        });

        app.MapGet("/w/{workspaceId:long}/files/{fileId:long}/page/{page:int}.png", (long workspaceId, long fileId, int page, StudioStore store, PdfPageRenderer renderer) =>
        {
            var file = store.FindFile(workspaceId, fileId);
            if (file is null || !file.IsPdf)
            {
                return Results.NotFound();
            }

            try
            {
                var png = renderer.RenderPng(file, () => store.ReadFileContent(workspaceId, fileId) ?? [], page);
                return Results.File(png, "image/png");
            }
            catch (CatalogEngineException ex)
            {
                return Results.Problem(ex.Message, statusCode: StatusCodes.Status404NotFound);
            }
        });
    }
}

/// <summary>Marker type of the shared UI strings (Resources/SharedResource.tr.resx; English is the key itself).</summary>
public sealed class SharedResource
{
}
