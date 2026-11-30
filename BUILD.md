# Build

## Requirements

- Windows 10 / 11 x64.
- .NET Framework 4.x. The project uses the in-box compiler:
  `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`.
- No .NET SDK, NuGet packages, Node.js or internet access are required to build the EXE.
- The embedded web UI is plain HTML/CSS/JS and is embedded as resources by `build.cmd`.

## Build locally

From the repository root:

```bat
build.cmd
```

Output:

```text
bin\RouteSplit.exe
```

The build script:

- compiles all `src\*.cs` with C# 5 language level;
- targets x64 `winexe` (no console window);
- embeds `web\index.html`, `web\app.css`, `web\i18n.js`, `web\ui.js`, `web\pages.js`;
- embeds `assets\routesplit.ico` and `assets\app.manifest`.

## Self-test

```bat
bin\RouteSplit.exe --selftest selftest.txt
```

The self-test writes a report and returns a non-zero exit code on failure. It does not require administrator privileges for the core checks.

## CI

`.github/workflows/build.yml` runs on `windows-latest`:

1. `build.cmd`
2. `RouteSplit.exe --selftest selftest.txt`
3. uploads `bin\RouteSplit.exe` as a workflow artifact.

## Release

1. Update `src\Program.cs` and `src\AssemblyInfo.cs` versions.
2. Run `build.cmd`.
3. Run the self-test and, on a disposable test machine, a manual install/uninstall test.
4. Create a release archive containing:
   - `RouteSplit.exe`
   - `README.md`
   - `LICENSE`
   - `SHA256.txt`
5. Upload the EXE, archive and SHA256 to GitHub Releases.

Do not commit `bin/`, `dist/`, runtime data, logs or `ipc.json`.
