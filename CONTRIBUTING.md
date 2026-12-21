# Contributing to RDPlex

Thanks for helping. RDPlex is maintained by one person, so small, focused changes are the easiest to review and merge.

## Before you start

- **Bugs and ideas:** open an issue with the [bug or feature form](https://github.com/behnamfaghih/RDPlex/issues/new/choose). Search the existing issues first.
- **Something to work on:** issues labelled [good first issue](https://github.com/behnamfaghih/RDPlex/labels/good%20first%20issue) are small and explain where to start. Say in the issue that you're taking it.
- **Bigger changes:** open an issue first so we agree on the approach before you write code.
- **Security problems:** never in a public issue. See [SECURITY.md](SECURITY.md).

Some things RDPlex won't take, whatever the quality of the code ([scope](docs/PRODUCT-VISION.md#scope) and [non-negotiable constraints](docs/PRODUCT-VISION.md#non-negotiable-constraints)):

- protocols other than Windows Remote Desktop (RDP);
- storing, showing or asking for passwords (Windows owns the sign-in);
- telemetry, accounts or a required cloud service;
- a new third-party runtime dependency, or a new third-party build or test dependency (no NuGet packages for the app or the checks).

## Build and run

You need 64-bit Windows 10 (version 2004 or later) or Windows 11, the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and Windows' built-in Remote Desktop client. In PowerShell, from the repository root:

```powershell
dotnet restore .\RDPlex.sln --locked-mode
dotnet build .\RDPlex.sln -c Debug --no-restore
dotnet run --project .\src\RDPlex\RDPlex.csproj -- --demo
```

The build must finish with **0 warnings** in Debug and Release. A pull request that adds a warning isn't merged.

`--demo` opens fictional connections in a temporary folder. Without it, a build from source uses the same data folder as an installed RDPlex (`%LOCALAPPDATA%\RDCM`), so use the demo, or **Back up workspace** first, while you develop. For the same reason, a source build started while an installed RDPlex is open hands over to that window instead of opening its own; the demo runs alongside it.

Building the installer and the release process are in [Install, upgrade and build](docs/INSTALL.md#build-and-run-from-source).

## Run the checks

RDPlex's checks are a plain console program, not a unit test framework. Build, then run its executable directly so that Windows applies per-monitor DPI to it:

```powershell
dotnet build .\RDPlex.sln -c Release --no-restore
.\tests\RDPlex.Tests\bin\Release\net10.0-windows\RDPlex.Tests.exe
```

- It ends with `Passed N RDPlex checks` and exits with a non-zero code if any check fails. Run it in Debug and Release before opening a pull request.
- It opens real RDPlex windows for about three minutes. Don't type or click while it runs.
- It never contacts an RDP host and never touches your own data: each check works in a folder under `%TEMP%`.
- Two checks run only when your monitors use different display scales, so a single-monitor PC reports two fewer.
- While you work, `$env:RDCM_CHECKS_MATCHING = 'import'` runs only the checks whose names contain that text. Clear it (`Remove-Item Env:RDCM_CHECKS_MATCHING`) before the full run.

The live labs (real RDP sessions, RD Gateway, installer upgrades, High Contrast, display scale) run on GitHub-hosted runners in CI.

## Writing checks

- Each `tests/RDPlex.Tests/*Checks.cs` file has a `RunAll(Action<string, Action> run)` that registers its checks as `run("what it checks", () => { ... })`. Add yours to the matching file; a check fails by throwing, usually through the file's own `Require(condition, "what went wrong")` helper. A new file needs its `RunAll(Run)` call in `Program.cs`.
- Write the failing check first where you can, and make sure it fails for the right reason.
- Use **fictional data only**: names you invent, hosts under `example.com`, `example.net` or `.test`, and addresses from `192.0.2.0/24`, `198.51.100.0/24` or `203.0.113.0/24`. Never real hosts, accounts or passwords, even in a fixture.

## Code style

- Match the code around your change. Please don't run `dotnet format` on the repository: it reformats files you didn't touch.
- The app is in `src/RDPlex`, one folder per area ([source layout](docs/ARCHITECTURE.md#source-layout)), and `MainWindow` is split into partial files by area. Put a new file in its area's folder. Keep changes small, and don't move or split files only because they're long.
- Saved files stay readable by older and newer versions ([TD-01](docs/TECHNICAL-DECISIONS.md)). Passwords and other secrets never reach saved files, logs or **Copy details** (see `DiagnosticRedactor` and `RdpDiagnosticReport`).
- New UI works with the keyboard alone, has names for screen readers, and follows High Contrast and display scaling ([ACCESSIBILITY.md](docs/ACCESSIBILITY.md)). Messages say what happened and what to do next.

## Commits

- Write one short sentence in the imperative, without a type prefix, for example `Explain a refused RD Gateway in the failed tab`. Add a body after a blank line if the reason isn't obvious.
- Don't add co-author or AI attribution trailers (`Co-authored-by:` and similar). A required check refuses Copilot attribution in commits. Whatever tools you use, you're the author and answer for the change.
- No sign-off line is needed.

## Pull requests

- Branch from `main` and keep one change per pull request.
- Fill in the template: **Summary** (what and why) and **Verification** (what you ran and where, and what you couldn't check).
- Two checks must pass before a merge: **Windows build and validation (MSI candidate only)**, which builds RDPlex in Release, runs every check on a hosted runner and builds the MSI, and **check-copilot-attribution**. Other workflows run when the files they cover change. Run the Debug build and checks yourself.
- If your change alters something the README describes or a screenshot shows, update README.md in the same pull request. Screenshots come only from the screenshot workflow (`rdcm-screenshots.yml`) with the demo data; mention it in the pull request and the maintainer can run it.

## Licence and conduct

By contributing, you agree that your contribution is licensed under the [MIT License](LICENSE), like the rest of RDPlex. Please follow the [code of conduct](CODE_OF_CONDUCT.md) in issues, pull requests and reviews.
