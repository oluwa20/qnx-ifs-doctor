namespace IfsDoctor.Analysis;

public enum Severity { Info, Warning, Error }

public sealed record Finding(
    string RuleId,
    Severity Severity,
    int Line,
    string Message,
    string? Fix = null,
    string? Subject = null);

public sealed record Rule(string Id, string Title, Severity DefaultSeverity, string Why);

public static class Rules
{
    public static readonly Rule MissingHostFile = new("IFS001", "Host file not found", Severity.Error,
        "mkifs stops with an error when it can't find a file on the host (unless the entry is marked +optional). " +
        "IFS Doctor searches the same places mkifs does and tells you where else the file exists, for example only under another CPU's directory.");

    public static readonly Rule CpuMismatch = new("IFS002", "Binary built for a different CPU", Severity.Error,
        "The image's CPU comes from [virtual=cpu,...]. A binary for another CPU (an x86_64 build in an aarch64le image, say) is copied in without complaint but can't run on the target.");

    public static readonly Rule MissingLibrary = new("IFS003", "Shared library missing from the image", Severity.Error,
        "Each dynamically linked program lists the libraries it needs (DT_NEEDED). If one isn't in the image or on a library path, " +
        "the program fails at boot with a 'could not load library' error. mkifs's autoso=add attribute can add them for you; IFS Doctor reports them either way.");

    public static readonly Rule MissingInterpreter = new("IFS004", "Dynamic linker not reachable", Severity.Error,
        "Dynamically linked QNX 8.0 programs ask for the runtime linker by path (PT_INTERP, usually /usr/lib/ldqnx-64.so.2). " +
        "The image must provide that path, normally with a procmgr_symlink to libc.so in the boot script.");

    public static readonly Rule MissingScriptProgram = new("IFS005", "Boot script starts a program that isn't in the image", Severity.Error,
        "Every program the [+script] section starts must be in the image or on a filesystem mounted earlier in the script.");

    public static readonly Rule DuplicateTarget = new("IFS006", "Two entries write the same image path", Severity.Warning,
        "When two lines place a file at the same path, only one survives. This usually hides a copy-paste mistake.");

    public static readonly Rule DanglingLink = new("IFS007", "Link points at nothing in the image", Severity.Warning,
        "A [type=link] entry or procmgr_symlink points at a path that the image doesn't contain.");

    public static readonly Rule ParseProblem = new("IFS008", "Buildfile syntax problem", Severity.Error,
        "Something on this line doesn't follow the mkifs buildfile syntax, or uses a ${VARIABLE} that isn't set.");

    public static readonly Rule NotBootable = new("IFS009", "No bootstrap section", Severity.Info,
        "There's no [virtual=cpu,...] section, so this builds a plain (non-bootable) image. CPU checks use --cpu instead.");

    public static readonly Rule UnusedLibrary = new("IFS010", "Library not linked by anything in the image", Severity.Info,
        "No program in the image links against this library. It may still be loaded at run time with dlopen() (drivers, io-blk and io-sock modules), so check before removing it.");

    public static readonly IReadOnlyList<Rule> All = new[]
    {
        MissingHostFile, CpuMismatch, MissingLibrary, MissingInterpreter, MissingScriptProgram,
        DuplicateTarget, DanglingLink, ParseProblem, NotBootable, UnusedLibrary,
    };

    public static Rule? Find(string id) =>
        All.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase));
}
