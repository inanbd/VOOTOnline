using System.IO.Compression;
using System.Text;
using Voot.CodeGen.Application.Abstractions;

namespace Voot.CodeGen.Infrastructure.Packaging;

/// <inheritdoc />
public sealed class ZipArchiveReader : IArchiveReader
{
    public async Task<ArchiveText?> ReadTextAsync(
        Stream archive, string path, int maxChars, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(archive);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxChars);

        // The same normalisation the builder wrote the entry under, so the names line up.
        var entryName = ZipArchiveBuilder.NormalizeEntryPath(path);

        using var zip = new ZipArchive(archive, ZipArchiveMode.Read, leaveOpen: true);
        var entry = zip.GetEntry(entryName);

        if (entry is null)
        {
            return null;
        }

        await using var stream = entry.Open();
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);

        // One character past the limit says whether there was more, without reading it all.
        var buffer = new char[maxChars + 1];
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
