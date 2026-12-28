<#
.SYNOPSIS
    逐关检查「魄罗商店」读取链路，定位「商店读取失败」到底卡在哪一步。

.DESCRIPTION
    按 LOL-GameAssistant 的真实读取顺序复刻整条链路：
      1. LCU 登录态：lockfile / 进程命令行 / 客户端日志
      2. 区服映射：/lol-rso-auth/v1/authorization -> currentPlatformId -> area
      3. 腾讯 Cookie Relay：/lol-tencent-cookie-relay/v1/tft-cookies
      4. RPCS 账号身份：wss://127.0.0.1:(30022 + lcuPort % 1000)
      5. 商城余额：welink.usertask.QueryLolCloudTicket
      6. 魄罗目录：goods.lol.judou.limit
      7. 系统代理对比：直连 vs 系统代理

    客户端进程通常是管理员权限启动的，请用管理员 PowerShell 运行本脚本，
    否则读不到进程路径和命令行，只能退回到客户端日志。

.PARAMETER SkipProxyCompare
    跳过第 7 步的系统代理对比。

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\check-poro-shop.ps1

.NOTES
    只读检查：不提交兑换、不写客户端数据。输出中的 uin/skey 已做遮罩。
#>
[CmdletBinding()]
param(
    [switch]$SkipProxyCompare
)

& (Join-Path $PSScriptRoot 'diagnostics/check-poro-shop.ps1') @PSBoundParameters
exit $LASTEXITCODE
