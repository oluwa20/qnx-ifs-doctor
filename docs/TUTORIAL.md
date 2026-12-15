# Tutorial: find a broken QNX 8.0 boot image before you boot it

In this tutorial you build a small QNX 8.0 program, put it in a boot image, and use
IFS Doctor to find three mistakes in the buildfile that would otherwise only show up when
the image boots. It takes about 20 minutes once QNX SDP 8.0 is installed.

You'll learn:

- how a QNX buildfile decides what goes into the image (and where on the host it comes from)
- why a dynamically linked QNX program needs its libraries **and** the runtime linker path
- how to check all of that on your host in one command

## 1. What you need

- QNX SDP 8.0, installed through QNX Software Center (free for non-commercial use with a
  QNX Everywhere account)
- The .NET 10 SDK
- This repository

Open a terminal and set up the QNX environment, so `qcc`, `mkifs` and `QNX_TARGET` are available:

```bat
:: Windows (Command Prompt)
%USERPROFILE%\qnx800\qnxsdp-env.bat
```

```bash
# Linux
source ~/qnx800/qnxsdp-env.sh
```

Check it worked: `echo %QNX_TARGET%` (Windows) or `echo $QNX_TARGET` (Linux) should print a
path ending in `target/qnx`.

## 2. Build IFS Doctor

```bash
dotnet build -c Release
dotnet pack src/IfsDoctor -c Release -o nupkg
dotnet tool install --global --add-source nupkg QnxIfsDoctor
qnx-ifs-doctor --version
```

## 3. Build the example program for QNX

`examples/hello-sensor/hello-sensor.c` pretends to be a temperature sensor and prints a
reading each second. It uses `sin()` and `sqrt()`, so it links against libm as well as libc.

```bash
cd examples/hello-sensor
qcc -Vgcc_ntox86_64 -o hello-sensor hello-sensor.c -lm
```

You now have a real QNX x86_64 executable on your host.

## 4. Read the broken buildfile

Open `broken.build`. A buildfile has three parts:

1. **Bootstrap** (`[virtual=x86_64,multiboot] .bootstrap = { ... }`): the CPU, the startup
   program, and `procnto`, the QNX kernel and process manager. `PATH` and `LD_LIBRARY_PATH`
   set here are what boot programs see.
2. **Boot script** (`[+script] .script = { ... }`): commands run once the kernel is up, like a
   tiny shell script. `&` runs a program in the background.
3. **File list**: everything else that goes into the image. A bare name like `ksh` is looked
   up on the host under `${QNX_TARGET}/x86_64/...` and lands in `/proc/boot/ksh` in the image.

It looks fine. `mkifs` will even build it. Now ask IFS Doctor:

## 5. Run IFS Doctor

```bash
qnx-ifs-doctor check broken.build
```

You get three errors, each pointing at a line:

- **IFS005**: the script starts `devc-pty`, but `devc-pty` isn't in the file list. On the target,
  the boot script would stop there.
- **IFS004**: `ksh` and `hello-sensor` are dynamically linked. Their ELF header asks for the runtime
  linker at `/usr/lib/ldqnx-64.so.2` (`PT_INTERP`). Nothing in the image provides that path.
  In QNX the runtime linker lives in `libc.so`, so the usual fix is a `procmgr_symlink` in the
  boot script.
- **IFS003**: `hello-sensor` needs libm (its `DT_NEEDED` list says so), and libm isn't in the image.
  Because the boot script starts `hello-sensor`, IFS Doctor marks this as an error rather than
  a warning.

Each error has a `fix:` line. Want the reasoning? Run `qnx-ifs-doctor explain IFS004`.

## 6. Fix it

Apply the three fixes (or open `fixed.build`, which has them, with comments):

```text
[+script] .script = {
    procmgr_symlink ../../proc/boot/libc.so /usr/lib/ldqnx-64.so.2   # fix for IFS004
    ...
}
libc.so
libm.so          # fix for IFS003
devc-pty         # fix for IFS005
ksh
hello-sensor
```

Run it again:

```bash
qnx-ifs-doctor check fixed.build
```

No problems found. Now build the image for real:

```bash
mkifs fixed.build hello-sensor.ifs
```

## 7. Keep it from coming back

Run IFS Doctor wherever you build images. It exits with code 1 on errors, so a build script
can stop before `mkifs`:

```bash
qnx-ifs-doctor check fixed.build && mkifs fixed.build hello-sensor.ifs
```

In GitHub Actions, `--sarif ifs.sarif` plus `github/codeql-action/upload-sarif` shows each
problem as an annotation on the buildfile line in the pull request.

## What to try next

- Point it at a BSP buildfile from QNX Software Center (`--cpu aarch64le` for a Raspberry Pi image).
- Put an x86_64 binary into an aarch64le image and watch IFS002 catch it.
- Add `[autoso=add]` to `hello-sensor` and see IFS003 turn into a note: mkifs will add libm itself.
