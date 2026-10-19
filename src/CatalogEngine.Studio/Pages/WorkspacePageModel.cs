using CatalogEngine.Studio.Infrastructure;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Localization;

namespace CatalogEngine.Studio.Pages;

/// <summary>A page inside one workspace: loads it, and shows the workspace's navigation.</summary>
public abstract class WorkspacePageModel(StudioStore store, IStringLocalizer<SharedResource> localizer) : PageModel
{
    protected StudioStore Store { get; } = store;

    protected IStringLocalizer<SharedResource> T { get; } = localizer;

    public Workspace Workspace { get; private set; } = null!;

    /// <summary>Which item of the workspace navigation is highlighted.</summary>
    protected abstract string Section { get; }

    protected bool TryLoad(long workspaceId)
    {
        var workspace = Store.FindWorkspace(workspaceId);
        if (workspace is null)
        {
            return false;
        }

        Workspace = workspace;
        ViewData["Workspace"] = workspace;
        ViewData["Section"] = Section;
        return true;
    }

    protected void Flash(string message) => TempData["Message"] = message;

    protected void FlashError(string message) => TempData["Error"] = message;

    protected string Actor => StudioActor.Of(HttpContext);
}
