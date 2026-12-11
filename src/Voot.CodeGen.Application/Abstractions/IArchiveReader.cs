namespace Voot.CodeGen.Application.Abstractions;

/// <summary>Reads files back out of an archive that <see cref="IArchiveBuilder"/> wrote.</summary>
public interface IArchiveReader
{
    /// <summary>
    /// Reads one file as UTF-8 text, at most <paramref name="maxChars"/> characters of it.
    /// Null when the archive has no such file.
    /// </summary>
    /// <param name="archive">The archive. Left open: the caller owns it.</param>
    /// <param name="path">The file's path as the generator gave it; normalised as the archive was.</param>
    Task<ArchiveText?> ReadTextAsync(
        Stream archive, string path, int maxChars, CancellationToken cancellationToken = default);
}

/// <summary>A file's text, cut short at the limit when <paramref name="Truncated"/>.</summary>
public sealed record ArchiveText(string Content, bool Truncated);
