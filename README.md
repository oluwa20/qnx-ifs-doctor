# IFS Doctor

**Catch a broken QNX 8.0 boot image before you build it, flash it or wait for it to boot.**

`qnx-ifs-doctor` is a .NET 10 command-line tool for Windows, Linux and macOS. It reads a QNX
`mkifs` buildfile, finds every file on the host the way `mkifs` does, opens each ELF binary,
and checks that the image will actually boot: every program the boot script starts is in the
image, every shared library those programs need is there, the runtime linker path exists, and
every binary is built for the image's CPU. Each problem comes with the line number and a fix
you can paste.

*Illustrative output: paths, library names and counts will differ with your QNX SDP install.*

```
$ qnx-ifs-doctor check broken.build
IFS Doctor  broken.build  ·  CPU x86_64  ·  5 files

error   IFS005  broken.build:14  The boot script starts devc-pty, but it isn't in the image, so boot stops here.
          14 |     devc-pty &
        fix: Add this line to the file list:  devc-pty    (found at .../target/qnx/x86_64/sbin/devc-pty)

error   IFS004  broken.build:21  ksh needs the dynamic linker at /usr/lib/ldqnx-64.so.2, but nothing in the image provides that path.
        fix: Add to the [+script] section:  procmgr_symlink ../../proc/boot/libc.so /usr/lib/ldqnx-64.so.2

error   IFS003  broken.build:22  hello-sensor needs libm.so.3, which isn't in the image or on a library path
                                 (it is started by the boot script, so boot will fail here).
        fix: Add this line to the file list:  libm.so.3    (found at .../target/qnx/x86_64/lib/libm.so.3)

3 error(s), 0 warning(s), 0 note(s). This image will not build or will not boot cleanly.
```

## Why

On QNX, the boot image is the system. When a buildfile is wrong, you often find out late:
`mkifs` builds the image happily, you copy it to the board or start QEMU, and the boot stops
at `ldd:FATAL: Could not load library` or a program that "doesn't exist". Each round trip
costs minutes on QEMU and much more on real hardware.

Most of these mistakes can be seen on the host, before the build, if you read the binaries:

| Rule | What it catches | Default |
|---|---|---|
| IFS001 | A host file `mkifs` won't find, and where it does exist (often: only for another CPU) | error |
| IFS002 | A binary built for a different CPU than `[virtual=cpu,...]` | error |
| IFS003 | A shared library a program needs (`DT_NEEDED`) that isn't in the image or on `LD_LIBRARY_PATH` | error for boot programs |
| IFS004 | No path for the runtime linker the binaries ask for (`PT_INTERP`, e.g. `/usr/lib/ldqnx-64.so.2`) | error |
| IFS005 | A program the `[+script]` section starts that isn't in the image | error |
| IFS006 | Two lines writing the same image path | warning |
| IFS007 | A `[type=link]` or `procmgr_symlink` pointing at nothing | warning |
| IFS008 | Buildfile syntax problems and unset `${VARIABLES}` | error |
| IFS009 | No bootstrap section | note |
| IFS010 | A library nothing links against (it may be `dlopen`ed, so it's only a note) | note |

`mkifs` itself can add missing libraries with `[autoso=add]`. IFS Doctor respects that
(missing libraries for those entries become notes), and adds the checks `mkifs` doesn't do:
boot-script programs, the runtime linker path, CPU mismatches, dangling links and duplicates.

Run `qnx-ifs-doctor explain IFS003` for the reasoning behind any rule.

## Install and run

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download) and QNX SDP 8.0 (free for
non-commercial use through QNX Everywhere).

```bash
git clone <this repo>
cd qnx-ifs-doctor
dotnet build -c Release
dotnet test                     # 23 tests, no QNX install needed (they use synthetic ELF files)

# Set up the QNX environment so QNX_TARGET is set:
#   Windows:  C:\Users\<you>\qnx800\qnxsdp-env.bat
#   Linux:    source ~/qnx800/qnxsdp-env.sh
dotnet run --project src/IfsDoctor -- check path/to/your.build
```

Or install it as a .NET global tool:

```bash
dotnet pack src/IfsDoctor -c Release -o nupkg
dotnet tool install --global --add-source nupkg QnxIfsDoctor
qnx-ifs-doctor check your.build
```

### Options

```
qnx-ifs-doctor check <buildfile> [options]
  --qnx-target <dir>     QNX target tree (default: $QNX_TARGET)
  --cpu <cpu>            CPU to check against (default: from [virtual=cpu,...])
  --search <dir>         Extra host directory to search (repeatable)
  --cwd <dir>            Directory mkifs would run in (default: current directory)
  --json <file|->        JSON report (files, ELF details, findings)
  --sarif <file>         SARIF 2.1.0 report for GitHub code scanning and IDEs
  --markdown <file>      Markdown report
  --no-unused            Skip IFS010 notes
  --warnings-as-errors   Exit 1 on warnings too
```

Exit code is 1 when there are errors, so it can gate a CI job before `mkifs` runs.

## Walkthrough with QNX SDP 8.0

[`examples/hello-sensor`](examples/hello-sensor) has a small QNX program and two buildfiles:
`broken.build` (three mistakes) and `fixed.build`. The full step-by-step is in
[`docs/TUTORIAL.md`](docs/TUTORIAL.md).

- QNX version: QNX SDP 8.0
- Target: x86_64 image (the kind QEMU runs); `aarch64le` images (Raspberry Pi, QEMU `virt`) work the same way
- Toolchain: `qcc -Vgcc_ntox86_64` from QNX SDP 8.0, and `mkifs` from the same SDP
- Host: Windows, Linux or macOS with the .NET 10 SDK

```bash
cd examples/hello-sensor
qcc -Vgcc_ntox86_64 -o hello-sensor hello-sensor.c -lm   # real QNX binary
qnx-ifs-doctor check broken.build                        # 3 errors, each with a fix
qnx-ifs-doctor check fixed.build                         # clean
mkifs fixed.build hello-sensor.ifs                       # builds
```

## How it works (where to look in the code)

- **Buildfile parser**: [`src/IfsDoctor/Buildfile/BuildfileParser.cs`](src/IfsDoctor/Buildfile/BuildfileParser.cs).
  Implements the QNX 8.0 buildfile rules: sticky vs per-line `[attributes]`, inline files in `{ }`,
  the `[virtual=cpu,...]` bootstrap (CPU, `PATH`, `LD_LIBRARY_PATH`, `startup-*`, `procnto-*`),
  the `[+script]` section (modifiers, `&`, and the internal commands `procmgr_symlink`, `reopen`,
  `waitfor`, `display_msg`), `prefix`/`mount` placement, `type=link`, quoted names and `${VAR}`.
- **Host lookup like mkifs**: [`src/IfsDoctor/Analysis/HostResolver.cs`](src/IfsDoctor/Analysis/HostResolver.cs).
  Absolute path, then the working directory, then `search=` or `MKIFS_PATH` plus
  `${QNX_TARGET}/${CPU}/{sbin,usr/sbin,boot/sys,bin,usr/bin,lib,lib/dll,usr/lib}`. Handles
  Windows drive letters in search paths.
- **ELF reader**: [`src/IfsDoctor/Elf/ElfInfo.cs`](src/IfsDoctor/Elf/ElfInfo.cs). No dependencies.
  Reads `e_machine`, `PT_INTERP`, and `DT_NEEDED`/`DT_SONAME` from the dynamic section,
  mapping `DT_STRTAB` back to a file offset through `PT_LOAD`.
- **Checks**: [`src/IfsDoctor/Analysis/Analyzer.cs`](src/IfsDoctor/Analysis/Analyzer.cs). Builds a
  model of the image (files, directories, links including `procmgr_symlink`, and mkifs's
  autolink of `SONAME` names), then runs the rules. Missing libraries are errors for programs
  the boot script starts and warnings for the rest; a program started after a filesystem
  driver (`devb-*`, `fs-*`, `mount`) is only a warning, since it may come from that filesystem.
- **Reports**: [`src/IfsDoctor/Reporting/Reporters.cs`](src/IfsDoctor/Reporting/Reporters.cs). Console, JSON,
  SARIF 2.1.0 and Markdown.

## Use in CI

With QNX SDP on a self-hosted runner, upload SARIF so problems show as annotations on the
buildfile in pull requests:

```yaml
- run: qnx-ifs-doctor check images/board.build --sarif ifs.sarif
- uses: github/codeql-action/upload-sarif@v3
  if: always()
  with:
    sarif_file: ifs.sarif
```

## Limits

- It reads files; it doesn't run `mkifs`. Anything a buildfile does that the parser doesn't
  model (for example `[+compress]` details or `[code=]/[data=]` placement) is passed over, not
  checked.
- Libraries loaded with `dlopen()` (drivers, `io-blk`/`io-sock` modules) can't be seen in
  `DT_NEEDED`, so IFS Doctor never calls them missing and only notes unused ones.
- Programs that come from a filesystem mounted at boot (a QNX6 partition, say) are outside the
  image; IFS Doctor lowers those to warnings when a filesystem driver starts first.
- The default search directories follow the mkifs documentation for QNX 8.0; use `--search`
  or `MKIFS_PATH` if your BSP keeps files elsewhere.

## License

MIT. See [LICENSE](LICENSE).
