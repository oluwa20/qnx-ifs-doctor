using System.Text;
using System.Text.RegularExpressions;

namespace IfsDoctor.Buildfile;

/// <summary>
/// Parses QNX mkifs buildfiles (QNX SDP 8.0 syntax) into a <see cref="BuildfileModel"/>.
/// It follows the documented rules: [attributes] on their own line are sticky,
/// attributes on a file's line apply to that file only, inline files are enclosed in { },
/// the bootstrap section carries [virtual=cpu,...] and the boot script carries [+script].
/// </summary>
public sealed partial class BuildfileParser
{
    /// <summary>Commands that mkifs implements itself in the boot script.</summary>
    public static readonly IReadOnlySet<string> InternalCommands =
        new HashSet<string>(StringComparer.Ordinal) { "display_msg", "procmgr_symlink", "reopen", "waitfor" };

    private readonly IReadOnlyDictionary<string, string> _vars;

    /// <param name="variables">Values for ${NAME} expansion (QNX_TARGET, PROCESSOR, ...).</param>
    public BuildfileParser(IReadOnlyDictionary<string, string>? variables = null)
    {
        _vars = variables ?? new Dictionary<string, string>();
    }

    public BuildfileModel ParseFile(string path) =>
        Parse(File.ReadAllText(path), Path.GetFullPath(path));

    public BuildfileModel Parse(string text, string? sourcePath = null)
    {
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var model = new BuildfileModel { SourcePath = sourcePath, Lines = lines };
        bool bootable = lines.Any(l => VirtualRegex().IsMatch(StripComment(l)));
        var sticky = new AttributeSet();

        for (int i = 0; i < lines.Length; i++)
        {
            int lineNo = i + 1;
            var line = StripComment(lines[i]).Trim();
            if (line.Length == 0) continue;

            var (lineAttrs, rest, attrError) = ReadAttributes(line);
            if (attrError != null)
            {
                model.ParseWarnings.Add(new ParseMessage { Line = lineNo, Message = attrError });
                continue;
            }
            rest = rest.Trim();
            foreach (var kv in lineAttrs.Values.ToList())
                lineAttrs.SetValue(kv.Key, Expand(kv.Value, lineNo, model));

            if (rest.Length == 0)
            {
                // Attributes on their own line apply to every file after them.
                sticky = sticky.Merge(lineAttrs);
                continue;
            }

            var effective = sticky.Merge(lineAttrs);
            var (name, after) = ReadFilename(rest);
            name = Expand(name, lineNo, model);
            after = after.TrimStart();

            string? hostSpec = null;
            bool inline = false;
            if (after.StartsWith('='))
            {
                var value = after[1..].Trim();
                if (value.StartsWith('{'))
                {
                    inline = true;
                    var tail = value[1..].Trim();
                    if (tail.Length > 0)
                        model.ParseWarnings.Add(new ParseMessage { Line = lineNo, Message = "Inline file contents must start on the line after '{'." });
                }
                else
                {
                    hostSpec = Expand(Unquote(value), lineNo, model);
                }
            }
            else if (after.Length > 0)
            {
                model.ParseWarnings.Add(new ParseMessage { Line = lineNo, Message = $"Unexpected text after file name: '{after}'." });
            }

            if (inline)
            {
                int start = i + 1;
                int end = FindInlineEnd(lines, start);
                if (end < 0)
                {
                    model.ParseWarnings.Add(new ParseMessage { Line = lineNo, Message = $"Inline file '{name}' is never closed with '}}'." });
                    end = lines.Length;
                }
                var contentLines = lines[start..end];
                var content = string.Join('\n', contentLines.Select(Unescape));

                var virt = effective.Get("virtual");
                if (virt != null)
                {
                    model.Processor = virt.Split(',')[0].Trim();
                    model.VirtualLine = lineNo;
                    ParseBootstrap(contentLines, start + 1, model, sticky, bootable);
                }
                else if (effective.Flag("script") == true)
                {
                    ParseScript(contentLines, start + 1, model);
                }
                else
                {
                    model.Entries.Add(new BuildEntry
                    {
                        Line = lineNo,
                        TargetPath = TargetPathFor(name, effective, bootable),
                        Type = EntryType.File,
                        Attributes = effective,
                        IsInline = true,
                        InlineContent = content,
                    });
                }
                i = end; // skip past the closing brace
                continue;
            }

            var type = ParseType(effective.Get("type"));
            if (type == EntryType.Link)
            {
                if (hostSpec == null)
                {
                    model.ParseWarnings.Add(new ParseMessage { Line = lineNo, Message = $"Link '{name}' has no target (expected name=target)." });
                    continue;
                }
                model.Entries.Add(new BuildEntry
                {
                    Line = lineNo,
                    TargetPath = TargetPathFor(name, effective, bootable),
                    LinkTarget = hostSpec,
                    Type = EntryType.Link,
                    Attributes = effective,
                });
                continue;
            }

            model.Entries.Add(new BuildEntry
            {
                Line = lineNo,
                TargetPath = TargetPathFor(name, effective, bootable),
                HostSpec = type == EntryType.Dir ? null : (hostSpec ?? name),
                Type = type,
                Attributes = effective,
            });
        }

        return model;
    }

    private void ParseBootstrap(string[] content, int firstLineNo, BuildfileModel model, AttributeSet sticky, bool bootable)
    {
        for (int k = 0; k < content.Length; k++)
        {
            int lineNo = firstLineNo + k;
            var line = StripComment(content[k]).Trim();
            if (line.Length == 0) continue;
            var (_, rest, _) = ReadAttributes(line);
            var tokens = Tokenize(Expand(rest, lineNo, model));
            int p = 0;
            while (p < tokens.Count && IsAssignment(tokens[p]))
            {
                var eq = tokens[p].IndexOf('=');
                model.BootEnvironment[tokens[p][..eq]] = tokens[p][(eq + 1)..];
                p++;
            }
            if (p >= tokens.Count) continue;

            var program = tokens[p];
            model.BootstrapCommands.Add(new ScriptCommand
            {
                Line = lineNo,
                Program = program,
                Args = tokens.Skip(p + 1).ToList(),
                Raw = content[k].Trim(),
            });
            // mkifs pulls the startup program and procnto from the host, like any other file.
            model.Entries.Add(new BuildEntry
            {
                Line = lineNo,
                TargetPath = TargetPathFor(Path.GetFileName(program), sticky, bootable),
                HostSpec = program,
                Type = EntryType.File,
                Attributes = sticky,
                Implicit = true,
            });
        }
    }

    private void ParseScript(string[] content, int firstLineNo, BuildfileModel model)
    {
        for (int k = 0; k < content.Length; k++)
        {
            int lineNo = firstLineNo + k;
            var line = StripComment(content[k]).Trim();
            if (line.Length == 0) continue;
            var (_, rest, _) = ReadAttributes(line); // modifiers such as [pri=10o] or [+session]
            rest = rest.Trim();
            if (rest.Length == 0) continue;

            var tokens = Tokenize(Expand(rest, lineNo, model));
            int p = 0;
            while (p < tokens.Count && IsAssignment(tokens[p])) p++;
            if (p >= tokens.Count) continue;

            bool background = false;
            var args = tokens.Skip(p + 1).ToList();
            if (args.Count > 0 && args[^1] == "&") { background = true; args.RemoveAt(args.Count - 1); }
            else if (args.Count > 0 && args[^1].EndsWith('&')) { background = true; args[^1] = args[^1][..^1]; }

            var program = tokens[p];
            if (program.EndsWith('&') && program.Length > 1) { background = true; program = program[..^1]; }

            model.ScriptCommands.Add(new ScriptCommand
            {
                Line = lineNo,
                Program = program,
                Args = args,
                Background = background,
                IsInternal = InternalCommands.Contains(program),
                Raw = content[k].Trim(),
            });
        }
    }

    /// <summary>Works out where a file lands in the image, the way mkifs does with prefix and mount.</summary>
    public static string TargetPathFor(string name, AttributeSet attrs, bool bootable)
    {
        if (name.StartsWith('/')) return NormalizeTarget(name);
        var prefix = attrs.Get("prefix") ?? (bootable ? "proc/boot" : "");
        var mount = attrs.Get("mount") ?? "/";
        return NormalizeTarget($"/{mount}/{prefix}/{name}");
    }

    public static string NormalizeTarget(string path)
    {
        var parts = new List<string>();
        foreach (var seg in path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (seg == ".") continue;
            if (seg == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); continue; }
            parts.Add(seg);
        }
        return "/" + string.Join('/', parts);
    }

    private static EntryType ParseType(string? t) => t switch
    {
        null or "file" => EntryType.File,
        "link" => EntryType.Link,
        "dir" => EntryType.Dir,
        "fifo" => EntryType.Fifo,
        _ => EntryType.File,
    };

    private static int FindInlineEnd(string[] lines, int start)
    {
        for (int j = start; j < lines.Length; j++)
        {
            var t = lines[j].Trim();
            if (t == "}") return j;
            // A closing brace at the end of a content line, not escaped.
            if (t.EndsWith('}') && !t.EndsWith("\\}") && t.StartsWith('}')) return j;
        }
        return -1;
    }

    private static string Unescape(string s) =>
        s.Replace("\\{", "{").Replace("\\}", "}").Replace("\\\\", "\\");

    private static bool IsAssignment(string token)
    {
        var eq = token.IndexOf('=');
        return eq > 0 && AssignmentRegex().IsMatch(token[..eq]);
    }

    /// <summary>Removes a '#' comment that starts the line or follows whitespace, outside double quotes.</summary>
    public static string StripComment(string line)
    {
        bool inQuote = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '\\') { i++; continue; }
            if (c == '"') inQuote = !inQuote;
            else if (c == '#' && !inQuote && (i == 0 || char.IsWhiteSpace(line[i - 1])))
                return line[..i];
        }
        return line;
    }

    /// <summary>Reads a leading [ ... ] group. Returns the attributes, the rest of the line, and an error if malformed.</summary>
    public static (AttributeSet attrs, string rest, string? error) ReadAttributes(string line)
    {
        var attrs = new AttributeSet();
        var s = line.TrimStart();
        if (!s.StartsWith('[')) return (attrs, s, null);

        int depthEnd = -1;
        bool inQuote = false;
        for (int i = 1; i < s.Length; i++)
        {
            if (s[i] == '"') inQuote = !inQuote;
            else if (s[i] == ']' && !inQuote) { depthEnd = i; break; }
        }
        if (depthEnd < 0) return (attrs, s, "Attribute list is missing its closing ']'.");

        var inner = s[1..depthEnd];
        foreach (var tok in Tokenize(inner))
        {
            if (tok.StartsWith('+')) attrs.SetFlag(tok[1..], true);
            else if (tok.StartsWith('-')) attrs.SetFlag(tok[1..], false);
            else
            {
                var eq = tok.IndexOf('=');
                if (eq > 0) attrs.SetValue(tok[..eq], Unquote(tok[(eq + 1)..]));
                else attrs.SetFlag(tok, true);
            }
        }
        var rest = s[(depthEnd + 1)..];
        if (rest.TrimStart().StartsWith('['))
            return (attrs, rest, "Only one [ ] attribute group is allowed per line; combine them inside one pair of brackets.");
        return (attrs, rest, null);
    }

    private static (string name, string after) ReadFilename(string s)
    {
        if (s.StartsWith('"'))
        {
            var sb = new StringBuilder();
            int i = 1;
            for (; i < s.Length; i++)
            {
                if (s[i] == '\\' && i + 1 < s.Length) { sb.Append(s[++i]); continue; }
                if (s[i] == '"') { i++; break; }
                sb.Append(s[i]);
            }
            return (sb.ToString(), s[i..]);
        }
        int j = 0;
        while (j < s.Length && !char.IsWhiteSpace(s[j]) && s[j] != '=') j++;
        return (s[..j], s[j..]);
    }

    private static string Unquote(string s)
    {
        s = s.Trim();
        if (s.Length >= 2 && s[0] == '"' && s[^1] == '"')
            return s[1..^1].Replace("\\\"", "\"");
        return s;
    }

    public static List<string> Tokenize(string s)
    {
        var tokens = new List<string>();
        var sb = new StringBuilder();
        bool inQuote = false, any = false;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '\\' && i + 1 < s.Length) { sb.Append(s[++i]); any = true; continue; }
            if (c == '"') { inQuote = !inQuote; any = true; continue; }
            if (char.IsWhiteSpace(c) && !inQuote)
            {
                if (any) { tokens.Add(sb.ToString()); sb.Clear(); any = false; }
                continue;
            }
            sb.Append(c); any = true;
        }
        if (any) tokens.Add(sb.ToString());
        return tokens;
    }

    private string Expand(string s, int lineNo, BuildfileModel model) =>
        VarRegex().Replace(s, m =>
        {
            var name = m.Groups[1].Value;
            if (_vars.TryGetValue(name, out var v)) return v;
            var env = Environment.GetEnvironmentVariable(name);
            if (env != null) return env;
            if (!model.ParseWarnings.Any(w => w.Line == lineNo && w.Message.Contains(name)))
                model.ParseWarnings.Add(new ParseMessage { Line = lineNo, Message = $"${{{name}}} is not set, so this path can't be resolved." });
            return m.Value;
        });

    [GeneratedRegex(@"\$\{([A-Za-z_][A-Za-z0-9_]*)\}")]
    private static partial Regex VarRegex();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex AssignmentRegex();

    [GeneratedRegex(@"\[[^\]]*\bvirtual=")]
    private static partial Regex VirtualRegex();
}
