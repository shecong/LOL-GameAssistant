<p align="center"><img src=".github/sc-icon.png" width="80" height="80" alt="LOL 對局小助手圖示"></p>

<h1 align="center">LOL 對局小助手</h1>

<p align="center"><strong>選角配符文，對戰看資訊，賽後查戰績。</strong></p>

<p align="center">
  <a href="README.md">简体中文</a> · <a href="README.en.md">English</a> · 繁體中文
</p>

<p align="center">
  <a href="https://github.com/shecong/LOL-GameAssistant/releases/latest"><strong>下載 Windows 版</strong></a> ·
  <a href="docs/玩家使用指南.md">玩家指南（簡體中文）</a> ·
  <a href="CHANGELOG.md">更新紀錄（簡體中文）</a> ·
  <a href="https://github.com/shecong/LOL-GameAssistant/issues">回報問題</a>
</p>

---

適用於 Windows 的《英雄聯盟》桌面助手。登入遊戲客戶端後，助手會辨識選角、對戰和結算階段。你可以只查戰績，也能依需求啟用其他功能。一般戰績查詢和符文推薦不需要設定 AI。

## 快速上手

1. 從 [GitHub Releases](https://github.com/shecong/LOL-GameAssistant/releases) 下載 Windows 發行套件，完整解壓縮後執行 `sc助手.exe`。
2. 正常登入英雄聯盟客戶端，等候助手連線。只想查戰績？開啟 **戰績查詢 → 我的戰績**，或輸入 **名稱#標籤**。
3. 如果需要選角輔助，在 **設定 → 對局自動化** 調整。自動選禁、喊話、局內浮窗和雲端 AI 都能分開設定。

## 常用功能

| 階段 | 可以做什麼 |
| --- | --- |
| 選角 | 查看隊友近況；依優先順序選禁、只預選不鎖定；選擇或自動套用符文與裝備方案。 |
| 對戰 | 切換經典卡片或雙排全景，用已設定的快捷鍵查看雙方資訊；海克斯大亂鬥中可以看增幅資料和辨識結果。 |
| 賽後 | 按模式、英雄或勝負篩選；點擊一列展開詳情，再點同一列收合；依需求查看重播或記下練習目標。 |
| 其他工具 | 掃描客戶端獎勵、瀏覽普羅商店（介面顯示「魄羅商店」）、備份遊戲設定，或到休息室找隊友。 |

> 對局頁每名玩家最多讀取 **100 場**近期戰績，首批可用資料會先顯示。若選角時客戶端未公開對手身分，助手不會猜測名單。跨區查詢、重播及獎勵以實際客戶端與發行版本支援為準。

## 選用設定

<details>
<summary>客戶端視覺元件（Pengu）</summary>

在 **下載中心 → Pengu 視覺元件** 管理元件。若要手動安裝，可從 [Gitee 發行頁](https://gitee.com/sc_c/PenguLoader/releases) 取得。啟用後須完整重新啟動 LOL 客戶端。一般戰績查詢不需要此元件，詳見 [玩家指南（簡體中文）](docs/玩家使用指南.md)。

</details>

<details>
<summary>實驗性功能與帳號風險</summary>

遊戲換造型等實驗性模組獨立於一般工具，預設關閉。它不會替帳號解鎖造型，遊戲更新後可能不相容；使用第三方換造型工具也可能帶來帳號風險。使用前請查看目前版本的介面提示。

</details>

## 文件與回報

- **使用及疑難排解**：[完整玩家指南](docs/玩家使用指南.md) · [更新紀錄](CHANGELOG.md)，兩者為簡體中文
- **開發維護**：[架構說明（簡體中文）](LOL-GameAssistant/ARCHITECTURE.md) · [SDK 版本](global.json) · [MIT 授權](LICENSE.txt)
- **回報**：[GitHub Issues](https://github.com/shecong/LOL-GameAssistant/issues) · 軟體內 QQ 群入口（1067459719）

回報時請附上助手版本、伺服器區域與重現步驟。分享截圖或日誌前請遮蔽個人資料與登入憑證。

本專案為非官方社群工具，與 Riot Games 或騰訊無隸屬關係。
