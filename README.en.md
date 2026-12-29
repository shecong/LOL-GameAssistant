<p align="center"><img src=".github/sc-icon.png" width="80" height="80" alt="LOL Game Assistant icon"></p>

<h1 align="center">LOL Game Assistant</h1>

<p align="center"><strong>Pick a build in champion select, check both teams in game, and review the match afterward.</strong></p>

<p align="center">
  <a href="README.md">简体中文</a> · English · <a href="README.zh-TW.md">繁體中文</a>
</p>

<p align="center">
  <a href="https://github.com/shecong/LOL-GameAssistant/releases/latest"><strong>Download for Windows</strong></a> ·
  <a href="docs/玩家使用指南.md">Player guide (Simplified Chinese)</a> ·
  <a href="CHANGELOG.md">Changelog (Simplified Chinese)</a> ·
  <a href="https://github.com/shecong/LOL-GameAssistant/issues">Report an issue</a>
</p>

---

LOL Game Assistant is a Windows desktop companion for League of Legends. Once you sign in to the League client, it follows you from champion select through the post-game screen. You can look up matches, compare builds, and check historical jungle routes without an AI key.

## Quick start

Choose one file from [GitHub Releases](https://github.com/shecong/LOL-GameAssistant/releases/latest) for your version of Windows.

| Windows | Installer | Portable ZIP |
| --- | --- | --- |
| 64-bit | `sc-assistant-setup-<version>-win-x64.exe` | `LOL-GameAssistant-win-x64.zip` |
| 32-bit | `sc-assistant-setup-<version>-win-x86.exe` | `LOL-GameAssistant-win-x86.zip` |

**Upgrading from an older version?** Choose the server or GitHub under **Downloads → App Updates**. Use the server for older releases that only have Chinese filenames.

1. Run the installer and open **sc助手** from the Start menu, or extract the entire portable ZIP and run `sc助手.exe`. See the [installation and sign-in guide](docs/玩家使用指南.md#start).
2. To switch the interface to English, open **设置 → 外观与窗口 → 界面语言** and choose **English**. Sign in to League and check your name and region on **Home**.
3. Open **Player Search → My Matches** for your own history, or enter a Riot ID such as `Name#Tag`. For fewer automatic actions, choose **Settings → Match Automation → Minimal**. Review skin settings separately under **Advanced Features**.

> [Pengu Visuals](docs/玩家使用指南.md#pengu-updates) ships separately from the assistant's executable, installer, and update packages. On first launch, both performance modes download the components from [stable Gitee releases](https://gitee.com/sc_c/PenguLoader/releases), verify their SHA-256 checksums, install them, and attempt activation. If installation fails, the assistant retries on the next launch.

> The screenshots show the Simplified Chinese interface offline, with fictional data. Some game icons may be blank. The settings shown are examples and may differ from the defaults. The links below open the [illustrated player guide](docs/玩家使用指南.md#navigation) in Simplified Chinese.

![Home showing the player profile, ranked stats, and recent matches](docs/screenshots/home.png)

## Champion select

| Feature | How to use it |
| --- | --- |
| [Queue, picks, and bans](docs/玩家使用指南.md#automation) | Set the ready-check delay and champion priorities in **Match Automation**. Choose hover-only mode to lock in manually. Check the post-game options before queueing again. |
| [Runes and items](docs/玩家使用指南.md#builds) | Compare builds or save one in **Recommendations → My Rune Presets**. Automatic setup is off by default. The ranked and ARAM presets enable it along with auto-accept. Check your active rune page before applying a build. |
| [Champion select and ARAM](docs/玩家使用指南.md#aram) | With Pengu, open builds beside the rune controls, hover an allied portrait for one second to see the whole team's stats, and spot your priorities on the ARAM bench. The companion window returns if Pengu is unavailable. In ARAM Mayhem, use the sidebar to scan all three cards. |

## During a game

In [Live Game](docs/玩家使用指南.md#live), switch between classic cards and a two-row roster. Double-click a player to open their match history. The assistant loads up to **100 recent matches per player**, showing the first available results as they arrive. It only shows identities the client makes available.

![Live Game with both teams’ recent performance and KDA](docs/screenshots/live.png)

- **Match overlay.** Enable **In-game Match Details** under **Settings → AI & Recommendations**. With the game in focus, hold the backtick key (usually below Esc) to see both teams. Release it to hide the panel.
- **[Jungle routes](docs/玩家使用指南.md#jungle).** In a supported Summoner’s Rift match, press **F10** to analyze the enemy jungler’s completed games. Press it again to hide the map. The map shows historical patterns only.
- **[KDA summaries](docs/玩家使用指南.md#kda) and [Quick Chat](docs/玩家使用指南.md#shout).** Check the chat audience before using shortcuts. When enabled, **F6–F8** send phrases and **F9** sends a KDA summary. Manual shortcuts work independently of automatic messages.
- **[AI advice](docs/玩家使用指南.md#ai).** For cloud advice, choose a provider and model, test and save the connection, then enable AI timeline advice. Open **Recommendations** to check the data behind each suggestion.

## Review a match

In [Player Search](docs/玩家使用指南.md#history), filter by mode, champion, or result. Click a match to expand it, switch among three comparison layouts, or open a separate window. Click the same row again to collapse it. **Export matches** retrieves up to 5,000 recent games regardless of the current filters.

![Player Search showing match history and the mode, champion, and result filters](docs/screenshots/history.png)

For a cross-region lookup, choose the region and enter the player’s PUUID. Ranked data, spectating, and replays are limited to the current region and depend on the client.

## Client tools and settings

| Feature | How to use it |
| --- | --- |
| [Rewards and Poro Shop](docs/玩家使用指南.md#rewards) | Open **Settings → Client Tools → Replays & Backups**. Scan for eligible rewards or select shop items. Check the quantities and total cost before redeeming. |
| [Friends, lounge, and parties](docs/玩家使用指南.md#social) | Refresh friend activity or join a recruitment listing in the lounge. A sign-up reserves a spot. Accept the party invitation in the client to join the lobby. |
| [Replays, backups, and profiles](docs/玩家使用指南.md#tools) | Open a replay from match details or **Downloads**. In **Client Tools**, save and preview a settings backup, update your profile, or check champion stats. |
| [Appearance and hotkeys](docs/玩家使用指南.md#window) | Change the assistant’s theme, language, opacity, background, and hold-to-show key under **Settings → Appearance & Window**. |
| [Pengu client visuals](docs/玩家使用指南.md#pengu-settings) | High performance checks for updates at startup. Power saver checks on demand. Confirm updates under **Downloads → Pengu Visuals**, then restart the League client to see badges, stats, and wallpapers. |
| [Updates and diagnostics](docs/玩家使用指南.md#maintenance) | Check for updates in **Downloads**. Enable diagnostics before reproducing a problem, then check the latest log entries. |
| [Network access](docs/玩家使用指南.md#traffic) | Review traffic by module. Turning monitoring off stops the counters and leaves access rules in place. |

### [Experimental features and account risk](docs/玩家使用指南.md#skins)

Check **Advanced Features** before your first game. In-game skin changes require Windows 11 or later and may already be enabled. Third-party skin changes can lead to account penalties and may stop working after game updates. They do not grant ownership of skins.

## Documentation and feedback

- [Full player guide](docs/玩家使用指南.md) · [Troubleshooting](docs/玩家使用指南.md#faq) · [Changelog](CHANGELOG.md) (Simplified Chinese)
- [Architecture notes (Simplified Chinese)](LOL-GameAssistant/ARCHITECTURE.md) · [SDK version](global.json) · [MIT License](LICENSE.txt)
- [GitHub Issues](https://github.com/shecong/LOL-GameAssistant/issues) · In-app QQ group link (1067459719)

When reporting a bug, include the assistant version, client region, and steps to reproduce. Redact personal information and sign-in credentials before sharing screenshots or logs.

This is an unofficial community project. It is not affiliated with Riot Games or Tencent.
