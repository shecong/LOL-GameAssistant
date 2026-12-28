#requires -Version 5.1
<#
.SYNOPSIS
将现有游戏 API 与已编译的手机 H5 合并成服务器目录和 ZIP。
.DESCRIPTION
先在 HBuilderX 发行 LOL-Mobile 的 H5，再从仓库根目录执行此脚本。
每次在 .artifacts/companion 下新建独立目录。server 目录内容与 ZIP 根目录一致。
服务器需安装 ASP.NET Core 11 运行时。部署时保留原有 appsettings、环境变量及 data 目录。
脚本只编译并打包，不启动服务、不上传、不运行测试。
.PARAMETER Runtime
可指定 linux-x64、win-x64 等运行时标识。省略时生成跨平台框架依赖包。
.PARAMETER NoRestore
当前目标的 NuGet 依赖已还原时可跳过还原。
.EXAMPLE
powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\publish-companion.ps1
.EXAMPLE
.\tools\publish-companion.ps1 -Runtime linux-x64
#>
[CmdletBinding()]
param(
    [ValidatePattern('^[a-zA-Z0-9]+(?:[.-][a-zA-Z0-9]+)*$')]
    [string]$Runtime,
    [switch]$NoRestore
)

& (Join-Path $PSScriptRoot 'publishing/publish-companion.ps1') @PSBoundParameters
