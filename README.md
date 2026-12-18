# sbx-voice

Claude Code `/voice` in [Docker Sandboxes](https://docs.docker.com/ai/sandboxes/) (`sbx`) on **Windows**.

A sandbox is a Linux microVM without a sound card, and audio pass-through is not on Docker's roadmap
([docker/sbx-releases#66](https://github.com/docker/sbx-releases/issues/66)). Without a sound card, Claude Code records
with `arecord`. sbx-voice puts a small `arecord` stand-in into the sandbox that fetches the audio from a tiny server
on your PC.

```text
Sandbox                                          Windows
Claude Code ── runs ──> arecord (stand-in) ── TCP ──> sbx-voiced ── winmm ──> microphone
                        ~/.local/bin                  127.0.0.1:47130
```

## Install and use

```powershell
winget install sbx-voice
```

```powershell
sbx-voice enable claude-myproject
```

Without a name, `enable` takes the sandbox whose workspace is the current folder; `--all` takes every sandbox. Then, in
Claude Code inside the sandbox (restart it if it was running): `/voice`, hold **Space** while speaking.

The first `enable` also registers the server for your sign-in and starts it. There is nothing else to run.

| Command | What it does |
|---|---|
| `sbx-voice enable [SANDBOX...] [--all]` | installs the stand-in, writes token and address, turns on `voiceEnabled`, allows `localhost:47130` for this sandbox only |
| `sbx-voice disable [SANDBOX...] [--all]` | removes all of that again |
| `sbx-voice check` | server, autostart, microphone and every enabled sandbox at a glance |
| `sbx-voice devices` / `device <N\|name\|default>` | list and choose a fixed microphone, e.g. `sbx-voice device Mikrofonarray`. It is kept by name; if it is not connected, the Windows default input is used |
| `sbx-voice start` / `stop` / `restart` | control the background server |
| `sbx-voice autostart on\|off` | start the server at sign-in (on after the first `enable`) |
| `sbx-voice serve` | run the server in the console, for troubleshooting |
| `sbx-voice uninstall` | disable all sandboxes, stop the server, remove autostart and settings |

New sandboxes: run `sbx-voice enable` once for each. Existing sandboxes need no restart.

## Remove

```powershell
sbx-voice uninstall
```

```powershell
winget uninstall sbx-voice
```

Run `sbx-voice uninstall` first: it stops the server (otherwise its file is in use) and removes the autostart entry.
Before `winget upgrade`, run `sbx-voice stop`, afterwards `sbx-voice start`.

## How it works

- **sbx-voice.exe** (command line) and **sbx-voiced.exe** (server, no window), both Native AOT, about 2.5 MB each, no
  .NET runtime needed. The server uses about 5 MB of memory and no CPU while idle.
- The server listens on `127.0.0.1:47130` only. The microphone is open only while Claude Code records (while you hold
  Space). Each request needs a random token.
- Autostart is a per-user entry under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` (no admin rights; the server
  runs in your session, so Windows' microphone consent for desktop apps applies).
- Settings, token and log: `%USERPROFILE%\.config\sbx-voice\` (`config`, `mic-token`, `sbx-voiced.log`).
- In the sandbox: `~/.local/bin/arecord` (Python 3, standard library only), `~/.config/sbx-voice/conf`, `voiceEnabled`
  and `voice.mode=hold` in `~/.claude/settings.json` (other keys are kept).
- `sbx-voice` only uses `sbx ls/exec/stop/policy`. No kit is needed: kits can only be added when a sandbox is created,
  `enable` works on existing ones too.

## Troubleshooting

| Symptom | Cause and fix |
|---|---|
| `check` shows "no answer from sbx-voiced" for a sandbox | Server not running or token changed: `sbx-voice start`, then `sbx-voice enable <sandbox>` |
| `/voice` asks for SoX or finds no recording device | Sandbox not enabled (new sandbox), or a new Claude Code version no longer falls back to `arecord` |
| Log says `silence only` | Microphone muted, wrong device (`sbx-voice devices`) or blocked in Settings > Privacy & security > Microphone |
| Log says `Port 47130 not available` | Another program uses the port; set `port=` in `%USERPROFILE%\.config\sbx-voice\config`, then `restart` and `enable` again |

Inside a sandbox, `arecord --ping` checks the connection from there.

## Limits

- Windows only for now (x64, Windows 11 like sbx). sbx itself also runs on macOS and Linux; the sandbox side would be
  the same there, only the recording part differs.
- Claude Code's fallback to `arecord` is not documented (tested with Claude Code 2.1.352, sbx 0.56). An update may change
  it without notice.
- While the server runs, any process in an enabled sandbox can open the microphone, the agent included. The token keeps
  out other programs and sandboxes that are not enabled.

## Build

Needs the .NET 10 SDK and Visual Studio's "Desktop development with C++" (Native AOT linker).

```powershell
./build.ps1
```

Creates `dist/sbx-voice-<version>-win-x64.zip`. Debug run without AOT:
`dotnet run --project src/SbxVoice -- check`. `SBX_VOICE_HOME` points settings, token and log to another folder.

## Publishing

1. Push to GitHub, tag `v0.1.0`: the workflow builds the zip and creates the release.
2. The first winget version (0.1.0) was submitted by hand from `winget/`: [microsoft/winget-pkgs#510331](https://github.com/microsoft/winget-pkgs/pull/510331).
3. After it is merged: repository variables `WINGET_ENABLED=true`, `WINGET_IDENTIFIER=piebeach.SbxVoice` and the
   secret `WINGET_TOKEN` (classic PAT, `public_repo`). From then on every tag updates winget.

## Credits

Idea and protocol from [mellanslag-de/sandbox-mic-bridge](https://github.com/mellanslag-de/sandbox-mic-bridge) (MIT,
macOS). sbx-voice adds the Windows host and the setup command.

## License

MIT
