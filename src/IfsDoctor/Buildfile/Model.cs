namespace IfsDoctor.Buildfile;

/// <summary>A set of mkifs attributes, e.g. <c>[+optional search=/a:/b type=link]</c>.</summary>
public sealed class AttributeSet
{
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> _flags = new(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, string> Values => _values;
    public IReadOnlyDictionary<string, bool> Flags => _flags;

    public void SetValue(string name, string value) => _values[name] = value;
    public void SetFlag(string name, bool on) => _flags[name] = on;

    public string? Get(string name) => _values.TryGetValue(name, out var v) ? v : null;
    public bool? Flag(string name) => _flags.TryGetValue(name, out var v) ? v : null;

    public AttributeSet Clone()
    {
        var c = new AttributeSet();
        foreach (var kv in _values) c._values[kv.Key] = kv.Value;
        foreach (var kv in _flags) c._flags[kv.Key] = kv.Value;
        return c;
    }

    /// <summary>Returns a new set with <paramref name="overrides"/> layered on top of this one.</summary>
    public AttributeSet Merge(AttributeSet overrides)
    {
        var c = Clone();
        foreach (var kv in overrides._values) c._values[kv.Key] = kv.Value;
        foreach (var kv in overrides._flags) c._flags[kv.Key] = kv.Value;
        return c;
    }

    public bool IsEmpty => _values.Count == 0 && _flags.Count == 0;

    public override string ToString()
    {
        var parts = _flags.Select(f => (f.Value ? "+" : "-") + f.Key)
            .Concat(_values.Select(v => $"{v.Key}={v.Value}"));
        return "[" + string.Join(' ', parts) + "]";
    }
}

public enum EntryType { File, Link, Dir, Fifo }

/// <summary>One file, link or directory that the buildfile places in the image.</summary>
public sealed class BuildEntry
{
    public required int Line { get; init; }
    /// <summary>Path inside the image, always absolute (e.g. /proc/boot/devc-ser8250).</summary>
    public required string TargetPath { get; init; }
    /// <summary>Host path as written (after ${VAR} expansion); null for inline files, links and dirs.</summary>
    public string? HostSpec { get; init; }
    /// <summary>For type=link: what the link points to.</summary>
    public string? LinkTarget { get; init; }
    public required EntryType Type { get; init; }
    public required AttributeSet Attributes { get; init; }
    public bool IsInline { get; init; }
    public string? InlineContent { get; init; }
    /// <summary>True when this entry was implied by the bootstrap section (startup-*, procnto-*).</summary>
    public bool Implicit { get; init; }

    public bool Optional => Attributes.Flag("optional") == true;
    public bool Raw => Attributes.Flag("raw") == true;
}

/// <summary>A command in the [+script] section or the bootstrap section.</summary>
public sealed class ScriptCommand
{
    public required int Line { get; init; }
    public required string Program { get; init; }
    public required IReadOnlyList<string> Args { get; init; }
    public bool Background { get; init; }
    public bool IsInternal { get; init; }
    public required string Raw { get; init; }
}

public sealed class ParseMessage
{
    public required int Line { get; init; }
    public required string Message { get; init; }
}

public sealed class BuildfileModel
{
    public string? SourcePath { get; init; }
    /// <summary>CPU from the bootstrap's [virtual=cpu,...] attribute, e.g. aarch64le or x86_64.</summary>
    public string? Processor { get; set; }
    public int? VirtualLine { get; set; }
    public List<BuildEntry> Entries { get; } = new();
    public List<ScriptCommand> BootstrapCommands { get; } = new();
    public List<ScriptCommand> ScriptCommands { get; } = new();
    /// <summary>Environment variables set in the bootstrap section (PATH, LD_LIBRARY_PATH, ...).</summary>
    public Dictionary<string, string> BootEnvironment { get; } = new(StringComparer.Ordinal);
    public List<ParseMessage> ParseWarnings { get; } = new();
    /// <summary>Raw lines of the source, for reports.</summary>
    public string[] Lines { get; init; } = Array.Empty<string>();
}
