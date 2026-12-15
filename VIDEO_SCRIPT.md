# Demo video script (target 2:30, must stay under 3:00)

Record your screen on the ZBook (Xbox Game Bar: Win+Alt+R, or OBS). Use a terminal with a
large font (18 pt or more). No music unless it's royalty-free. Upload to YouTube as **Public**.

| Time | Show on screen | Say |
|---|---|---|
| 0:00–0:15 | Title slide or README top | "This is IFS Doctor, a host tool for QNX 8.0. It reads a QNX boot image buildfile and tells you why the image won't boot, before you build it." |
| 0:15–0:35 | `broken.build` open in an editor | "Here's a small image for an x86_64 target: bootstrap, boot script, file list. It starts a temperature sensor program I built with qcc. mkifs will build this, but it won't boot properly. Let's see why." |
| 0:35–0:50 | Terminal: `qcc -Vgcc_ntox86_64 -o hello-sensor hello-sensor.c -lm` | "The program is a real QNX 8.0 binary built with the SDP toolchain." |
| 0:50–1:25 | Terminal: `qnx-ifs-doctor check broken.build` | Read the three errors: "The script starts devc-pty, but it isn't in the image. The binaries ask for the runtime linker at /usr/lib/ldqnx-64.so.2 and nothing provides it. And hello-sensor needs libm, which is missing. Each one has the line and the fix." |
| 1:25–1:40 | `qnx-ifs-doctor explain IFS004` | "If you want the reasoning, explain prints it." |
| 1:40–2:00 | Editor: apply the three fixes (or open `fixed.build`) | "Three small edits: the procmgr_symlink, libm, and devc-pty." |
| 2:00–2:15 | `qnx-ifs-doctor check fixed.build` then `mkifs fixed.build hello-sensor.ifs` | "Clean. And mkifs builds the image." |
| 2:15–2:30 | `--sarif` command and the README CI section | "It exits with code 1 on errors and writes SARIF, so the same checks can run in CI and show up in pull requests. It's open source, MIT, link below." |

If you get QEMU running, an optional extra (only if there's time): boot `hello-sensor.ifs` in
QEMU and show the sensor readings. Don't let this push the video past 3:00.
