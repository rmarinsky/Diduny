# P7 notes: CLI writer spike (Q61)

Spec 12 sections 11.2 and 14.6. Date: 2026-12-07. Machine: Windows 11 Pro 10.0.26200.

Scope: check if each CLI is installed and if the Mac lockdown flags (`Diduny/Core/Notes/NotesWriters.swift:304-342`) are in its `--help` on Windows. No prompt, transcript or other user data was sent to a CLI. Only `--help` and `--version` ran.

## Result

| CLI | Installed | How it is installed | Mac lockdown flags in `--help` | Shown in the app |
|---|---|---|---|---|
| Claude Code | yes, 2.1.337 | native `claude.exe` (`%USERPROFILE%\.local\bin`), not an npm `.cmd` shim | all present: `-p`, `--output-format`, `--json-schema`, `--model`, `--tools` (`""` = no tools), `--disable-slash-commands`, `--strict-mcp-config`, `--permission-mode` (choices include `dontAsk`), `--settings` (file or JSON), `--no-session-persistence` | "Not available on Windows yet." |
| Codex | no | | not checked | "Not available on Windows yet." |
| Gemini CLI | no | | not checked | "Not available on Windows yet." |

## What is not proven

- A flag in `--help` does not prove that the lockdown holds. Proof needs a real run (`-p` with a prompt on stdin) that tries to use a tool, and that is out of scope for this spike (no prompts to CLIs).
- Stdin: not checked that each CLI reads the prompt from stdin on Windows.
- The spec assumes an npm `.cmd` shim resolved to `node.exe <script>`. The Claude Code native installer gives a real `.exe`, so the shim path is needed only for npm installs.
- Codex `exec --ephemeral -s read-only --config features...`, Gemini `--approval-mode default`, `-e none`, `--allowed-mcp-server-names`, `-o json` and `GEMINI_CLI_SYSTEM_SETTINGS_PATH`: not checked (not installed).

## Decision in the code

OPEN-QUESTION Q61: all three CLI rows show "Not available on Windows yet." and are disabled. `NotesService.MakeWriter` throws `NotAvailableOnWindows` for a CLI kind. The pure parsing (`NotesCli.ParseClaude`, `ParseGemini`, `ParseClaudeModels`, `CodexLockdown`, `ShortVersion`) is ported and tested, so a later task can add the runner. Next step proposal: one test run of Claude Code with a harmless fixed prompt that asks it to list a folder, in an empty temp folder, to prove that `--tools ""` blocks the tool. This needs Roman's approval.

## Local servers on this machine

- Ollama: not installed, so the manual Ollama run (spec 14.6) did not happen.
- LM Studio: the `lms` CLI is installed. No notes run was made against it (not in this task's scope).
