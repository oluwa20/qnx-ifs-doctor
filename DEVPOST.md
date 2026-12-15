# Devpost submission text: IFS Doctor

Paste each section into the matching box on the Devpost form.

---

## Project name

IFS Doctor

## Elevator pitch (under 200 characters)

A .NET tool that reads a QNX 8.0 buildfile and its binaries, and tells you why the image won't boot before you build it: missing libraries, programs, linker paths and wrong-CPU binaries.

## Category

Developer Tooling & Host Tools

## Built with (tags)

qnx, qnx-sdp-8.0, mkifs, c#, .net, dotnet-8, elf, sarif, github-actions, c, qcc

## Try it out

- GitHub repository: (your public repo link)

---

## About the project

### Inspiration

On QNX the boot image is the whole system, and the buildfile decides what's in it. When the
buildfile is wrong you usually find out late. `mkifs` builds the image without complaint, you
boot it in QEMU or on a board, and it stops at "could not load library" or a program that isn't
there. Each try costs minutes in QEMU and a lot more on hardware.

I come from .NET and mobile development, and I'm used to tools that tell me about a missing
dependency before I run anything. When I started with QNX 8.0 I wanted the same thing for boot
images. All the information is already on the host: the buildfile says what goes in, and the
ELF binaries say what they need. Nobody was cross-checking the two.

### What it does

`qnx-ifs-doctor check my.build` reads a QNX 8.0 `mkifs` buildfile, finds every host file the
way `mkifs` does (current directory, `search=`, `MKIFS_PATH`, then `${QNX_TARGET}/<cpu>/...`),
opens each ELF binary and checks that the image can really boot:

- every program the `[+script]` section starts is in the image (IFS005)
- every shared library a program needs (`DT_NEEDED`) is in the image or on `LD_LIBRARY_PATH` (IFS003)
- the runtime linker path the binaries ask for (`PT_INTERP`, `/usr/lib/ldqnx-64.so.2`) exists, usually through `procmgr_symlink` (IFS004)
- every binary matches the image's CPU from `[virtual=cpu,...]` (IFS002)
- host files exist, and if not, where they do exist, often only under another CPU's directory (IFS001)
- no duplicate image paths, no links pointing at nothing, no unset `${VARIABLES}` (IFS006 to IFS008)
- libraries nothing links against, as notes, since they may be `dlopen`ed (IFS010)

Every finding has the buildfile line and a fix you can paste. It exits with code 1 on errors, so
it can stop a build script before `mkifs`, and it writes JSON, Markdown and SARIF 2.1.0, so the
same findings appear as annotations on the buildfile in GitHub pull requests.

It respects `mkifs`'s own `[autoso=add]`: if mkifs will add a library itself, the finding drops
to a note. IFS Doctor focuses on what mkifs doesn't check.

### How I built it

- **C# / .NET 10**, a single console app with no third-party runtime packages, packable as a
  .NET global tool, running on Windows, Linux and macOS.
- **Buildfile parser** (`src/IfsDoctor/Buildfile/BuildfileParser.cs`) written from the QNX 8.0
  buildfile documentation: sticky and per-line attributes, inline files, the bootstrap section
  (CPU, `PATH`, `LD_LIBRARY_PATH`, startup and `procnto`), the boot script with modifiers, `&`
  and the internal commands, `prefix` and `mount` placement, links and `${VAR}` expansion.
- **ELF reader** (`src/IfsDoctor/Elf/ElfInfo.cs`) that reads `e_machine`, `PT_INTERP` and the
  dynamic section's `DT_NEEDED` and `DT_SONAME`, mapping `DT_STRTAB` through `PT_LOAD`.
- **Image model and rules** (`src/IfsDoctor/Analysis/Analyzer.cs`): files, directories, links
  (including `procmgr_symlink` from the script and mkifs's SONAME autolinks), then ten rules.
- **Tests**: 23 xUnit tests that generate tiny synthetic ELF files, so the suite runs in CI on
  Windows, Linux and macOS without a QNX license. The real check is the walkthrough in
  `examples/hello-sensor`: a C program built with `qcc` from QNX SDP 8.0, a broken buildfile
  and a fixed one that `mkifs` builds.
- I pair-programmed with Claude as an AI assistant for the parser, ELF reader and tests.

### Challenges I ran into

- Matching `mkifs`'s behaviour closely enough to trust the results: where files land
  (`prefix`, `mount`, absolute names), which attributes stick to later lines, and that shared
  objects are stored under their SONAME with a link from the listed name.
- Telling "really missing" from "comes later": a program started after a filesystem driver may
  live on that filesystem, and drivers loaded with `dlopen()` never appear in `DT_NEEDED`. I chose
  to lower those cases to warnings and notes rather than raise false errors.
- Windows paths in `search=` (drive-letter colons look like separators).

### Accomplishments that I'm proud of

- One command turns a boot failure into three line-numbered fixes before the image is built.
- No QNX-specific runtime dependency: it reads the same files `mkifs` reads.
- SARIF output, so QNX image problems can show up in code review like any other lint.

### What I learned

How a QNX boot image is put together: the bootstrap, `procnto`, the boot script, `/proc/boot`,
and how the runtime linker is found through `procmgr_symlink`. And a lot about ELF dynamic
sections.

### What's next for IFS Doctor

- Read `dlopen` hints from driver configuration (io-sock, io-blk) to check modules too
- A VS Code extension that shows findings inline as you edit a buildfile
- Checks for the boot script order (a `waitfor` on a device whose driver starts later)
- A ready-made GitHub Action for teams building QNX images in CI
