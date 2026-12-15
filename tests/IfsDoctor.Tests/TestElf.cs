using System.Text;

namespace IfsDoctor.Tests;

/// <summary>
/// Writes tiny synthetic ELF64 little-endian files with PT_INTERP and a dynamic section,
/// so the tests run anywhere without a QNX toolchain. Real QNX binaries are covered by the
/// examples/ walkthrough with QNX SDP 8.0.
/// </summary>
public static class TestElf
{
    public const ushort AArch64 = 183, X86_64 = 62;

    public static void Write(string path, ushort machine, bool shared = false, string? interp = "/usr/lib/ldqnx-64.so.2",
        string? soname = null, params string[] needed)
    {
        const ulong baseVa = 0x400000;
        var strtab = new MemoryStream();
        strtab.WriteByte(0);
        var neededOff = new List<ulong>();
        foreach (var n in needed) { neededOff.Add((ulong)strtab.Length); var b = Encoding.ASCII.GetBytes(n); strtab.Write(b); strtab.WriteByte(0); }
        ulong? sonameOff = null;
        if (soname != null) { sonameOff = (ulong)strtab.Length; var b = Encoding.ASCII.GetBytes(soname); strtab.Write(b); strtab.WriteByte(0); }

        int phnum = interp != null ? 3 : 2;
        int phOff = 64;
        int interpOff = phOff + phnum * 56;
        var interpBytes = interp != null ? Encoding.ASCII.GetBytes(interp + "\0") : Array.Empty<byte>();
        int strOff = interpOff + interpBytes.Length;
        int dynOff = (int)((strOff + strtab.Length + 7) & ~7L);
        var dyn = new List<(long tag, ulong val)>();
        foreach (var o in neededOff) dyn.Add((1, o));
        if (sonameOff is { } so) dyn.Add((14, so));
        dyn.Add((5, baseVa + (ulong)strOff));
        dyn.Add((0, 0));
        int fileSize = dynOff + dyn.Count * 16;

        var buf = new byte[fileSize];
        void W16(int o, ushort v) => BitConverter.GetBytes(v).CopyTo(buf, o);
        void W32(int o, uint v) => BitConverter.GetBytes(v).CopyTo(buf, o);
        void W64(int o, ulong v) => BitConverter.GetBytes(v).CopyTo(buf, o);

        buf[0] = 0x7F; buf[1] = (byte)'E'; buf[2] = (byte)'L'; buf[3] = (byte)'F';
        buf[4] = 2; buf[5] = 1; buf[6] = 1;
        W16(16, (ushort)(shared ? 3 : 2));
        W16(18, machine);
        W32(20, 1);
        W64(32, (ulong)phOff);
        W16(52, 64); W16(54, 56); W16(56, (ushort)phnum);

        int p = phOff;
        void Ph(uint type, ulong off, ulong va, ulong size)
        {
            W32(p, type); W64(p + 8, off); W64(p + 16, va); W64(p + 24, va); W64(p + 32, size); W64(p + 40, size); W64(p + 48, 8);
            p += 56;
        }
        Ph(1, 0, baseVa, (ulong)fileSize);
        if (interp != null) Ph(3, (ulong)interpOff, baseVa + (ulong)interpOff, (ulong)interpBytes.Length);
        Ph(2, (ulong)dynOff, baseVa + (ulong)dynOff, (ulong)(dyn.Count * 16));

        interpBytes.CopyTo(buf, interpOff);
        strtab.ToArray().CopyTo(buf, strOff);
        for (int i = 0; i < dyn.Count; i++) { W64(dynOff + i * 16, (ulong)dyn[i].tag); W64(dynOff + i * 16 + 8, dyn[i].val); }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, buf);
    }
}

/// <summary>A throwaway QNX_TARGET-shaped tree: QNX_TARGET/aarch64le/{sbin,usr/lib,boot/sys,...}.</summary>
public sealed class FakeSysroot : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "ifsdoc-" + Guid.NewGuid().ToString("N")[..8]);
    public string Target => Path.Combine(Root, "target", "qnx");
    public string Cwd => Path.Combine(Root, "work");

    public FakeSysroot()
    {
        Directory.CreateDirectory(Cwd);
        var a = Path.Combine(Target, "aarch64le");
        TestElf.Write(Path.Combine(a, "boot/sys/startup-qemu-virt"), TestElf.AArch64, interp: null);
        TestElf.Write(Path.Combine(a, "boot/sys/procnto-smp-instr"), TestElf.AArch64, interp: null);
        TestElf.Write(Path.Combine(a, "lib/libc.so.6"), TestElf.AArch64, shared: true, interp: null, soname: "libc.so.6");
        TestElf.Write(Path.Combine(a, "lib/libc.so"), TestElf.AArch64, shared: true, interp: null, soname: "libc.so.6");
        TestElf.Write(Path.Combine(a, "lib/libm.so.3"), TestElf.AArch64, shared: true, interp: null, soname: "libm.so.3", needed: new[] { "libc.so.6" });
        TestElf.Write(Path.Combine(a, "usr/lib/libsensor.so.1"), TestElf.AArch64, shared: true, interp: null, soname: "libsensor.so.1", needed: new[] { "libc.so.6" });
        TestElf.Write(Path.Combine(a, "sbin/devc-pty"), TestElf.AArch64, needed: new[] { "libc.so.6" });
        TestElf.Write(Path.Combine(a, "bin/ksh"), TestElf.AArch64, needed: new[] { "libc.so.6" });
        TestElf.Write(Path.Combine(a, "usr/bin/slogger2"), TestElf.AArch64, needed: new[] { "libc.so.6" });
        // Only an x86_64 build of this one exists.
        TestElf.Write(Path.Combine(Target, "x86_64", "sbin/devc-ser8250"), TestElf.X86_64, needed: new[] { "libc.so.6" });
        // The app under development, built in the working directory.
        TestElf.Write(Path.Combine(Cwd, "sensord"), TestElf.AArch64, needed: new[] { "libsensor.so.1", "libm.so.3", "libc.so.6" });
        TestElf.Write(Path.Combine(Cwd, "sensord-x86"), TestElf.X86_64, needed: new[] { "libc.so.6" });
    }

    public string WriteBuildfile(string text)
    {
        var p = Path.Combine(Cwd, "image.build");
        File.WriteAllText(p, text);
        return p;
    }

    public void Dispose()
    {
        try { Directory.Delete(Root, true); } catch (IOException) { }
    }
}
