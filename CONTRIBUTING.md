# Contributing

This is a Windows-only C# 5 / .NET Framework 4.x project. Before opening a PR:

1. Build with `build.cmd`.
2. Run `bin\RouteSplit.exe --selftest selftest.txt` and ensure `FAIL=0`.
3. If you changed routing behavior, add or update a self-test in `src/SelfTest.cs`.
4. Do not commit `bin/`, `dist/`, `testdata/`, logs, `ipc.json`, real network
   configurations or screenshots containing personal/corporate network data.
5. Keep code compatible with C# 5 (no `async`, no string interpolation, no
   expression-bodied members, no `nameof`).

For security issues, follow [SECURITY.md](SECURITY.md) instead of opening a
public issue.

By contributing, you agree that your changes are licensed under the MIT License.
