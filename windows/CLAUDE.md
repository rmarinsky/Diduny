# CLAUDE.md: Diduny for Windows

Read `AGENTS.md` in this folder before you do work here. It is the full manual.

The most important rules:

1. `docs/windows-handoff/DECISIONS.md` is mandatory. If a decision stops your work, write a question to Roman.
2. Read the spec in `docs/windows-handoff/specs/` before you write code. No spec, no code.
3. The screenshots in `docs/windows-handoff/screenshots/` show the correct design. The Windows app has the same design, buttons and behavior as the Mac app. Only window behavior follows Windows (DECISIONS 11).
4. Shortcuts and timings come from `shared/shortcuts.json` (v4). The user can record a new key for each shortcut. Do not use system shortcuts.
5. Write pure Swift logic 1:1 again in C#. Write the Swift type name in a comment. Also write its tests in C#.
6. Contract tests use the fixtures in `shared/api/`. Each proxy request sends `X-App-Platform: windows`.
7. Do not log transcript text, selected text, clipboard text, file names, device names or URLs.
8. Give all UI text in English and Ukrainian.
9. Each task has a `step → verify` line, and the check must run.
10. Only CI signs and releases. Do not make `win-v*` tags manually. Do not push to `main`.
11. Do not change the Mac app in `Diduny/` from a Windows task.
12. If you are not sure, write a question to Roman. A question costs less than incorrect code.

Commands (from `windows/`):

```powershell
dotnet build Diduny.Win.sln -c Debug -p:Platform=x64
dotnet test Diduny.Win.sln -c Debug -p:Platform=x64
dotnet run --project src/Diduny.Win -c Debug -p:Platform=x64
```
