using IfsDoctor.Analysis;
using IfsDoctor.Buildfile;
using IfsDoctor.Elf;

namespace IfsDoctor.Tests;

public class AnalyzerTests : IDisposable
{
    private readonly FakeSysroot _s = new();
    public void Dispose() => _s.Dispose();

    // Normalised to LF: on Windows, git may check this file out with CRLF, and the tests
    // below edit this text with "\n"-based Replace calls.
    private static readonly string Good = """
        [virtual=aarch64le,elf +compress] .bootstrap = {
            startup-qemu-virt -v
            [+keeplinked] PATH=/proc/boot LD_LIBRARY_PATH=/proc/boot procnto-smp-instr -v
        }
        [+script] .script = {
            procmgr_symlink ../../proc/boot/libc.so /usr/lib/ldqnx-64.so.2
            slogger2 &
            devc-pty &
            sensord &
            ksh
        }
        libc.so
        libm.so.3
        libsensor.so.1
        slogger2
        sensord
        devc-pty
        ksh
        """.ReplaceLineEndings("\n");

    private AnalysisResult Run(string text, string? cpu = null)
    {
        var path = _s.WriteBuildfile(text);
        var model = new BuildfileParser(new Dictionary<string, string> { ["QNX_TARGET"] = _s.Target }).ParseFile(path);
        return new Analyzer(new AnalyzerOptions { Cwd = _s.Cwd, QnxTarget = _s.Target, Processor = cpu }).Analyze(model);
    }

    [Fact]
    public void Clean_image_has_no_errors_or_warnings()
    {
        var r = Run(Good);
        Assert.Equal(0, r.Errors);
        Assert.Equal(0, r.Warnings);
        Assert.Equal("aarch64le", r.Processor);
    }

    [Fact]
    public void Reads_needed_libraries_from_elf()
    {
        var info = ElfReader.Read(Path.Combine(_s.Cwd, "sensord"));
        Assert.Equal(ElfKind.Executable, info.Kind);
        Assert.Equal(TestElf.AArch64, info.Machine);
        Assert.Equal("/usr/lib/ldqnx-64.so.2", info.Interpreter);
        Assert.Equal(new[] { "libsensor.so.1", "libm.so.3", "libc.so.6" }, info.Needed);
        var lib = ElfReader.Read(Path.Combine(_s.Target, "aarch64le/lib/libm.so.3"));
        Assert.Equal("libm.so.3", lib.SoName);
        Assert.Equal(ElfKind.SharedObject, lib.Kind);
    }

    [Fact]
    public void Not_elf_is_reported_as_such()
    {
        var p = Path.Combine(_s.Cwd, "notes.txt");
        File.WriteAllText(p, "hello, this is not an ELF file at all");
        Assert.Equal(ElfKind.NotElf, ElfReader.Read(p).Kind);
    }

    [Fact]
    public void Missing_library_for_a_boot_program_is_an_error_with_a_fix()
    {
        var r = Run(Good.Replace("libsensor.so.1\n", ""));
        var f = Assert.Single(r.Findings, x => x.RuleId == "IFS003");
        Assert.Equal(Severity.Error, f.Severity);
        Assert.Contains("libsensor.so.1", f.Message);
        Assert.Contains("usr/lib/libsensor.so.1", f.Fix!.Replace('\\', '/'));
    }

    [Fact]
    public void Missing_library_with_autoso_add_is_only_a_note()
    {
        var r = Run(Good.Replace("libsensor.so.1\n", "").Replace("sensord\n", "[autoso=add] sensord\n"));
        var f = Assert.Single(r.Findings, x => x.RuleId == "IFS003");
        Assert.Equal(Severity.Info, f.Severity);
    }

    [Fact]
    public void Missing_dynamic_linker_symlink_is_reported()
    {
        var r = Run(Good.Replace("procmgr_symlink ../../proc/boot/libc.so /usr/lib/ldqnx-64.so.2\n", ""));
        var f = Assert.Single(r.Findings, x => x.RuleId == "IFS004");
        Assert.Contains("procmgr_symlink", f.Fix);
    }

    [Fact]
    public void Boot_script_program_not_in_image_is_an_error()
    {
        var r = Run(Good.Replace("devc-pty\nksh", "ksh"));
        var f = Assert.Single(r.Findings, x => x.RuleId == "IFS005");
        Assert.Equal(Severity.Error, f.Severity);
        Assert.Contains("devc-pty", f.Message);
        Assert.Contains("sbin/devc-pty", f.Fix!.Replace('\\', '/'));
    }

    [Fact]
    public void Host_file_that_exists_only_for_another_cpu_says_so()
    {
        var r = Run(Good + "\ndevc-ser8250\n");
        var f = Assert.Single(r.Findings, x => x.RuleId == "IFS001");
        Assert.Contains("x86_64", f.Fix);
    }

    [Fact]
    public void Optional_missing_file_is_a_warning()
    {
        var r = Run(Good + "\n[+optional] not-there\n");
        Assert.Equal(Severity.Warning, Assert.Single(r.Findings, x => x.RuleId == "IFS001").Severity);
    }

    [Fact]
    public void Binary_for_wrong_cpu_is_an_error()
    {
        var r = Run(Good + "\n/proc/boot/sensord-x86=sensord-x86\n");
        var f = Assert.Single(r.Findings, x => x.RuleId == "IFS002");
        Assert.Contains("x86_64", f.Message);
        Assert.Contains("aarch64le", f.Message);
    }

    [Fact]
    public void Duplicate_target_and_dangling_link_are_warnings()
    {
        var r = Run(Good + "\n/proc/boot/ksh=ksh\n[type=link] /usr/bin/sh=/proc/boot/nope\n");
        Assert.Contains(r.Findings, x => x.RuleId == "IFS006" && x.Severity == Severity.Warning);
        Assert.Contains(r.Findings, x => x.RuleId == "IFS007" && x.Message.Contains("/proc/boot/nope"));
    }

    [Fact]
    public void Unused_library_is_a_note()
    {
        var r = Run(Good.Replace("sensord &\n", "").Replace("sensord\n", ""));
        Assert.Contains(r.Findings, x => x.RuleId == "IFS010" && x.Subject == "libsensor.so.1" && x.Severity == Severity.Info);
    }

    [Fact]
    public void Program_after_filesystem_driver_is_only_a_warning()
    {
        var text = Good.Replace("    ksh\n}", "    devb-sdmmc-generic &\n    /system/bin/app &\n    ksh\n}");
        var r = Run(text);
        Assert.Contains(r.Findings, x => x.RuleId == "IFS005" && x.Subject == "devb-sdmmc-generic" && x.Severity == Severity.Error);
        Assert.Contains(r.Findings, x => x.RuleId == "IFS005" && x.Subject == "/system/bin/app" && x.Severity == Severity.Warning);
    }

    [Fact]
    public void Cli_returns_1_on_errors_and_writes_sarif()
    {
        var path = _s.WriteBuildfile(Good.Replace("libm.so.3\n", ""));
        var sarif = Path.Combine(_s.Cwd, "out.sarif");
        var outw = new StringWriter();
        var code = Program.Run(new[] { "check", path, "--qnx-target", _s.Target, "--cwd", _s.Cwd, "--sarif", sarif, "--no-color" }, outw, new StringWriter());
        Assert.Equal(1, code);
        Assert.Contains("IFS003", outw.ToString());
        Assert.Contains("\"ruleId\": \"IFS003\"", File.ReadAllText(sarif));
    }

    [Fact]
    public void Cli_returns_0_on_clean_image()
    {
        var path = _s.WriteBuildfile(Good);
        var code = Program.Run(new[] { path, "--qnx-target", _s.Target, "--cwd", _s.Cwd, "--no-color" }, new StringWriter(), new StringWriter());
        Assert.Equal(0, code);
    }
}
