using Voot.CodeGen.Application.Models;
using Voot.CodeGen.Application.Services;
using Voot.CodeGen.Infrastructure.Packaging;

namespace Voot.CodeGen.Application.Tests;

public class ArchiveAndNamingTests
{
    [Theory]
    [InlineData("HS/Entities/Bases/UserBase.cs", "HS/Entities/Bases/UserBase.cs")]
    [InlineData("HS\\Entities\\User.cs", "HS/Entities/User.cs")]
    [InlineData("/HS/Entities/User.cs", "HS/Entities/User.cs")]
    [InlineData("HS//Entities///User.cs", "HS/Entities/User.cs")]
    public void Normalizes_archive_entry_paths(string input, string expected) =>
        Assert.Equal(expected, ZipArchiveBuilder.NormalizeEntryPath(input));

    [Theory]
    [InlineData("../../etc/passwd")]
    [InlineData("HS/../../escape.cs")]
    [InlineData("C:/Windows/system32/x.cs")]
    [InlineData("./x/../../y.cs")]
    public void Rejects_archive_paths_that_would_escape_the_root(string input) =>
        Assert.Throws<InvalidOperationException>(() => ZipArchiveBuilder.NormalizeEntryPath(input));

    [Fact]
    public void Rejects_an_empty_archive_path() =>
        Assert.Throws<InvalidOperationException>(() => ZipArchiveBuilder.NormalizeEntryPath("/"));

    [Theory]
    [InlineData("My Project", "My-Project")]
    [InlineData("a/b\\c", "a-b-c")]
    [InlineData("Ünïcode!", "Ünïcode")]   // Unicode letters are kept; only separators and punctuation go
    [InlineData("", "project")]
    [InlineData("///", "project")]
    public void Builds_a_download_name_with_no_path_separators(string projectName, string expectedStem)
    {
        var name = GenerationPipeline.BuildFileName(projectName, new DateTimeOffset(2026, 9, 21, 14, 15, 30, TimeSpan.Zero));

        Assert.StartsWith(expectedStem, name, StringComparison.Ordinal);
        Assert.EndsWith("-20260921-141530.zip", name, StringComparison.Ordinal);
        Assert.DoesNotContain('/', name);
        Assert.DoesNotContain('\\', name);
    }

    [Fact]
    public void Truncates_a_very_long_project_name()
    {
        var name = GenerationPipeline.BuildFileName(new string('x', 200), DateTimeOffset.UtcNow);

        Assert.True(name.Length < 100, $"name was {name.Length} characters");
    }
}

public class ArchiveReaderTests
{
    private static async Task<MemoryStream> ZipAsync(params ArchiveEntry[] entries)
    {
        var stream = new MemoryStream();
        await new ZipArchiveBuilder().BuildAsync(entries, stream);
        stream.Position = 0;
        return stream;
    }

    [Fact]
    public async Task Reads_back_exactly_what_was_written()
    {
        const string text = "namespace HS;\n// Ünïcode and 日本語 survive\npublic class User { }\n";
        await using var zip = await ZipAsync(
            new ArchiveEntry("HS/Entities/User.cs", text),
            new ArchiveEntry("README.txt", "read me"));

        var file = await new ZipArchiveReader().ReadTextAsync(zip, "HS/Entities/User.cs", 0, 10_000);

        Assert.NotNull(file);
        Assert.Equal(text, file.Content);
        Assert.False(file.Truncated);
    }

    [Fact]
    public async Task Finds_a_file_by_the_path_the_generator_gave_it()
    {
        // The generator's path is normalised on the way in; reading normalises it the same way.
        await using var zip = await ZipAsync(new ArchiveEntry("HS\\Entities\\User.cs", "x"));

        var file = await new ZipArchiveReader().ReadTextAsync(zip, "HS\\Entities\\User.cs", 0, 100);

        Assert.Equal("x", file?.Content);
    }

    [Fact]
    public async Task Answers_null_for_a_file_the_archive_does_not_have()
    {
        await using var zip = await ZipAsync(new ArchiveEntry("README.txt", "read me"));

        Assert.Null(await new ZipArchiveReader().ReadTextAsync(zip, "HS/Missing.cs", 0, 100));
    }

    [Fact]
    public async Task Cuts_a_long_file_short_and_says_so()
    {
        await using var zip = await ZipAsync(new ArchiveEntry("big.txt", new string('a', 50)));

        var file = await new ZipArchiveReader().ReadTextAsync(zip, "big.txt", 0, 20);

        Assert.NotNull(file);
        Assert.Equal(new string('a', 20), file.Content);
        Assert.True(file.Truncated);
    }

    [Fact]
    public async Task A_file_exactly_at_the_limit_is_whole()
    {
        await using var zip = await ZipAsync(new ArchiveEntry("exact.txt", new string('b', 20)));

        var file = await new ZipArchiveReader().ReadTextAsync(zip, "exact.txt", 0, 20);

        Assert.False(file!.Truncated);
        Assert.Equal(20, file.Content.Length);
    }

    [Fact]
    public async Task Tells_apart_files_that_share_a_path_by_the_order_they_were_written()
    {
        // dbo.Orders and archive.Orders both give Orders_Procedures.sql.
        await using var zip = await ZipAsync(
            new ArchiveEntry("HS/StoreProcedures/Orders_Procedures.sql", "-- dbo"),
            new ArchiveEntry("README.txt", "read me"),
            new ArchiveEntry("HS/StoreProcedures/Orders_Procedures.sql", "-- archive"));

        var reader = new ZipArchiveReader();

        Assert.Equal("-- dbo", (await reader.ReadTextAsync(zip, "HS/StoreProcedures/Orders_Procedures.sql", 0, 100))?.Content);
        Assert.Equal("-- archive", (await reader.ReadTextAsync(zip, "HS/StoreProcedures/Orders_Procedures.sql", 1, 100))?.Content);
        Assert.Null(await reader.ReadTextAsync(zip, "HS/StoreProcedures/Orders_Procedures.sql", 2, 100));
    }

    [Fact]
    public async Task An_empty_file_reads_as_empty_text()
    {
        await using var zip = await ZipAsync(new ArchiveEntry("empty.txt", ""));

        var file = await new ZipArchiveReader().ReadTextAsync(zip, "empty.txt", 0, 100);

        Assert.Equal("", file?.Content);
        Assert.False(file!.Truncated);
    }

    [Fact]
    public async Task Refuses_a_path_that_would_escape_the_archive()
    {
        await using var zip = await ZipAsync(new ArchiveEntry("README.txt", "read me"));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => new ZipArchiveReader().ReadTextAsync(zip, "../README.txt", 0, 100));
    }

    [Fact]
    public async Task Leaves_the_callers_stream_open()
    {
        var zip = await ZipAsync(new ArchiveEntry("README.txt", "read me"));

        await new ZipArchiveReader().ReadTextAsync(zip, "README.txt", 0, 100);

        Assert.True(zip.CanRead);
        await zip.DisposeAsync();
    }
}
