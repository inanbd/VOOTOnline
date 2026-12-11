using System.IO.Compression;
using System.Text;
using Voot.CodeGen.Application.Abstractions;

namespace Voot.CodeGen.Infrastructure.Packaging;

/// <inheritdoc />
public sealed class ZipArchiveReader : IArchiveReader
{
    public async Task<ArchiveText?> ReadTextAsync(
        Stream archive, string path, int occurrence, int maxChars, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(archive);
        ArgumentOutOfRangeException.ThrowIfNegative(occurrence);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxChars);

        // The same normalisation the builder wrote the entry under, so the names line up.
        var entryName = ZipArchiveBuilder.NormalizeEntryPath(path);

        using var zip = new ZipArchive(archive, ZipArchiveMode.Read, leaveOpen: true);

        // Entries come back in the order they were written. GetEntry would give only the first
        // of several with one name.
        var entry = zip.Entries
            .Where(e => string.Equals(e.FullName, entryName, StringComparison.Ordinal))
            .ElementAtOrDefault(occurrence);

        if (entry is null)
        {
            return null;
        }

        await using var stream = entry.Open();
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);

        // UTF-8 never decodes to more characters than it has bytes, so the entry's size bounds
        // the buffer. One character past the limit says whether there was more, without
        // reading it all.
        var buffer = new char[(int)Math.Min(entry.Length, maxChars) + 1];
        var read = 0;

        while (read < buffer.Length)
        {
            var count = await reader.ReadAsync(buffer.AsMemory(read), cancellationToken);

            if (count == 0)
            {
                break;
            }

            read += count;
        }

        var truncated = read > maxChars;
        return new ArchiveText(new string(buffer, 0, Math.Min(read, maxChars)), truncated);
    }
}
