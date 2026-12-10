using System.Text;
using System.Text.RegularExpressions;

namespace Voot.CodeGen.Application.Models;

/// <summary>A statement in a script that reaches outside the database the script runs against.</summary>
/// <param name="Line">1-based line the statement starts on.</param>
/// <param name="Text">That line, trimmed, for the message.</param>
public sealed record ScriptIssue(int Line, string Text);

/// <summary>A table named in a script, as written there.</summary>
/// <param name="Schema">The schema part of the name, or null when the name was not qualified.</param>
/// <param name="Name">The table's name, without brackets or quotes.</param>
/// <param name="IsDefinite">
/// True for a table a <c>CREATE</c>, <c>ALTER</c> or <c>DROP TABLE</c> names. False for the
/// target of <c>sp_rename</c>, which may be some other kind of object.
/// </param>
public sealed record TableReference(string? Schema, string Name, bool IsDefinite);

/// <summary>
/// Reads a script without running it. Finds statements that switch to, create, alter or drop a
/// database: a script uploaded for a project has to run against that project's database, but
/// scripts exported from SQL Server Management Studio usually start with
/// <c>USE [SourceDatabase]</c>, which would silently apply the rest of the script to a different
/// database on the same server. Also finds the tables a script changes.
/// </summary>
public static partial class SqlScriptInspector
{
    public static IReadOnlyList<ScriptIssue> FindDatabaseLevelStatements(string script)
    {
        if (string.IsNullOrEmpty(script))
        {
            return [];
        }

        var code = MaskNonCode(script);
        var lines = script.Split('\n');
        var issues = new List<ScriptIssue>();

        foreach (Match match in DatabaseStatement().Matches(code))
        {
            var line = 1 + code.AsSpan(0, match.Index).Count('\n');
            var text = lines[line - 1].Trim();

            issues.Add(new ScriptIssue(line, text.Length > 120 ? text[..120] + "…" : text));
        }

        return issues;
    }

    /// <summary>
    /// The tables a script creates, alters, drops or renames, in the order they appear. Used for
    /// changes applied before the tables a change touched were recorded, so it reads the text
    /// rather than the database: a table changed indirectly, by dynamic SQL or a procedure
    /// call, is not found. Temporary tables are left out.
    /// </summary>
    public static IReadOnlyList<TableReference> FindTableReferences(string script)
    {
        if (string.IsNullOrEmpty(script))
        {
            return [];
        }

        var code = MaskNonCode(script);
        var found = new List<TableReference>();

        foreach (Match match in TableStatement().Matches(code))
        {
            var position = match.Index + match.Length;
            var isDrop = match.Groups["verb"].Value.Equals("DROP", StringComparison.OrdinalIgnoreCase);

            if (isDrop && IfExists().Match(code, position) is { Success: true } guard)
            {
                position = guard.Index + guard.Length;
            }

            // DROP TABLE takes a comma-separated list; CREATE and ALTER name a single table.
            while (ReadMultipartName(script, ref position) is { Count: > 0 } parts)
            {
                if (!parts[^1].StartsWith('#'))
                {
                    found.Add(new TableReference(parts.Count >= 2 ? NullIfEmpty(parts[^2]) : null, parts[^1], true));
                }

                var next = SkipTrivia(script, position);

                if (!isDrop || next >= script.Length || script[next] != ',')
                {
                    break;
                }

                position = next + 1;
            }
        }

        // Where each sp_rename call's arguments start, so a call found both ways counts once.
        var renames = new HashSet<int>();

        foreach (Match match in RenameCall().Matches(code))
        {
            var position = match.Index + match.Length;

            if (renames.Add(position))
            {
                found.AddRange(ReadRename(script, position));
            }
        }

        // A bracketed name, as in EXEC [sys].[sp_rename], is masked out above; read the name
        // after each EXEC instead.
        foreach (Match match in ExecuteCall().Matches(code))
        {
            var position = match.Index + match.Length;
            var procedure = ReadMultipartName(script, ref position);

            if (procedure.Count > 0 &&
                procedure[^1].Equals("sp_rename", StringComparison.OrdinalIgnoreCase) &&
                (procedure.Count == 1 || procedure[^2].Length == 0 || procedure[^2].Equals("sys", StringComparison.OrdinalIgnoreCase)) &&
                renames.Add(position))
            {
                found.AddRange(ReadRename(script, position));
            }
        }

        foreach (Match match in AlterSchema().Matches(code))
        {
            found.AddRange(ReadTransfer(script, match.Index + match.Length));
        }

        return found;
    }

    /// <summary>
    /// The object an <c>ALTER SCHEMA target TRANSFER [OBJECT::]name</c> moves, under its old and
    /// its new name. Neither is certain to be a table, so neither is reported as gone.
    /// </summary>
    private static IEnumerable<TableReference> ReadTransfer(string script, int position)
    {
        var target = ReadMultipartName(script, ref position);

        if (target.Count != 1 || target[0].Length == 0)
        {
            yield break;
        }

        var i = SkipTrivia(script, position);

        if (!KeywordAt(script, i, "TRANSFER"))
        {
            yield break;
        }

        i = SkipTrivia(script, i + "TRANSFER".Length);

        // TYPE:: and XML SCHEMA COLLECTION:: move other kinds of object.
        if (KeywordAt(script, i, "TYPE") || KeywordAt(script, i, "XML"))
        {
            yield break;
        }

        if (KeywordAt(script, i, "OBJECT"))
        {
            var colons = SkipTrivia(script, i + "OBJECT".Length);

            if (colons + 1 < script.Length && script[colons] == ':' && script[colons + 1] == ':')
            {
                i = colons + 2;
            }
        }

        var moved = ReadMultipartName(script, ref i);

        if (moved.Count == 0 || moved[^1].Length == 0)
        {
            yield break;
        }

        yield return new TableReference(moved.Count >= 2 ? NullIfEmpty(moved[^2]) : null, moved[^1], false);
        yield return new TableReference(target[0], moved[^1], false);
    }

    private static bool KeywordAt(string script, int i, string keyword) =>
        i + keyword.Length <= script.Length &&
        string.Compare(script, i, keyword, 0, keyword.Length, StringComparison.OrdinalIgnoreCase) == 0 &&
        (i + keyword.Length == script.Length || !IsIdentifierPart(script[i + keyword.Length]));

    /// <summary>
    /// The tables an <c>sp_rename</c> call touches: the table owning a renamed column or index,
    /// or, for an object rename, the old and the new name.
    /// </summary>
    private static IEnumerable<TableReference> ReadRename(string script, int position)
    {
        var arguments = ReadStringArguments(script, position);

        var objectName = Argument(arguments, 0, "@objname");
        var newName = Argument(arguments, 1, "@newname");
        var objectType = Argument(arguments, 2, "@objtype")?.Trim().ToUpperInvariant();

        if (objectName is null)
        {
            yield break;
        }

        var parts = SplitQualifiedName(objectName);

        if (objectType is "COLUMN" or "INDEX" or "STATISTICS")
        {
            if (parts.Count >= 2)
            {
                yield return new TableReference(parts.Count >= 3 ? NullIfEmpty(parts[^3]) : null, parts[^2], false);
            }
        }
        else if (objectType is null or "OBJECT" && parts.Count >= 1)
        {
            var schema = parts.Count >= 2 ? NullIfEmpty(parts[^2]) : null;
            yield return new TableReference(schema, parts[^1], false);

            if (newName is not null && SplitQualifiedName(newName) is { Count: > 0 } renamed)
            {
                yield return new TableReference(schema, renamed[^1], false);
            }
        }
    }

    private static string? Argument(List<(string? Name, string? Value)> arguments, int position, string name)
    {
        var named = arguments.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));

        if (named.Name is not null)
        {
            return named.Value;
        }

        return position < arguments.Count && arguments[position].Name is null ? arguments[position].Value : null;
    }

    /// <summary>
    /// Reads up to three procedure arguments. A string literal's value is returned; an argument
    /// that is not a literal, such as a variable, is returned as null.
    /// </summary>
    private static List<(string? Name, string? Value)> ReadStringArguments(string script, int position)
    {
        var arguments = new List<(string?, string?)>();
        var i = position;

        while (arguments.Count < 3)
        {
            i = SkipTrivia(script, i);
            string? name = null;

            if (i < script.Length && script[i] == '@' && ParameterAssignment().Match(script, i) is { Success: true } assignment)
            {
                name = assignment.Groups["name"].Value;
                i = SkipTrivia(script, assignment.Index + assignment.Length);
            }

            if (i < script.Length && (script[i] is 'N' or 'n') && i + 1 < script.Length && script[i + 1] == '\'')
            {
                i++;
            }

            string? value = null;

            if (i < script.Length && script[i] == '\'')
            {
                value = ReadDelimited(script, ref i, '\'');
            }
            else
            {
                // Not a literal: skip to the next comma or the end of the statement.
                while (i < script.Length && script[i] is not (',' or ';' or '\n'))
                {
                    i++;
                }
            }

            arguments.Add((name, value));
            i = SkipTrivia(script, i);

            if (i >= script.Length || script[i] != ',')
            {
                break;
            }

            i++;
        }

        return arguments;
    }

    /// <summary>
    /// Reads a dotted name such as <c>dbo.Invoice</c>, <c>[dbo].[Invoice]</c> or
    /// <c>db..Invoice</c> starting at <paramref name="position"/>, and moves past it. An omitted
    /// part reads as an empty string; nothing readable gives an empty list.
    /// </summary>
    private static List<string> ReadMultipartName(string script, ref int position)
    {
        var parts = new List<string>();
        var i = SkipTrivia(script, position);

        while (i < script.Length)
        {
            string? part;

            if (script[i] is '[')
            {
                part = ReadDelimited(script, ref i, ']');
            }
            else if (script[i] is '"')
            {
                part = ReadDelimited(script, ref i, '"');
            }
            else if (IsIdentifierStart(script[i]))
            {
                var start = i;

                while (i < script.Length && IsIdentifierPart(script[i]))
                {
                    i++;
                }

                part = script[start..i];
            }
            else if (script[i] == '.' && parts.Count > 0)
            {
                // An omitted part, as in db..Invoice: the dot after it is read below.
                part = string.Empty;
            }
            else
            {
                break;
            }

            if (part is null)
            {
                break;
            }

            parts.Add(part);

            var next = SkipTrivia(script, i);

            if (next < script.Length && script[next] == '.')
            {
                i = SkipTrivia(script, next + 1);
                continue;
            }

            break;
        }

        position = i;
        return parts;
    }

    /// <summary>Splits a name held in a string, such as <c>'[dbo].[Invoice].[Total]'</c>, into its parts.</summary>
    private static List<string> SplitQualifiedName(string value)
    {
        var position = 0;
        return ReadMultipartName(value, ref position);
    }

    /// <summary>
    /// Reads a bracketed, quoted or string-literal token starting at its opening character, where
    /// a doubled closing character is an escape. Returns null when it is never closed.
    /// </summary>
    private static string? ReadDelimited(string script, ref int i, char close)
    {
        var builder = new StringBuilder();
        i++;

        while (i < script.Length)
        {
            if (script[i] == close)
            {
                if (i + 1 < script.Length && script[i + 1] == close)
                {
                    builder.Append(close);
                    i += 2;
                    continue;
                }

                i++;
                return builder.ToString();
            }

            builder.Append(script[i]);
            i++;
        }

        return null;
    }

    /// <summary>Moves past whitespace and comments.</summary>
    private static int SkipTrivia(string script, int i)
    {
        while (i < script.Length)
        {
            if (char.IsWhiteSpace(script[i]))
            {
                i++;
            }
            else if (script[i] == '-' && i + 1 < script.Length && script[i + 1] == '-')
            {
                while (i < script.Length && script[i] != '\n')
                {
                    i++;
                }
            }
            else if (script[i] == '/' && i + 1 < script.Length && script[i + 1] == '*')
            {
                var depth = 0;

                while (i < script.Length)
                {
                    if (script[i] == '/' && i + 1 < script.Length && script[i + 1] == '*')
                    {
                        depth++;
                        i += 2;
                    }
                    else if (script[i] == '*' && i + 1 < script.Length && script[i + 1] == '/')
                    {
                        i += 2;

                        if (--depth == 0)
                        {
                            break;
                        }
                    }
                    else
                    {
                        i++;
                    }
                }
            }
            else
            {
                break;
            }
        }

        return i;
    }

    private static bool IsIdentifierStart(char c) => char.IsLetter(c) || c is '_' or '#' or '@';

    private static bool IsIdentifierPart(char c) => char.IsLetterOrDigit(c) || c is '_' or '#' or '@' or '$';

    private static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;

    /// <summary>
    /// Blanks out comments, string literals and delimited identifiers, keeping line breaks, so
    /// only real keywords are left to match: <c>'USE x'</c>, <c>-- USE x</c> and <c>[USE]</c> are ignored.
    /// </summary>
    internal static string MaskNonCode(string script)
    {
        var output = new StringBuilder(script.Length);
        var i = 0;

        while (i < script.Length)
        {
            var c = script[i];
            var next = i + 1 < script.Length ? script[i + 1] : '\0';

            if (c == '-' && next == '-')
            {
                while (i < script.Length && script[i] != '\n')
                {
                    output.Append(' ');
                    i++;
                }
            }
            else if (c == '/' && next == '*')
            {
                // Block comments nest in T-SQL.
                var depth = 0;

                while (i < script.Length)
                {
                    if (script[i] == '/' && i + 1 < script.Length && script[i + 1] == '*')
                    {
                        depth++;
                        output.Append("  ");
                        i += 2;
                    }
                    else if (script[i] == '*' && i + 1 < script.Length && script[i + 1] == '/')
                    {
                        depth--;
                        output.Append("  ");
                        i += 2;

                        if (depth == 0)
                        {
                            break;
                        }
                    }
                    else
                    {
                        output.Append(script[i] == '\n' ? '\n' : ' ');
                        i++;
                    }
                }
            }
            else if (c is '\'' or '[' or '"')
            {
                var close = c == '[' ? ']' : c;
                output.Append(' ');
                i++;

                while (i < script.Length)
                {
                    if (script[i] == close)
                    {
                        // A doubled closing character is an escape, not the end.
                        if (i + 1 < script.Length && script[i + 1] == close)
                        {
                            output.Append("  ");
                            i += 2;
                            continue;
                        }

                        output.Append(' ');
                        i++;
                        break;
                    }

                    output.Append(script[i] == '\n' ? '\n' : ' ');
                    i++;
                }
            }
            else
            {
                output.Append(c);
                i++;
            }
        }

        return output.ToString();
    }

    // USE, or CREATE/ALTER/DROP DATABASE — but not the database-scoped statements that share
    // the keyword (DATABASE SCOPED CONFIGURATION/CREDENTIAL, DATABASE AUDIT SPECIFICATION,
    // DATABASE ENCRYPTION KEY) or ALTER DATABASE CURRENT, which all stay in the current database.
    [GeneratedRegex(
        @"(?<![\w@#$])(?:USE|(?:CREATE|ALTER|DROP)\s+DATABASE(?!\s+(?:SCOPED|AUDIT|ENCRYPTION|CURRENT)(?![\w@#$])))(?![\w@#$])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DatabaseStatement();

    // Matched against masked code, so a keyword inside a string, comment or bracketed name is
    // not a statement. CREATE TYPE ... AS TABLE and DECLARE @t TABLE do not match.
    [GeneratedRegex(
        @"(?<![\w@#$])(?<verb>CREATE|ALTER|DROP)\s+TABLE(?![\w@#$])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TableStatement();

    [GeneratedRegex(@"\G\s*IF\s+EXISTS(?![\w@#$])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex IfExists();

    [GeneratedRegex(@"(?<![\w@#$])sp_rename(?![\w@#$])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RenameCall();

    [GeneratedRegex(@"\G(?<name>@[\w@#$]+)\s*=", RegexOptions.CultureInvariant)]
    private static partial Regex ParameterAssignment();

    [GeneratedRegex(@"(?<![\w@#$])EXEC(?:UTE)?(?![\w@#$])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExecuteCall();

    [GeneratedRegex(@"(?<![\w@#$])ALTER\s+SCHEMA(?![\w@#$])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AlterSchema();
}
