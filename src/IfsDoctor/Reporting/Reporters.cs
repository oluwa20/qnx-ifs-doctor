using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using IfsDoctor.Analysis;

namespace IfsDoctor.Reporting;

public static class ConsoleReporter
{
    public static void Write(AnalysisResult r, TextWriter w, bool color)
    {
        string C(string code, string s) => color ? $"\u001b[{code}m{s}\u001b[0m" : s;
        var file = r.Model.SourcePath != null ? Path.GetFileName(r.Model.SourcePath) : "<buildfile>";

        w.WriteLine(C("1", $"IFS Doctor  {file}") + C("2", $"  ·  CPU {r.Processor ?? "unknown"}  ·  {r.Files.Count} files, {Analyzer.FormatSize(r.TotalBytes)} before compression"));
        w.WriteLine();

        if (r.Findings.Count == 0)
        {
            w.WriteLine(C("32", "✔ No problems found. mkifs should build this image and every boot program can load."));
            return;
        }

        foreach (var f in r.Findings)
        {
            var (tag, code) = f.Severity switch
            {
                Severity.Error => ("error  ", "31"),
                Severity.Warning => ("warning", "33"),
                _ => ("info   ", "36"),
            };
            w.WriteLine($"{C(code, tag)} {C("2", f.RuleId)}  {file}:{f.Line}  {f.Message}");
            if (f.Line > 0 && f.Line <= r.Model.Lines.Length)
                w.WriteLine(C("2", $"        {f.Line,4} | {r.Model.Lines[f.Line - 1].TrimEnd()}"));
            if (f.Fix != null) w.WriteLine(C("32", $"        fix: {f.Fix}"));
            w.WriteLine();
        }

        var infos = r.Findings.Count(f => f.Severity == Severity.Info);
        var summary = $"{r.Errors} error(s), {r.Warnings} warning(s), {infos} note(s).";
        w.WriteLine(r.Errors > 0 ? C("31;1", summary + " This image will not build or will not boot cleanly.") : C("33", summary));
        w.WriteLine(C("2", "Run 'qnx-ifs-doctor explain <RULE>' for details on any rule."));
    }
}

public static class JsonReporter
{
    public static string Render(AnalysisResult r)
    {
        var o = new JsonObject
        {
            ["tool"] = "qnx-ifs-doctor",
            ["buildfile"] = r.Model.SourcePath,
            ["cpu"] = r.Processor,
            ["errors"] = r.Errors,
            ["warnings"] = r.Warnings,
            ["imageBytes"] = r.TotalBytes,
            ["findings"] = new JsonArray(r.Findings.Select(f => (JsonNode)new JsonObject
            {
                ["rule"] = f.RuleId,
                ["severity"] = f.Severity.ToString().ToLowerInvariant(),
                ["line"] = f.Line,
                ["message"] = f.Message,
                ["fix"] = f.Fix,
                ["subject"] = f.Subject,
            }).ToArray()),
            ["files"] = new JsonArray(r.Files.OrderBy(f => f.TargetPath).Select(f => (JsonNode)new JsonObject
            {
                ["target"] = f.TargetPath,
                ["host"] = f.HostPath,
                ["bytes"] = f.Size,
                ["elf"] = f.Elf.Kind == Elf.ElfKind.NotElf ? null : new JsonObject
                {
                    ["kind"] = f.Elf.Kind.ToString(),
                    ["machine"] = f.Elf.MachineName,
                    ["interpreter"] = f.Elf.Interpreter,
                    ["soname"] = f.Elf.SoName,
                    ["needed"] = new JsonArray(f.Elf.Needed.Select(n => (JsonNode)JsonValue.Create(n)!).ToArray()),
                },
            }).ToArray()),
        };
        return o.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }
}

/// <summary>SARIF 2.1.0 output, so findings show up as annotations in GitHub code scanning and IDEs.</summary>
public static class SarifReporter
{
    public static string Render(AnalysisResult r, string? repoRelativePath = null)
    {
        var uri = (repoRelativePath ?? (r.Model.SourcePath != null ? Path.GetFileName(r.Model.SourcePath) : "buildfile")).Replace('\\', '/');
        var rules = new JsonArray(Rules.All.Select(rule => (JsonNode)new JsonObject
        {
            ["id"] = rule.Id,
            ["name"] = rule.Title.Replace(" ", ""),
            ["shortDescription"] = new JsonObject { ["text"] = rule.Title },
            ["fullDescription"] = new JsonObject { ["text"] = rule.Why },
            ["defaultConfiguration"] = new JsonObject { ["level"] = Level(rule.DefaultSeverity) },
        }).ToArray());

        var results = new JsonArray(r.Findings.Select(f => (JsonNode)new JsonObject
        {
            ["ruleId"] = f.RuleId,
            ["level"] = Level(f.Severity),
            ["message"] = new JsonObject { ["text"] = f.Fix == null ? f.Message : $"{f.Message} Fix: {f.Fix}" },
            ["locations"] = new JsonArray(new JsonObject
            {
                ["physicalLocation"] = new JsonObject
                {
                    ["artifactLocation"] = new JsonObject { ["uri"] = uri },
                    ["region"] = new JsonObject { ["startLine"] = Math.Max(1, f.Line) },
                },
            }),
        }).ToArray());

        var sarif = new JsonObject
        {
            ["$schema"] = "https://json.schemastore.org/sarif-2.1.0.json",
            ["version"] = "2.1.0",
            ["runs"] = new JsonArray(new JsonObject
            {
                ["tool"] = new JsonObject
                {
                    ["driver"] = new JsonObject
                    {
                        ["name"] = "qnx-ifs-doctor",
                        ["informationUri"] = "https://github.com/oluwa20/qnx-ifs-doctor",
                        ["version"] = "0.1.0",
                        ["rules"] = rules,
                    },
                },
                ["results"] = results,
            }),
        };
        return sarif.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    private static string Level(Severity s) => s switch
    {
        Severity.Error => "error",
        Severity.Warning => "warning",
        _ => "note",
    };
}

public static class MarkdownReporter
{
    public static string Render(AnalysisResult r)
    {
        var sb = new StringBuilder();
        var file = r.Model.SourcePath != null ? Path.GetFileName(r.Model.SourcePath) : "buildfile";
        sb.AppendLine($"# IFS Doctor report: `{file}`");
        sb.AppendLine();
        sb.AppendLine($"CPU **{r.Processor ?? "unknown"}**, {r.Files.Count} files, {Analyzer.FormatSize(r.TotalBytes)} before compression. " +
                      $"**{r.Errors}** errors, **{r.Warnings}** warnings.");
        sb.AppendLine();
        if (r.Findings.Count > 0)
        {
            sb.AppendLine("| Severity | Rule | Line | Problem | Fix |");
            sb.AppendLine("|---|---|---|---|---|");
            foreach (var f in r.Findings)
                sb.AppendLine($"| {f.Severity} | {f.RuleId} | {f.Line} | {Esc(f.Message)} | {Esc(f.Fix ?? "")} |");
            sb.AppendLine();
        }
        sb.AppendLine("## Largest files");
        sb.AppendLine();
        sb.AppendLine("| Image path | Size | Needs |");
        sb.AppendLine("|---|---|---|");
        foreach (var f in r.Files.OrderByDescending(f => f.Size).Take(10))
            sb.AppendLine($"| `{f.TargetPath}` | {Analyzer.FormatSize(f.Size)} | {Esc(string.Join(", ", f.Elf.Needed))} |");
        return sb.ToString();
    }

    private static string Esc(string s) => s.Replace("|", "\\|").Replace("\n", " ");
}
