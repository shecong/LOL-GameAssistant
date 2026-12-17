<p align="center"><img src=".github/sc-icon.png" width="80" height="80" alt="LOL Game Assistant icon"></p>

<h1 align="center">LOL Game Assistant</h1>

<p align="center"><strong>Prepare runes in champ select, see match information in game, and review your games afterward.</strong></p>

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

LOL Game Assistant is a Windows desktop companion for League of Legends. It detects champ select, active games, and post-game screens after you sign into the client. You can use it just for match history or enable other features as needed. Basic history lookup and rune recommendations do not require AI setup.

## Quick start

1. Download the Windows package from [GitHub Releases](https://github.com/shecong/LOL-GameAssistant/releases), extract it completely, and run `sc助手.exe`.
2. Sign into the League client and wait for the assistant to connect. To check your games, open **Match History → My History** or search by **Name#Tag**.
3. To enable champ-select assistance, review **Settings → Match Automation**. You can configure pick/ban automation, chat shortcuts, overlays, and cloud AI separately.

## Key features

| Stage | What you can do |
| --- | --- |
| Champ select | See teammates’ recent form, set pick and ban priorities, hover a champion without locking in, and choose or apply rune and item presets. |
| In game | Switch between classic cards and a two-row roster; open match information with a configured shortcut. In ARAM: Mayhem, view augment information and scan the current choices. |
| Post-game | Filter history by mode, champion, or result. Click a row to expand it, then click the same row to collapse it. Open supported replays or record a practice goal. |
| More tools | Scan for client rewards, browse the Poro Shop, back up game settings, or find teammates in the lounge. |

> The live match page reads up to **100 recent matches per player** and shows the first available batch without waiting for the rest. It does not infer enemy identities hidden by the client during champ select. Cross-region lookup, replays, and rewards depend on client and release support.

## Optional setup

<details>
<summary>Client visuals (Pengu)</summary>

Manage the component under **Download Center → Pengu Visual Components**. For manual installation, use the [Gitee releases](https://gitee.com/sc_c/PenguLoader/releases). Restart the League client completely after enabling it. Basic match-history lookup does not depend on Pengu. See the [player guide (Simplified Chinese)](docs/玩家使用指南.md).

</details>

<details>
<summary>Experimental features and account risk</summary>

Experimental modules such as skin swapping are separate from regular tools and disabled by default. They do not grant skins to your account, can break after a game update, and third-party skin swapping may put your account at risk. Check the in-app status for your version before use.

</details>

## Documentation and feedback

- **Usage and troubleshooting:** [Full player guide](docs/玩家使用指南.md) · [Changelog](CHANGELOG.md), both in Simplified Chinese
- **Development:** [Architecture notes (Simplified Chinese)](LOL-GameAssistant/ARCHITECTURE.md) · [SDK version](global.json) · [MIT License](LICENSE.txt)
- **Feedback:** [GitHub Issues](https://github.com/shecong/LOL-GameAssistant/issues) · In-app QQ group link (1067459719)

When reporting a bug, include the assistant version, client region, and steps to reproduce. Redact personal information and sign-in credentials before sharing screenshots or logs.

This is an unofficial community project. It is not affiliated with Riot Games or Tencent.
