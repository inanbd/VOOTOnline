using Voot.CodeGen.Application.Abstractions;
using Voot.CodeGen.Domain.Common;
using Voot.CodeGen.Domain.Generation;
using Voot.CodeGen.Domain.Projects;
using Voot.CodeGen.Domain.Schema;
using Voot.CodeGen.Generation;

namespace Voot.CodeGen.Application.Services;

/// <summary>
/// Shows one file a run generated. Nothing new is stored for it: the file is read out of the
/// run's archive, and when retention has removed the archive it is generated again on the spot
/// from the project's current schema, with a note that it may differ from what the run made.
/// </summary>
public sealed class GeneratedFileService(
    IGenerationRepository repository,
    IConnectionStringProtector protector,
    ISchemaReader schemaReader,
    ICodeGenerator generator,
    IArtifactStorage storage,
    IArchiveReader archiveReader,
    ProjectAccessService access)
{
    /// <summary>The most text shown for one file; generated files are far smaller.</summary>
    public const int MaxChars = 2_000_000;

    /// <exception cref="NotFoundException">No such run, or the file is not one of the run's.</exception>
    /// <exception cref="ForbiddenException">The caller is not assigned to the run's project.</exception>
    public async Task<GeneratedFileView> ReadAsync(
        Guid runId, long fileId, CancellationToken cancellationToken = default)
    {
        var run = await repository.GetRunAsync(runId, cancellationToken) ?? throw new NotFoundException("Run");
        var project = await access.RequireAccessAsync(run.ProjectId, cancellationToken);

        // The file has to belong to this run's archive, so an id from another run, or another
        // project, is not found rather than served.
        var artifact = await repository.GetArtifactForRunAsync(runId, cancellationToken)
            ?? throw new NotFoundException("File");
        var files = await repository.GetArtifactFilesAsync(artifact.Id, cancellationToken);
        var file = files.FirstOrDefault(f => f.Id == fileId) ?? throw new NotFoundException("File");

        // Tables of the same name in different schemas give files with one path. Rows were
        // recorded in the order the files were written, so the file's place among its
        // namesakes picks the right one out of the archive, and out of a fresh generation.
        var samePath = files
            .Where(f => string.Equals(f.RelativePath, file.RelativePath, StringComparison.Ordinal))
            .OrderBy(f => f.Id)
            .ToList();
        var sameSource = samePath
            .Where(f => IsSameSource(f.Emitter, f.TableName, f.TableOwner, file))
            .ToList();

        if (await ReadFromArchiveAsync(artifact, file, samePath.IndexOf(file), cancellationToken) is { } stored)
        {
            return new GeneratedFileView(file, stored.Content, stored.Truncated, GeneratedFileSource.Archive, null);
        }

        return await RegenerateAsync(run, project, file, sameSource.IndexOf(file), sameSource.Count, cancellationToken);
    }

    /// <summary>
    /// The archive is gone, so the file is generated again from the schema as it is now, in the
    /// style the run used. Only the file's own table is generated, with the whole schema still
    /// there for context, so one file does not cost a whole run.
    /// </summary>
    /// <param name="occurrence">The file's place among the run's files from the same source.</param>
    /// <param name="sourceCount">How many of the run's files share its path and source.</param>
    private async Task<GeneratedFileView> RegenerateAsync(
        GenerationRun run, Project project, GeneratedFileEntry file, int occurrence, int sourceCount,
        CancellationToken cancellationToken)
    {
        DatabaseModel database;

        try
        {
            database = await schemaReader.ReadAsync(
                protector.Unprotect(project.ProtectedConnectionString), cancellationToken);
        }
        catch (DomainException ex)
        {
            return Unavailable(file, $"The archive has been removed, and the file could not be generated again: {ex.Message}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Unavailable(file,
                "The archive has been removed, and the file could not be generated again because the project's database could not be read.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        var settings = project.Settings.Clone();
        settings.OutputStyle = run.OutputStyle;

        // A run-level file, such as the README, speaks for every table, so it needs them all. A
        // file whose schema was recorded needs only its own table; an older one, every table of
        // its name, as its schema is not known.
        var namesakes = file.TableName is null
            ? []
            : database.Tables
                .Where(t => string.Equals(t.Name, file.TableName, StringComparison.OrdinalIgnoreCase)
                            && (file.TableOwner is null || string.Equals(t.Owner, file.TableOwner, StringComparison.OrdinalIgnoreCase)))
                .ToList();
        var selection = file.TableName is null ? null : new TableSelection(namesakes.Select(TableSelection.KeyOf));

        var matches = generator.Generate(database, settings, selection).Files
            .Where(f => string.Equals(f.RelativePath, file.RelativePath, StringComparison.Ordinal)
                        && IsSameSource(f.Emitter, f.TableName, file.TableOwner is null ? null : f.TableOwner, file))
            .ToList();

        // Without a recorded schema, a file's place among its namesakes only means something when
        // the run made a file for each of them. A run that generated only some of the tables of
        // that name cannot say which one it was, so the file is not guessed at.
        if (file.TableOwner is null && namesakes.Count > 1 && matches.Count != sourceCount)
        {
            return Unavailable(file,
                "The archive has been removed, and this file cannot be generated again: tables of the same name "
                + "exist in more than one schema, and this run did not record which one it came from.");
        }

        if (matches.ElementAtOrDefault(occurrence) is not { } match)
        {
            return Unavailable(file,
                "The archive has been removed, and the current schema no longer produces this file.");
        }

        var truncated = match.Content.Length > MaxChars;
        return new GeneratedFileView(
            file,
            truncated ? match.Content[..MaxChars] : match.Content,
            truncated,
            GeneratedFileSource.Regenerated,
            "The archive has been removed, so this was generated just now from the current schema. "
            + "If the schema or the project's settings changed since the run, it can differ from what the run produced.");
    }

    /// <summary>True when a file came from the same emitter, table and schema as <paramref name="file"/>.</summary>
    private static bool IsSameSource(string emitter, string? tableName, string? tableOwner, GeneratedFileEntry file) =>
        string.Equals(emitter, file.Emitter, StringComparison.Ordinal)
        && string.Equals(tableName, file.TableName, StringComparison.Ordinal)
        && string.Equals(tableOwner, file.TableOwner, StringComparison.Ordinal);

    /// <summary>The file's text from the stored archive, or null when the archive is not there.</summary>
    private async Task<ArchiveText?> ReadFromArchiveAsync(
        GeneratedArtifact artifact, GeneratedFileEntry file, int occurrence, CancellationToken cancellationToken)
    {
        if (!artifact.IsAvailable)
        {
            return null;
        }

        await using var stream = await storage.OpenAsync(artifact.StoragePath, cancellationToken);

        if (stream is null)
        {
            // The row says available but the bytes are gone; correct the record, as a download would.
            await repository.MarkArtifactUnavailableAsync(artifact.Id, cancellationToken);
            return null;
        }

        return await archiveReader.ReadTextAsync(stream, file.RelativePath, occurrence, MaxChars, cancellationToken);
    }

    private static GeneratedFileView Unavailable(GeneratedFileEntry file, string note) =>
        new(file, null, false, GeneratedFileSource.Unavailable, note);
}

/// <summary>Where a shown file's text came from.</summary>
public enum GeneratedFileSource
{
    /// <summary>Read from the run's own archive: exactly what the run produced.</summary>
    Archive,

    /// <summary>Generated again from the current schema, because the archive is gone.</summary>
    Regenerated,

    /// <summary>Neither was possible; <see cref="GeneratedFileView.Note"/> says why.</summary>
    Unavailable
}

/// <summary>One generated file's text, for the run page's viewer.</summary>
/// <param name="File">The file as the run recorded it.</param>
/// <param name="Content">The text, or null when it could not be had.</param>
/// <param name="Truncated">The text stops at <see cref="GeneratedFileService.MaxChars"/>.</param>
/// <param name="Source">Where the text came from.</param>
/// <param name="Note">Anything the reader should know about the text, or null.</param>
public sealed record GeneratedFileView(
    GeneratedFileEntry File,
    string? Content,
    bool Truncated,
    GeneratedFileSource Source,
    string? Note);
