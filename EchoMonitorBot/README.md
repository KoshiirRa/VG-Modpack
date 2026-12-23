# EchoMonitorBot (.NET 8 Standalone Companion)

Zero-dependency C# / .NET 8 Discord companion bot for **EchoMonitor** (Vanguard Galaxy). Built with native `ClientWebSocket`, `HttpClient`, and `System.Text.Json` against Discord Gateway v10 + REST API v10 — publishes as a single-file, self-contained `EchoMonitorBot.exe` with no Python runtime or PyInstaller packaging.

## Features

- **Crash vs. Clean Shutdown Detection**: Listens to `{ECHOMONITOR_URL}/api/events` (SSE). Clean game exits (`event: shutdown`) post a neutral closed notice without triggering false crash alarms; unexpected disconnects lasting `OFFLINE_ALERT_SECONDS` post a red **Possible Crash** alert, followed by a green **Back Online** embed on reconnect.
- **Real-Time Interactive Alerts**:
  - **Stuck ECHO** (`DestroyedOrHostileStation` / `EmergencyWarpLoop`): `[Warp Safe Station]`, `[Abandon Mission]`, `[Reset ECHO]`, `[Dismiss]`.
  - **Empire Raid / Siege** (`EmpireRaidOrSiege`): `[Warp to Defend]`, `[Dismiss]`.
  - **Rare Loot & Ready Ship Blueprints**: Alerts on new `Exotic`/`Legendary` modules (`MIN_LOOT_ALERT_RARITY`) and ship blueprints reaching `canComplete: true`.
- **Slash Commands**: `/status`, `/fleet`, `/empire`, `/loot`, `/missions`, `/rule` *(powered by EchoEnhanced's BYO LLM Natural Language Rule Engine)*, `/shop` *(plan an EchoEnhanced shopping tour: route preview, then `[Confirm & Start Tour]` / `[Discard]`, and `[Abort Tour]` once running)*, `/craftplan` *(EchoEnhanced craft plan summary: shortages and totals; recipe and Forge autocomplete; `[Start order]` / `[Queue order]` when the plan has no shortages)*, `/craftorder` *(active or last craft order and the order queue, with `[Resume]` / `[Stop]`, `[Pause queue]` / `[Resume queue]` and `[Remove #n]`; pause, completion and queue alerts)*, `/recover`, `/reset_session`.
- **Periodic Session Digest**: Posts a compact progress summary every `DIGEST_INTERVAL_MINUTES` while in-game.

## Quick Setup (Auto-Launch with Vanguard Galaxy)

1. Create a Discord Bot in the [Discord Developer Portal](https://discord.com/developers/applications) (copy the Bot Token and invite it with `bot` + `applications.commands` scopes and `Send Messages` / `Embed Links` permissions).
2. Copy `EchoMonitorBot.exe` into your `BepInEx/plugins/EchoMonitor/` folder (right next to `EchoMonitor.dll`).
3. Copy `echomonitor_bot.example.json` to `echomonitor_bot.json` in the same folder and fill in `DISCORD_BOT_TOKEN`, `DISCORD_CHANNEL_ID`, and `DISCORD_ALLOWED_USER_IDS`.
4. In `BepInEx/config/EchoMonitor.cfg`, enable auto-launch:

```ini
[DiscordBot]
AutoLaunchBot = true
BotExePath =
```

When `BotExePath` is blank, EchoMonitor automatically launches `EchoMonitorBot.exe` from the same directory as `EchoMonitor.dll` (and skips launching if it is already running).

## Configuration

Settings are loaded in order (later sources override earlier ones). In each folder, `echomonitor_bot.json` is read first, then `.env`:
1. `$XDG_CONFIG_HOME/echomonitor-bot/` (or `~/.config/echomonitor-bot/`), on Linux/macOS only
2. The folder that holds the binary
3. The current working directory
4. Process environment variables

Keys are upper case with underscores, as in `echomonitor_bot.example.json`. Lists of user IDs are one comma-separated string.

| Key | Default | Description |
| :--- | :--- | :--- |
| `DISCORD_BOT_TOKEN` | *(required)* | Discord bot token |
| `DISCORD_CHANNEL_ID` | *(required)* | Target channel ID for alerts & digests |
| `DISCORD_ALLOWED_USER_IDS` | *(empty)* | Comma-separated Discord user IDs allowed to click recovery buttons / run `/recover` & `/reset_session` |
| `SIEGE_MENTION_USER_IDS` | *(empty)* | Optional comma-separated Discord user IDs to `@mention` on Empire Raid / Siege alerts |
| `ECHOMONITOR_URL` | `http://127.0.0.1:8778` | EchoMonitor HTTP server base URL |
| `ECHOMONITOR_TOKEN` | *(empty)* | EchoMonitor `AuthToken`, sent as a Bearer header. Needed when `RequireAuth = true` or `AllowRemote = true` |
| `OFFLINE_ALERT_SECONDS` | `30` | Seconds unreachable before firing a Crash/Offline alert |
| `DIGEST_INTERVAL_MINUTES` | `60` | Minutes between periodic session digests (`0` disables) |
| `MIN_LOOT_ALERT_RARITY` | `Exotic` | `Exotic`, `Legendary`, or `Off` |

## Build & Publish

```bash
# Windows (x64)
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true

# Linux (x64)
dotnet publish -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=true
```

## Linux / Steam Deck (Proton)

When running Vanguard Galaxy under Steam Proton, Proton shares the host network namespace, so a native Linux `EchoMonitorBot` connects directly to `http://127.0.0.1:8778`:

1. Set `AutoLaunchBot = false` in `BepInEx/config/EchoMonitor.cfg`.
2. Place the `linux-x64` `EchoMonitorBot` binary at `~/.local/bin/EchoMonitorBot` (`chmod +x ~/.local/bin/EchoMonitorBot`).
3. Put your `echomonitor_bot.json` in `~/.config/echomonitor-bot/echomonitor_bot.json`.
4. Optionally install the `systemd --user` unit from `echomonitor-bot.service.example`:
   ```bash
   mkdir -p ~/.config/systemd/user
   cp echomonitor-bot.service.example ~/.config/systemd/user/echomonitor-bot.service
   systemctl --user daemon-reload
   systemctl --user enable --now echomonitor-bot.service
   ```
