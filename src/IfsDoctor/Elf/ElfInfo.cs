using System.Buffers.Binary;
using System.Text;

namespace IfsDoctor.Elf;

public enum ElfKind { NotElf, Executable, SharedObject, Relocatable, Other }

/// <summary>What IFS Doctor needs to know about an ELF file from QNX's qcc toolchain.</summary>
public sealed class ElfInfo
{
    public ElfKind Kind { get; init; }
    public ushort Machine { get; init; }
    public bool Is64Bit { get; init; }
    public bool LittleEndian { get; init; }
    public byte OsAbi { get; init; }
    /// <summary>PT_INTERP, e.g. /usr/lib/ldqnx-64.so.2 for dynamically linked QNX 8.0 programs.</summary>
    public string? Interpreter { get; init; }
    public string? SoName { get; init; }
    public IReadOnlyList<string> Needed { get; init; } = Array.Empty<string>();
    public bool IsDynamic => Interpreter != null || Needed.Count > 0;

    public string MachineName => MachineNames.TryGetValue(Machine, out var n) ? n : $"machine {Machine}";

    public static readonly IReadOnlyDictionary<ushort, string> MachineNames = new Dictionary<ushort, string>
    {
        [3] = "x86 (32-bit)",
        [40] = "ARM (32-bit)",
        [62] = "x86_64",
        [183] = "AArch64",
        [243] = "RISC-V",
    };

    /// <summary>ELF e_machine expected for a mkifs [virtual=cpu] value.</summary>
    public static ushort? MachineForProcessor(string? processor) => processor?.ToLowerInvariant() switch
    {
        "aarch64le" or "aarch64" => 183,
        "x86_64" => 62,
        "armle-v7" or "armle" => 40,
        "x86" => 3,
        _ => null,
    };

    public static ElfInfo NotElf { get; } = new() { Kind = ElfKind.NotElf };
}

/// <summary>
/// Minimal, dependency-free ELF reader: header, PT_INTERP, and the dynamic section's
/// DT_NEEDED / DT_SONAME entries. Works on 32/64-bit, little/big endian files.
/// </summary>
public static class ElfReader
{
    private const uint PT_LOAD = 1, PT_DYNAMIC = 2, PT_INTERP = 3;
    private const long DT_NULL = 0, DT_NEEDED = 1, DT_STRTAB = 5, DT_SONAME = 14;

    public static ElfInfo Read(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            if (fs.Length < 52) return ElfInfo.NotElf;
            // Read the whole file only if small; otherwise read on demand.
            return Read(fs);
        }
        catch (IOException) { return ElfInfo.NotElf; }
        catch (UnauthorizedAccessException) { return ElfInfo.NotElf; }
    }

    public static ElfInfo Read(Stream s)
    {
        var ident = ReadAt(s, 0, 16);
        if (ident.Length < 16 || ident[0] != 0x7F || ident[1] != (byte)'E' || ident[2] != (byte)'L' || ident[3] != (byte)'F')
            return ElfInfo.NotElf;

        bool is64 = ident[4] == 2;
        bool le = ident[5] == 1;
        byte osabi = ident[7];
        var hdr = ReadAt(s, 0, is64 ? 64 : 52);
        if (hdr.Length < (is64 ? 64 : 52)) return ElfInfo.NotElf;

        ushort type = U16(hdr, 16, le);
        ushort machine = U16(hdr, 18, le);
        ulong phoff = is64 ? U64(hdr, 32, le) : U32(hdr, 28, le);
        ushort phentsize = U16(hdr, is64 ? 54 : 42, le);
        ushort phnum = U16(hdr, is64 ? 56 : 44, le);

        var kind = type switch { 1 => ElfKind.Relocatable, 2 => ElfKind.Executable, 3 => ElfKind.SharedObject, _ => ElfKind.Other };

        string? interp = null;
        var loads = new List<(ulong vaddr, ulong offset, ulong filesz)>();
        (ulong offset, ulong size)? dynamic = null;

        for (int i = 0; i < phnum && phentsize > 0; i++)
        {
            var ph = ReadAt(s, (long)phoff + (long)i * phentsize, phentsize);
            if (ph.Length < phentsize) break;
            uint ptype = U32(ph, 0, le);
            ulong off, vaddr, filesz;
            if (is64) { off = U64(ph, 8, le); vaddr = U64(ph, 16, le); filesz = U64(ph, 32, le); }
            else { off = U32(ph, 4, le); vaddr = U32(ph, 8, le); filesz = U32(ph, 16, le); }

            if (ptype == PT_INTERP)
                interp = ReadCString(ReadAt(s, (long)off, (int)Math.Min(filesz, 4096)), 0);
            else if (ptype == PT_LOAD)
                loads.Add((vaddr, off, filesz));
            else if (ptype == PT_DYNAMIC)
                dynamic = (off, filesz);
        }

        var needed = new List<string>();
        string? soname = null;
        if (dynamic is { } dyn && dyn.size > 0 && dyn.size < 1 << 20)
        {
            var d = ReadAt(s, (long)dyn.offset, (int)dyn.size);
            int entSize = is64 ? 16 : 8;
            var neededOffsets = new List<ulong>();
            ulong? sonameOff = null, strtabVaddr = null;
            for (int p = 0; p + entSize <= d.Length; p += entSize)
            {
                long tag = is64 ? (long)U64(d, p, le) : (int)U32(d, p, le);
                ulong val = is64 ? U64(d, p + 8, le) : U32(d, p + 4, le);
                if (tag == DT_NULL) break;
                if (tag == DT_NEEDED) neededOffsets.Add(val);
                else if (tag == DT_SONAME) sonameOff = val;
                else if (tag == DT_STRTAB) strtabVaddr = val;
            }
            if (strtabVaddr is { } sv)
            {
                // DT_STRTAB is a virtual address; map it back to a file offset through PT_LOAD.
                var seg = loads.FirstOrDefault(l => sv >= l.vaddr && sv < l.vaddr + l.filesz);
                if (seg.filesz > 0)
                {
                    long strOff = (long)(seg.offset + (sv - seg.vaddr));
                    string Str(ulong o) => ReadCString(ReadAt(s, strOff + (long)o, 512), 0);
                    foreach (var o in neededOffsets) needed.Add(Str(o));
                    if (sonameOff is { } so) soname = Str(so);
                }
            }
        }

        return new ElfInfo
        {
            Kind = kind,
            Machine = machine,
            Is64Bit = is64,
            LittleEndian = le,
            OsAbi = osabi,
            Interpreter = string.IsNullOrEmpty(interp) ? null : interp,
            SoName = string.IsNullOrEmpty(soname) ? null : soname,
            Needed = needed,
        };
    }

    private static byte[] ReadAt(Stream s, long offset, int count)
    {
        if (offset < 0 || offset >= s.Length || count <= 0) return Array.Empty<byte>();
        count = (int)Math.Min(count, s.Length - offset);
        var buf = new byte[count];
        s.Position = offset;
        int read = 0;
        while (read < count)
        {
            int n = s.Read(buf, read, count - read);
            if (n == 0) break;
            read += n;
        }
        return read == count ? buf : buf[..read];
    }

    private static string ReadCString(byte[] b, int start)
    {
        int end = Array.IndexOf(b, (byte)0, start);
        if (end < 0) end = b.Length;
        return Encoding.UTF8.GetString(b, start, end - start);
    }

    private static ushort U16(byte[] b, int o, bool le) =>
        le ? BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(o)) : BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(o));
    private static uint U32(byte[] b, int o, bool le) =>
        le ? BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(o)) : BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(o));
    private static ulong U64(byte[] b, int o, bool le) =>
        le ? BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(o)) : BinaryPrimitives.ReadUInt64BigEndian(b.AsSpan(o));
}
