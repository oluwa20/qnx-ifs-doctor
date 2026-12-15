using IfsDoctor.Analysis;
using IfsDoctor.Buildfile;
using IfsDoctor.Reporting;

namespace IfsDoctor;

public static class Program
{
    private const string Usage = """
        qnx-ifs-doctor: pre-flight checks for QNX 8.0 mkifs buildfiles

        Usage:
          qnx-ifs-doctor check <buildfile> [options]
          qnx-ifs-doctor explain [RULE]        Explain one rule, or list them all

        Options:
          --qnx-target <dir>     QNX target tree (default: $QNX_TARGET from qnxsdp-env)
          --cpu <cpu>            CPU to check against, e.g. aarch64le or x86_64
                                 (default: taken from [virtual=cpu,...] in the buildfile)
          --search <dir>         Extra host directory to search (repeatable)
          --cwd <dir>            Directory mkifs would run in (default: current directory)
          --json <file|->        Write a JSON report
          --sarif <file>         Write a SARIF 2.1.0 report (GitHub code scanning, IDEs)
          --markdown <file>      Write a Markdown report
          --no-unused            Don't report libraries that nothing links against
          --warnings-as-errors   Exit with code 1 on warnings too
          --no-color             Plain console output

        Exit codes: 0 no errors, 1 errors found, 2 bad usage.
        """;

    public static int Main(string[] args)
    {
        try
        {
            return Run(args, Console.Out, Console.Error);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"qnx-ifs-doctor: {ex.Message}");
            return 2;
        }
    }

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            stdout.WriteLine(Usage);
            return args.Length == 0 ? 2 : 0;
        }
        if (args[0] is "--version") { stdout.WriteLine("qnx-ifs-doctor 0.1.0"); return 0; }

        if (args[0] == "explain")
        {
            if (args.Length < 2)
            {
                foreach (var rule in Rules.All) stdout.WriteLine($"{rule.Id}  {rule.DefaultSeverity,-7}  {rule.Title}");
                return 0;
            }
            var r = Rules.Find(args[1]);
            if (r == null) { stderr.WriteLine($"Unknown rule {args[1]}."); return 2; }
            stdout.WriteLine($"{r.Id}: {r.Title} ({r.DefaultSeverity})");
            stdout.WriteLine();
            stdout.WriteLine(r.Why);
            return 0;
        }

        var rest = args[0] == "check" ? args[1..] : args;
        string? buildfile = null, qnxTarget = Environment.GetEnvironmentVariable("QNX_TARGET"), cpu = null, cwd = null,
            json = null, sarif = null, markdown = null;
        var search = new List<string>();
        bool noUnused = false, warnErr = false, color = !Console.IsOutputRedirected && Environment.GetEnvironmentVariable("NO_COLOR") == null;

        for (int i = 0; i < rest.Length; i++)
        {
            string Next() => i + 1 < rest.Length ? rest[++i] : throw new ArgumentException($"{rest[i]} needs a value.");
            switch (rest[i])
            {
                case "--qnx-target": qnxTarget = Next(); break;
                case "--cpu": cpu = Next(); break;
                case "--search": search.Add(Next()); break;
                case "--cwd": cwd = Next(); break;
                case "--json": json = Next(); break;
                case "--sarif": sarif = Next(); break;
                case "--markdown": markdown = Next(); break;
                case "--no-unused": noUnused = true; break;
                case "--warnings-as-errors": warnErr = true; break;
                case "--no-color": color = false; break;
                default:
                    if (rest[i].StartsWith("--")) { stderr.WriteLine($"Unknown option {rest[i]}.\n\n{Usage}"); return 2; }
                    if (buildfile != null) { stderr.WriteLine("Give one buildfile at a time."); return 2; }
                    buildfile = rest[i];
                    break;
            }
        }

        if (buildfile == null) { stderr.WriteLine(Usage); return 2; }
        if (!File.Exists(buildfile)) { stderr.WriteLine($"Buildfile not found: {buildfile}"); return 2; }

        var vars = new Dictionary<string, string>();
        if (qnxTarget != null) vars["QNX_TARGET"] = qnxTarget;
        var model = new BuildfileParser(vars).ParseFile(buildfile);
        if (cpu != null) vars["PROCESSOR"] = cpu;

        var result = new Analyzer(new AnalyzerOptions
        {
            Cwd = cwd ?? Directory.GetCurrentDirectory(),
            QnxTarget = qnxTarget,
            Processor = cpu,
            MkifsPath = Environment.GetEnvironmentVariable("MKIFS_PATH"),
            ExtraSearch = search,
            ReportUnusedLibraries = !noUnused,
        }).Analyze(model);

        if (json == "-") stdout.WriteLine(JsonReporter.Render(result));
        else
        {
            ConsoleReporter.Write(result, stdout, color);
            if (json != null) File.WriteAllText(json, JsonReporter.Render(result));
        }
        if (sarif != null) File.WriteAllText(sarif, SarifReporter.Render(result, buildfile));
        if (markdown != null) File.WriteAllText(markdown, MarkdownReporter.Render(result));

        return result.Errors > 0 || (warnErr && result.Warnings > 0) ? 1 : 0;
    }
}
