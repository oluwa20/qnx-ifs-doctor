# Faisal's checklist: from this folder to a submitted entry

Deadline: **today, Dec 15, 8:00 PM Lagos** (2:00 PM ET). A saved draft is not a submission.
Aim to press Submit by **6:00 PM Lagos** so there's slack.

Do all of this on the **ZBook Power G9**. (This file is for you; delete it before pushing if you like.)

## A. QNX SDP 8.0 (start now, it downloads in the background)
1. Sign up for QNX Everywhere with your own account, then install QNX Software Center.
2. In QNX Software Center, install **QNX SDP 8.0** (default folder is `C:\Users\<you>\qnx800`).
3. Open Command Prompt and run `%USERPROFILE%\qnx800\qnxsdp-env.bat`, then `echo %QNX_TARGET%`.

## B. .NET and the tool (while SDP downloads)
1. Install the .NET 8 SDK if `dotnet --list-sdks` doesn't show 8.x.
2. Unzip `qnx-ifs-doctor.zip`, open a terminal in the folder:
   `dotnet test` should say **Passed: 23**.
3. `dotnet pack src/IfsDoctor -c Release -o nupkg`
   `dotnet tool install --global --add-source nupkg QnxIfsDoctor`

## C. Real run with QNX (needs A done)
In the Command Prompt where you ran `qnxsdp-env.bat`:
```
cd examples\hello-sensor
qcc -Vgcc_ntox86_64 -o hello-sensor hello-sensor.c -lm
qnx-ifs-doctor check broken.build
qnx-ifs-doctor check fixed.build
mkifs fixed.build hello-sensor.ifs
```
- If `fixed.build` still shows an error (for example your SDP names the startup program
  differently than `startup-x86`), follow its `fix:` line and re-run. Send me the output and
  I'll adjust the files.
- Copy the real output of `check broken.build` over the example block at the top of
  README.md, so the README shows your real paths and library names.

## D. GitHub (public repo)
1. Create a **public** repo, e.g. `qnx-ifs-doctor`, under github.com/oluwa20.
2. In the folder: `git init`, `git add .`, `git commit -m "IFS Doctor for QNX 8.0"`,
   `git branch -M main`, `git remote add origin <repo url>`, `git push -u origin main`.
3. Check the repo page shows **MIT License** in the About box on the right.

## E. Video (under 3 minutes)
Follow VIDEO_SCRIPT.md. Upload to YouTube as **Public**, then open the link logged out to be sure.

## F. Devpost
1. Open your draft on the QNX Global Hackathon page.
2. Paste from DEVPOST.md: name, elevator pitch, About the project, Built with.
3. Category: **Developer Tooling & Host Tools**. Add the repo link and the YouTube link.
4. Keep the sentence about pairing with Claude only if you're happy with it, and keep
   "checked the behaviour against QNX SDP 8.0 myself" only after step C works.
5. Answer any questions on the form yourself (eligibility, terms), then press **Submit**,
   not just Save, before 8:00 PM Lagos.
