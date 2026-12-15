using IfsDoctor.Buildfile;
using IfsDoctor.Elf;

namespace IfsDoctor.Analysis;

public sealed class AnalyzerOptions
{
    public string Cwd { get; init; } = Directory.GetCurrentDirectory();
    public string? QnxTarget { get; init; }
    /// <summary>Overrides the CPU taken from [virtual=...].</summary>
    public string? Processor { get; init; }
    public string? MkifsPath { get; init; }
    public IReadOnlyList<string> ExtraSearch { get; init; } = Array.Empty<string>();
    public bool ReportUnusedLibraries { get; init; } = true;
}

/// <summary>A file that will be in the image, with what we learned about its host copy.</summary>
public sealed class ImageFile
{
    public required BuildEntry Entry { get; init; }
    public required string TargetPath { get; init; }
    public string? HostPath { get; init; }
    public long Size { get; init; }
    public ElfInfo Elf { get; init; } = ElfInfo.NotElf;
}

public sealed class AnalysisResult
{
    public required BuildfileModel Model { get; init; }
    public string? Processor { get; init; }
    public List<Finding> Findings { get; } = new();
    public List<ImageFile> Files { get; } = new();
    public Dictionary<string, string> Links { get; } = new(StringComparer.Ordinal);
    public long TotalBytes => Files.Sum(f => f.Size);
    public int Errors => Findings.Count(f => f.Severity == Severity.Error);
    public int Warnings => Findings.Count(f => f.Severity == Severity.Warning);
}

public sealed class Analyzer
{
    private static readonly string[] DefaultLibDirs = { "/proc/boot", "/lib", "/usr/lib", "/lib/dll" };
    private static readonly string[] FilesystemStarters = { "devb-", "devf-", "fs-", "mount", "devu-", "io-blk", "devc-ram", "devb-ram" };

    private readonly AnalyzerOptions _opt;

    public Analyzer(AnalyzerOptions options) => _opt = options;

    public AnalysisResult Analyze(BuildfileModel model)
    {
        var processor = _opt.Processor ?? model.Processor;
        var result = new AnalysisResult { Model = model, Processor = processor };
        var resolver = new HostResolver(_opt.Cwd, _opt.QnxTarget, processor, _opt.MkifsPath, _opt.ExtraSearch);

        foreach (var w in model.ParseWarnings)
            result.Findings.Add(new Finding(Rules.ParseProblem.Id, Severity.Error, w.Line, w.Message));

        if (model.Processor == null)
            result.Findings.Add(new Finding(Rules.NotBootable.Id, Severity.Info, 1,
                processor == null
                    ? "No [virtual=cpu,...] bootstrap found and no --cpu given, so CPU checks are skipped."
                    : $"No [virtual=cpu,...] bootstrap found; checking against --cpu {processor}."));

        // 1. Resolve every host file and read ELF details.
        var dirs = new HashSet<string>(StringComparer.Ordinal) { "/" };
        var byTarget = new Dictionary<string, ImageFile>(StringComparer.Ordinal);
        var firstLineForTarget = new Dictionary<string, int>(StringComparer.Ordinal);

        void AddFile(ImageFile f)
        {
            if (firstLineForTarget.TryGetValue(f.TargetPath, out var prevLine) && !f.Entry.Implicit)
            {
                result.Findings.Add(new Finding(Rules.DuplicateTarget.Id, Severity.Warning, f.Entry.Line,
                    $"{f.TargetPath} is already placed in the image on line {prevLine}; this line replaces it.",
                    Subject: f.TargetPath));
            }
            firstLineForTarget.TryAdd(f.TargetPath, f.Entry.Line);
            byTarget[f.TargetPath] = f;
            AddParents(dirs, f.TargetPath);
        }

        foreach (var e in model.Entries)
        {
            switch (e.Type)
            {
                case EntryType.Link:
                    var linkTarget = e.LinkTarget!.StartsWith('/')
                        ? BuildfileParser.NormalizeTarget(e.LinkTarget)
                        : BuildfileParser.NormalizeTarget(ParentOf(e.TargetPath) + "/" + e.LinkTarget);
                    result.Links[e.TargetPath] = linkTarget;
                    AddParents(dirs, e.TargetPath);
                    continue;
                case EntryType.Dir:
                    dirs.Add(e.TargetPath);
                    AddParents(dirs, e.TargetPath);
                    continue;
            }

            if (e.IsInline)
            {
                AddFile(new ImageFile { Entry = e, TargetPath = e.TargetPath, Size = e.InlineContent?.Length ?? 0 });
                continue;
            }

            var (host, tried) = resolver.Resolve(e.HostSpec!, e.Attributes.Get("search"));
            if (host == null)
            {
                result.Findings.Add(MissingHostFinding(e, tried, resolver, processor));
                // Still count it as present for later checks, so one missing file doesn't cascade.
                AddFile(new ImageFile { Entry = e, TargetPath = e.TargetPath });
                continue;
            }

            if (Directory.Exists(host))
            {
                foreach (var f in Directory.EnumerateFiles(host, "*", SearchOption.AllDirectories))
                {
                    var rel = Path.GetRelativePath(host, f).Replace('\\', '/');
                    var t = BuildfileParser.NormalizeTarget(e.TargetPath + "/" + rel);
                    AddFile(MakeFile(e, t, f));
                }
                continue;
            }

            var file = MakeFile(e, e.TargetPath, host);
            AddFile(file);

            // mkifs's autolink: shared objects are stored under their SONAME, with a link from the listed name.
            bool autolink = e.Attributes.Flag("autolink") != false;
            if (autolink && file.Elf.SoName is { } so && so != Path.GetFileName(e.TargetPath))
            {
                var soPath = ParentOf(e.TargetPath) + "/" + so;
                byTarget[BuildfileParser.NormalizeTarget(soPath)] = new ImageFile
                {
                    Entry = e, TargetPath = BuildfileParser.NormalizeTarget(soPath), HostPath = host, Size = 0, Elf = file.Elf,
                };
            }
        }

        // 2. Links created by procmgr_symlink in the boot script.
        foreach (var c in model.ScriptCommands.Where(c => c.Program == "procmgr_symlink" && c.Args.Count >= 2))
        {
            var link = BuildfileParser.NormalizeTarget(c.Args[1]);
            var src = c.Args[0].StartsWith('/')
                ? BuildfileParser.NormalizeTarget(c.Args[0])
                : BuildfileParser.NormalizeTarget(ParentOf(link) + "/" + c.Args[0]);
            result.Links[link] = src;
        }

        result.Files.AddRange(byTarget.Values.Where(f => f.Size > 0 || f.HostPath != null || f.Entry.IsInline)
            .GroupBy(f => f.HostPath ?? f.TargetPath).Select(g => g.First()));

        bool Exists(string path) => Lookup(path, byTarget, result.Links, dirs) != null;

        // 3. Dangling links.
        foreach (var (link, target) in result.Links)
        {
            if (!Exists(target))
            {
                int line = model.Entries.FirstOrDefault(e => e.TargetPath == link)?.Line
                           ?? model.ScriptCommands.FirstOrDefault(c => c.Program == "procmgr_symlink" && c.Args.Count >= 2 && BuildfileParser.NormalizeTarget(c.Args[1]) == link)?.Line
                           ?? 0;
                result.Findings.Add(new Finding(Rules.DanglingLink.Id, Severity.Warning, line,
                    $"{link} points to {target}, which isn't in the image.", Subject: link));
            }
        }

        // 4. CPU, interpreter and library checks for each ELF in the image.
        var expectedMachine = ElfInfo.MachineForProcessor(processor);
        var libDirs = LibraryDirs(model);
        var neededBy = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var bootPrograms = BootProgramTargets(model, byTarget, result.Links, dirs);

        foreach (var f in byTarget.Values.Where(f => f.Elf.Kind != ElfKind.NotElf && f.HostPath != null)
                     .GroupBy(f => f.HostPath).Select(g => g.First()))
        {
            if (f.Entry.Raw) continue;
            var line = f.Entry.Line;

            if (expectedMachine is { } m && f.Elf.Machine != m)
            {
                result.Findings.Add(new Finding(Rules.CpuMismatch.Id, Severity.Error, line,
                    $"{Path.GetFileName(f.HostPath)} is built for {f.Elf.MachineName}, but this image is for {processor} ({ElfInfo.MachineNames[m]}).",
                    Fix: SuggestCpuFix(f, resolver, processor),
                    Subject: f.TargetPath));
                continue; // its libraries would be for the wrong CPU too
            }

            if (f.Elf.Interpreter is { } interp && !Exists(BuildfileParser.NormalizeTarget(interp)))
            {
                if (!result.Findings.Any(x => x.RuleId == Rules.MissingInterpreter.Id))
                    result.Findings.Add(new Finding(Rules.MissingInterpreter.Id, Severity.Error, line,
                        $"{Path.GetFileName(f.HostPath)} needs the dynamic linker at {interp}, but nothing in the image provides that path.",
                        Fix: $"Add to the [+script] section:  procmgr_symlink ../../proc/boot/libc.so {interp}",
                        Subject: interp));
            }

            foreach (var lib in f.Elf.Needed)
            {
                if (!neededBy.TryGetValue(lib, out var users)) neededBy[lib] = users = new List<string>();
                users.Add(Path.GetFileName(f.HostPath)!);

                if (libDirs.Any(d => Exists(d + "/" + lib))) continue;

                bool startedAtBoot = bootPrograms.Contains(f.TargetPath);
                var autoso = f.Entry.Attributes.Get("autoso");
                var severity = autoso == "add" ? Severity.Info : startedAtBoot ? Severity.Error : Severity.Warning;
                var hostLib = resolver.FindLibraryForCpu(lib);
                string msg = $"{Path.GetFileName(f.HostPath)} needs {lib}, which isn't in the image or on a library path"
                             + (startedAtBoot ? " (it is started by the boot script, so boot will fail here)." : ".");
                if (autoso == "add") msg = $"{Path.GetFileName(f.HostPath)} needs {lib}; autoso=add means mkifs will pull it in.";
                string? fix = hostLib != null
                    ? $"Add this line to the file list:  {lib}    (found at {hostLib})"
                    : $"Add {lib} to the file list. It wasn't found under ${{QNX_TARGET}} for {processor ?? "this CPU"}.";
                if (!result.Findings.Any(x => x.RuleId == Rules.MissingLibrary.Id && x.Subject == lib && x.Line == line))
                    result.Findings.Add(new Finding(Rules.MissingLibrary.Id, severity, line, msg, autoso == "add" ? null : fix, Subject: lib));
            }
        }

        // 5. Programs started by the boot script.
        CheckScriptPrograms(model, result, byTarget, dirs, resolver);

        // 6. Libraries nobody links against.
        if (_opt.ReportUnusedLibraries)
        {
            foreach (var f in result.Files.Where(f => f.Elf.Kind == ElfKind.SharedObject && f.Elf.SoName != null))
            {
                var so = f.Elf.SoName!;
                var name = Path.GetFileName(f.TargetPath);
                if (neededBy.ContainsKey(so) || neededBy.ContainsKey(name)) continue;
                if (so.StartsWith("libc.so") || so.StartsWith("ldqnx")) continue;
                if (result.Links.Values.Contains(f.TargetPath)) continue;
                result.Findings.Add(new Finding(Rules.UnusedLibrary.Id, Severity.Info, f.Entry.Line,
                    $"No program in the image links against {so} ({FormatSize(f.Size)}). It may be loaded with dlopen(); if not, removing it saves space.",
                    Subject: so));
            }
        }

        result.Findings.Sort((a, b) => b.Severity != a.Severity ? b.Severity.CompareTo(a.Severity) : a.Line.CompareTo(b.Line));
        return result;
    }

    private void CheckScriptPrograms(BuildfileModel model, AnalysisResult result,
        Dictionary<string, ImageFile> byTarget, HashSet<string> dirs, HostResolver resolver)
    {
        var path = (model.BootEnvironment.GetValueOrDefault("PATH") ?? "/proc/boot")
            .Split(':', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (!path.Contains("/proc/boot")) path.Add("/proc/boot");

        bool filesystemStarted = false;
        foreach (var c in model.ScriptCommands)
        {
            if (c.IsInternal) continue;
            var found = FindProgram(c.Program, path, byTarget, result.Links, dirs);
            if (found == null)
            {
                var name = Path.GetFileName(c.Program);
                var hosts = resolver.FindInTarget(name);
                var forCpu = resolver.FindLibraryForCpu(name) ?? hosts.FirstOrDefault(h => result.Processor != null && h.Contains(result.Processor));
                string? fix = forCpu != null
                    ? $"Add this line to the file list:  {name}    (found at {forCpu})"
                    : hosts.Count > 0 ? $"{name} exists under ${{QNX_TARGET}} only for another CPU: {hosts[0]}" : null;
                result.Findings.Add(new Finding(Rules.MissingScriptProgram.Id,
                    filesystemStarted ? Severity.Warning : Severity.Error, c.Line,
                    filesystemStarted
                        ? $"The boot script starts {c.Program}, which isn't in the image. That's fine only if a filesystem mounted earlier in the script provides it."
                        : $"The boot script starts {c.Program}, but it isn't in the image, so boot stops here.",
                    fix, Subject: c.Program));
            }
            if (FilesystemStarters.Any(p => Path.GetFileName(c.Program).StartsWith(p, StringComparison.Ordinal)))
                filesystemStarted = true;
        }
    }

    private static HashSet<string> BootProgramTargets(BuildfileModel model, Dictionary<string, ImageFile> byTarget,
        Dictionary<string, string> links, HashSet<string> dirs)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        var path = (model.BootEnvironment.GetValueOrDefault("PATH") ?? "/proc/boot").Split(':', StringSplitOptions.RemoveEmptyEntries).Append("/proc/boot");
        foreach (var c in model.ScriptCommands.Where(c => !c.IsInternal))
        {
            var f = FindProgram(c.Program, path, byTarget, links, dirs);
            if (f != null) set.Add(f.TargetPath);
        }
        return set;
    }

    private static ImageFile? FindProgram(string program, IEnumerable<string> path,
        Dictionary<string, ImageFile> byTarget, Dictionary<string, string> links, HashSet<string> dirs)
    {
        if (program.Contains('/'))
            return Lookup(BuildfileParser.NormalizeTarget(program), byTarget, links, dirs) as ImageFile;
        foreach (var d in path)
        {
            if (Lookup(BuildfileParser.NormalizeTarget(d + "/" + program), byTarget, links, dirs) is ImageFile f) return f;
        }
        return null;
    }

    /// <summary>Resolves a path in the image, following links. Returns an ImageFile, a directory marker, or null.</summary>
    private static object? Lookup(string path, Dictionary<string, ImageFile> byTarget, Dictionary<string, string> links, HashSet<string> dirs)
    {
        for (int hop = 0; hop < 16; hop++)
        {
            if (byTarget.TryGetValue(path, out var f)) return f;
            if (dirs.Contains(path)) return path;
            if (links.TryGetValue(path, out var t)) { path = t; continue; }
            // A link on a parent directory, e.g. /tmp -> /dev/shmem.
            var parent = links.Keys.FirstOrDefault(k => path.StartsWith(k + "/", StringComparison.Ordinal));
            if (parent != null) { path = links[parent] + path[parent.Length..]; continue; }
            return null;
        }
        return null;
    }

    private static List<string> LibraryDirs(BuildfileModel model)
    {
        var dirs = new List<string>();
        if (model.BootEnvironment.TryGetValue("LD_LIBRARY_PATH", out var ld))
            dirs.AddRange(ld.Split(':', StringSplitOptions.RemoveEmptyEntries).Select(BuildfileParser.NormalizeTarget));
        foreach (var d in DefaultLibDirs) if (!dirs.Contains(d)) dirs.Add(d);
        return dirs;
    }

    private static ImageFile MakeFile(BuildEntry e, string target, string host)
    {
        long size = 0;
        try { size = new FileInfo(host).Length; } catch (IOException) { }
        var elf = e.Raw ? ElfInfo.NotElf : ElfReader.Read(host);
        return new ImageFile { Entry = e, TargetPath = target, HostPath = host, Size = size, Elf = elf };
    }

    private static Finding MissingHostFinding(BuildEntry e, IReadOnlyList<string> tried, HostResolver resolver, string? processor)
    {
        var name = Path.GetFileName(e.HostSpec!.Replace('\\', '/'));
        var elsewhere = resolver.FindInTarget(name);
        string? fix = null;
        if (elsewhere.Count > 0)
        {
            var sep = Path.DirectorySeparatorChar;
            var sameCpu = processor != null ? elsewhere.FirstOrDefault(p => p.Contains($"{sep}{processor}{sep}")) : null;
            fix = sameCpu != null
                ? $"Found at {sameCpu}. Add its directory to search= or write the full path."
                : $"Only found for another CPU: {elsewhere[0]}. Check the [virtual=] CPU or install the package for {processor}.";
        }
        else if (resolver.QnxTarget == null)
        {
            fix = "QNX_TARGET isn't set. Run qnxsdp-env.bat (Windows) or source qnxsdp-env.sh first, or pass --qnx-target.";
        }

        var what = e.Implicit ? $"Bootstrap program {e.HostSpec}" : e.HostSpec;
        var searched = tried.Count <= 3 ? string.Join(", ", tried) : $"{tried.Count} places, starting with {tried[0]}";
        return new Finding(Rules.MissingHostFile.Id, e.Optional ? Severity.Warning : Severity.Error, e.Line,
            $"{what} wasn't found on the host (searched {searched})." + (e.Optional ? " It's +optional, so mkifs will skip it." : ""),
            fix, Subject: e.HostSpec);
    }

    private static string? SuggestCpuFix(ImageFile f, HostResolver resolver, string? processor)
    {
        var name = Path.GetFileName(f.HostPath!);
        var right = resolver.FindLibraryForCpu(name);
        if (right != null && right != f.HostPath) return $"Use the {processor} build instead: {right}";
        return $"Rebuild it for {processor} (for example qcc -Vgcc_nto{processor} ...).";
    }

    private static void AddParents(HashSet<string> dirs, string path)
    {
        var p = ParentOf(path);
        while (p.Length > 0 && dirs.Add(p) && p != "/") p = ParentOf(p);
    }

    private static string ParentOf(string path)
    {
        var i = path.LastIndexOf('/');
        return i <= 0 ? "/" : path[..i];
    }

    public static string FormatSize(long bytes) => bytes switch
    {
        >= 1 << 20 => $"{bytes / (double)(1 << 20):0.0} MB",
        >= 1 << 10 => $"{bytes / 1024.0:0.0} KB",
        _ => $"{bytes} B",
    };
}
