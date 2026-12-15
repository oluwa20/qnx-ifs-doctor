namespace IfsDoctor.Analysis;

/// <summary>
/// Finds host files the way mkifs does: absolute paths as written, then the current
/// directory, then the entry's search= attribute, or MKIFS_PATH followed by the default
/// directories under ${QNX_TARGET}/${PROCESSOR}.
/// </summary>
public sealed class HostResolver
{
    /// <summary>Default mkifs search directories, relative to ${QNX_TARGET}/${PROCESSOR}.</summary>
    public static readonly string[] DefaultCpuDirs =
    {
        "sbin", "usr/sbin", "boot/sys", "bin", "usr/bin", "lib", "lib/dll", "usr/lib",
    };

    private readonly string _cwd;
    private readonly string? _qnxTarget;
    private readonly string? _processor;
    private readonly IReadOnlyList<string> _mkifsPath;
    private readonly IReadOnlyList<string> _extraSearch;
    private Dictionary<string, List<string>>? _targetIndex;

    public HostResolver(string cwd, string? qnxTarget, string? processor,
        string? mkifsPath = null, IEnumerable<string>? extraSearch = null)
    {
        _cwd = cwd;
        _qnxTarget = string.IsNullOrWhiteSpace(qnxTarget) ? null : qnxTarget;
        _processor = processor;
        _mkifsPath = SplitSearch(mkifsPath);
        _extraSearch = extraSearch?.ToList() ?? new List<string>();
    }

    public string? QnxTarget => _qnxTarget;

    public IReadOnlyList<string> DefaultSearch()
    {
        var list = new List<string>(_extraSearch);
        list.AddRange(_mkifsPath);
        if (_qnxTarget != null && _processor != null)
        {
            foreach (var d in DefaultCpuDirs) list.Add(Path.Combine(_qnxTarget, _processor, d));
        }
        return list;
    }

    /// <summary>Returns the host path for <paramref name="spec"/>, or null with the list of places tried.</summary>
    public (string? path, IReadOnlyList<string> tried) Resolve(string spec, string? searchAttr)
    {
        var tried = new List<string>();
        var native = spec.Replace('/', Path.DirectorySeparatorChar);
        if (Path.IsPathRooted(native) || spec.StartsWith('/'))
        {
            tried.Add(native);
            return (Exists(native) ? native : null, tried);
        }

        var inCwd = Path.Combine(_cwd, native);
        tried.Add(inCwd);
        if (Exists(inCwd)) return (inCwd, tried);

        var dirs = searchAttr != null ? SplitSearch(searchAttr) : DefaultSearch();
        foreach (var d in dirs)
        {
            var candidate = Path.Combine(d, native);
            tried.Add(candidate);
            if (Exists(candidate)) return (candidate, tried);
        }
        return (null, tried);
    }

    /// <summary>Finds every file named <paramref name="fileName"/> anywhere under ${QNX_TARGET}.</summary>
    public IReadOnlyList<string> FindInTarget(string fileName)
    {
        if (_qnxTarget == null || !Directory.Exists(_qnxTarget)) return Array.Empty<string>();
        _targetIndex ??= BuildIndex(_qnxTarget);
        return _targetIndex.TryGetValue(fileName, out var hits) ? hits : (IReadOnlyList<string>)Array.Empty<string>();
    }

    /// <summary>Finds a library for this image's CPU under ${QNX_TARGET}, preferring the default search dirs.</summary>
    public string? FindLibraryForCpu(string fileName)
    {
        foreach (var d in DefaultSearch())
        {
            var c = Path.Combine(d, fileName);
            if (File.Exists(c)) return c;
        }
        if (_processor == null) return null;
        var sep = Path.DirectorySeparatorChar;
        return FindInTarget(fileName).FirstOrDefault(p => p.Contains($"{sep}{_processor}{sep}"));
    }

    private static bool Exists(string p) => File.Exists(p) || Directory.Exists(p);

    private static Dictionary<string, List<string>> BuildIndex(string root)
    {
        var index = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        try
        {
            var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 };
            foreach (var f in Directory.EnumerateFiles(root, "*", opts))
            {
                var name = Path.GetFileName(f);
                if (!index.TryGetValue(name, out var l)) index[name] = l = new List<string>();
                l.Add(f);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return index;
    }

    /// <summary>
    /// Splits a search path on ':' or ';' while keeping Windows drive letters (C:\...) intact.
    /// </summary>
    public static List<string> SplitSearch(string? value)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(value)) return result;
        var parts = value.Split(new[] { ':', ';' });
        for (int i = 0; i < parts.Length; i++)
        {
            var p = parts[i];
            if (p.Length == 1 && char.IsLetter(p[0]) && i + 1 < parts.Length &&
                (parts[i + 1].StartsWith('\\') || parts[i + 1].StartsWith('/')))
            {
                p = p + ":" + parts[++i];
            }
            if (p.Length > 0) result.Add(p);
        }
        return result;
    }
}
