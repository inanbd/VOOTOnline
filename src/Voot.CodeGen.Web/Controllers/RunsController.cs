using Microsoft.AspNetCore.Mvc;
using Voot.CodeGen.Application.Services;
using Voot.CodeGen.Domain.Generation;
using Voot.CodeGen.Web.Filters;
using Voot.CodeGen.Web.ViewModels;

namespace Voot.CodeGen.Web.Controllers;

public sealed class RunsController(
    ChangeSubmissionService submissions,
    RunHistoryService history,
    ArtifactDownloadService downloads,
    GeneratedFileService generatedFiles,
    ProjectAccessService access) : Controller
{
    /// <summary>The SQL editor for a project.</summary>
    [HttpGet]
    public async Task<IActionResult> Submit(Guid projectId, CancellationToken cancellationToken)
    {
        var project = await access.RequireAccessAsync(projectId, cancellationToken);

        return View(new SubmitChangeViewModel
        {
            ProjectId = project.Id,
            ProjectName = project.Name,
            ConnectionStringSummary = project.ConnectionStringSummary,
            UsesTransaction = project.Settings.UseTransactionForSql,
            // Applying a change usually touches a few tables, so default to just those. With no
            // baseline to compare against, the run still falls back to every table.
            Scope = GenerationScope.ChangedTables
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Submit(SubmitChangeViewModel model, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            return await RedisplaySubmitAsync(model, cancellationToken);
        }

        var runId = await this.TryDomainAsync(() => submissions.SubmitAsync(
            model.ProjectId, model.SqlText, model.Title, model.Scope, cancellationToken));

        if (!ModelState.IsValid)
        {
            return await RedisplaySubmitAsync(model, cancellationToken);
        }

        return RedirectToAction(nameof(Details), new { id = runId });
    }

    /// <summary>
    /// Regenerates from the current schema without applying any SQL. With no scope posted,
    /// the project's default applies.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Regenerate(
        Guid projectId, GenerationScope? scope, CancellationToken cancellationToken)
    {
        var runId = await submissions.RegenerateAsync(projectId, scope, cancellationToken);

        return RedirectToAction(nameof(Details), new { id = runId });
    }

    public async Task<IActionResult> Details(Guid id, CancellationToken cancellationToken)
    {
        var detail = await history.GetRunDetailAsync(id, cancellationToken);
        var project = await access.RequireAccessAsync(detail.Run.ProjectId, cancellationToken);

        return View(new RunDetailViewModel { Detail = detail, Project = project });
    }

    /// <summary>Polled by the run page while a run is in flight.</summary>
    [HttpGet]
    public async Task<IActionResult> Status(Guid id, CancellationToken cancellationToken) =>
        Json(await history.GetStatusAsync(id, cancellationToken));

    /// <summary>Streams the generated archive back to the browser.</summary>
    [HttpGet]
    public async Task<IActionResult> Download(Guid id, CancellationToken cancellationToken)
    {
        var (content, fileName) = await downloads.OpenAsync(id, cancellationToken);

        return File(content, "application/zip", fileName);
    }

    /// <summary>
    /// One generated file's text: JSON for the run page's viewer, or with <paramref name="raw"/>
    /// the bare text, to open in a tab of its own.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> ViewFile(Guid id, long fileId, bool raw, CancellationToken cancellationToken)
    {
        var view = await generatedFiles.ReadAsync(id, fileId, cancellationToken);

        if (!raw)
        {
            return Json(new
            {
                path = view.File.RelativePath,
                content = view.Content,
                truncated = view.Truncated,
                source = view.Source.ToString().ToLowerInvariant(),
                note = view.Note
            });
        }

        if (view.Content is null)
        {
            return NotFound(view.Note);
        }

        // Shown as text whatever the file is: generated code must never be run by the browser.
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";

        // A file generated again rather than read from the run's archive says so at the top, so
        // a copy taken from this tab is not mistaken for what the run produced.
        var text = view.Note is null ? view.Content : $"[Note: {view.Note}]\n\n{view.Content}";

        if (view.Truncated)
        {
            text += "\n\n[Cut short: the file is longer than this viewer shows.]";
        }

        return Content(text, "text/plain; charset=utf-8");
    }

    private async Task<IActionResult> RedisplaySubmitAsync(
        SubmitChangeViewModel model, CancellationToken cancellationToken)
    {
        var project = await access.RequireAccessAsync(model.ProjectId, cancellationToken);

        model.ProjectName = project.Name;
        model.ConnectionStringSummary = project.ConnectionStringSummary;
        model.UsesTransaction = project.Settings.UseTransactionForSql;

        return View("Submit", model);
    }
}
