using IfsDoctor.Buildfile;

namespace IfsDoctor.Tests;

public class ParserTests
{
    private const string Sample = """
        # QEMU aarch64 test image
        [image=0x80000]
        [virtual=aarch64le,elf +compress] .bootstrap = {
            startup-qemu-virt -v
            [+keeplinked] PATH=/proc/boot:/bin LD_LIBRARY_PATH=/proc/boot:/lib procnto-smp-instr -v
        }
        [+script] .script = {
            procmgr_symlink ../../proc/boot/libc.so /usr/lib/ldqnx-64.so.2
            display_msg Welcome   # a comment
            [pri=10o] slogger2 &
            devc-pty &
            reopen /dev/ser1
            ksh
        }
        [uid=0 gid=0 perms=0755]
        libc.so
        devc-pty
        /bin/ksh=ksh
        [type=link] /tmp=/dev/shmem
        [perms=0644] /etc/hosts = {
        127.0.0.1 localhost
        }
        "my file"=data.bin
        """;

    [Fact]
    public void Reads_cpu_from_virtual_attribute()
    {
        var m = new BuildfileParser().Parse(Sample);
        Assert.Equal("aarch64le", m.Processor);
        Assert.Equal(3, m.VirtualLine);
    }

    [Fact]
    public void Reads_boot_environment_and_bootstrap_programs()
    {
        var m = new BuildfileParser().Parse(Sample);
        Assert.Equal("/proc/boot:/bin", m.BootEnvironment["PATH"]);
        Assert.Equal("/proc/boot:/lib", m.BootEnvironment["LD_LIBRARY_PATH"]);
        Assert.Equal(new[] { "startup-qemu-virt", "procnto-smp-instr" }, m.BootstrapCommands.Select(c => c.Program));
        Assert.Contains(m.Entries, e => e.Implicit && e.TargetPath == "/proc/boot/procnto-smp-instr");
    }

    [Fact]
    public void Reads_script_commands_with_modifiers_background_and_internals()
    {
        var m = new BuildfileParser().Parse(Sample);
        var cmds = m.ScriptCommands;
        Assert.Equal(new[] { "procmgr_symlink", "display_msg", "slogger2", "devc-pty", "reopen", "ksh" }, cmds.Select(c => c.Program));
        Assert.True(cmds.Single(c => c.Program == "slogger2").Background);
        Assert.False(cmds.Single(c => c.Program == "ksh").Background);
        Assert.True(cmds.Single(c => c.Program == "reopen").IsInternal);
        Assert.Equal(new[] { "Welcome" }, cmds.Single(c => c.Program == "display_msg").Args);
    }

    [Fact]
    public void Places_files_with_prefix_and_absolute_targets()
    {
        var m = new BuildfileParser().Parse(Sample);
        var files = m.Entries.Where(e => !e.Implicit).ToList();
        Assert.Contains(files, e => e.TargetPath == "/proc/boot/libc.so" && e.HostSpec == "libc.so");
        Assert.Contains(files, e => e.TargetPath == "/bin/ksh" && e.HostSpec == "ksh");
        Assert.Contains(files, e => e.TargetPath == "/proc/boot/my file" && e.HostSpec == "data.bin");
        var hosts = files.Single(e => e.TargetPath == "/etc/hosts");
        Assert.True(hosts.IsInline);
        Assert.Equal("127.0.0.1 localhost", hosts.InlineContent);
        Assert.Equal("0644", hosts.Attributes.Get("perms"));
    }

    [Fact]
    public void Sticky_attributes_apply_to_later_files_only_line_attributes_to_one()
    {
        var m = new BuildfileParser().Parse(Sample);
        Assert.Equal("0755", m.Entries.Single(e => e.TargetPath == "/proc/boot/devc-pty").Attributes.Get("perms"));
        var link = m.Entries.Single(e => e.TargetPath == "/tmp");
        Assert.Equal(EntryType.Link, link.Type);
        Assert.Equal("/dev/shmem", link.LinkTarget);
        // [type=link] was on the link's own line, so the next file is a plain file again.
        Assert.Equal(EntryType.File, m.Entries.Single(e => e.TargetPath == "/proc/boot/my file").Type);
    }

    [Fact]
    public void Flags_two_attribute_groups_and_unset_variables()
    {
        var m = new BuildfileParser(new Dictionary<string, string>()).Parse("""
            [+optional] [uid=0] foo
            ${IFSDOC_NOT_SET_VAR}/bar
            """);
        Assert.Contains(m.ParseWarnings, w => w.Line == 1 && w.Message.Contains("one [ ]"));
        Assert.Contains(m.ParseWarnings, w => w.Line == 2 && w.Message.Contains("IFSDOC_NOT_SET_VAR"));
    }

    [Fact]
    public void Expands_variables()
    {
        var m = new BuildfileParser(new Dictionary<string, string> { ["QNX_TARGET"] = "/opt/qnx/target/qnx" })
            .Parse("[search=${QNX_TARGET}/aarch64le/sbin] devc-pty");
        Assert.Equal("/opt/qnx/target/qnx/aarch64le/sbin", m.Entries[0].Attributes.Get("search"));
    }

    [Fact]
    public void Splits_search_paths_keeping_windows_drive_letters()
    {
        var parts = IfsDoctor.Analysis.HostResolver.SplitSearch(@"C:\qnx800\target\qnx\aarch64le\sbin:/opt/x;D:/y");
        Assert.Equal(new[] { @"C:\qnx800\target\qnx\aarch64le\sbin", "/opt/x", "D:/y" }, parts);
    }
}
