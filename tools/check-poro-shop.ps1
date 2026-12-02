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

$ErrorActionPreference = 'Continue'
$ProgressPreference = 'SilentlyContinue'

try { [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12 -bor [Net.SecurityProtocolType]::Tls13 }
catch { [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12 }
[Net.ServicePointManager]::ServerCertificateValidationCallback = { $true }

$script:Failures = 0
$script:Identity = $null
$script:Session = $null

function Write-Step([string]$Number, [string]$Title) {
    Write-Host ''
    Write-Host "[$Number] $Title" -ForegroundColor Cyan
}
function Write-Pass([string]$Message) { Write-Host "  PASS  $Message" -ForegroundColor Green }
function Write-Fail([string]$Message) { Write-Host "  FAIL  $Message" -ForegroundColor Red; $script:Failures++ }
function Write-Note([string]$Message) { Write-Host "        $Message" -ForegroundColor DarkGray }

function Get-Elevated {
    try { return ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator) }
    catch { return $false }
}

function Read-Lockfile([string]$Directory) {
    $file = Join-Path $Directory 'lockfile'
    if (-not (Test-Path -LiteralPath $file)) { return $null }
    try {
        $share = [IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete
        $stream = [IO.File]::Open($file, [IO.FileMode]::Open, [IO.FileAccess]::Read, $share)
        try { $raw = (New-Object IO.StreamReader($stream)).ReadToEnd() } finally { $stream.Dispose() }
        if ([string]::IsNullOrWhiteSpace($raw)) { return $null }
        $parts = $raw.Trim().Split(':')
        if ($parts.Length -ne 5 -or $parts[4] -ne 'https') { return $null }
        $port = 0
        if (-not [int]::TryParse($parts[2], [ref]$port) -or $port -lt 1 -or $port -gt 65535) { return $null }
        if ([string]::IsNullOrWhiteSpace($parts[3])) { return $null }
        return [pscustomobject]@{ Port = $port; Token = $parts[3]; Source = "lockfile ($file)"; ClientDir = $Directory }
    } catch { return $null }
}

function Get-ClientDirectories {
    $dirs = New-Object System.Collections.Generic.List[string]
    foreach ($name in @('LeagueClientUx', 'LeagueClient')) {
        foreach ($process in @(Get-Process -Name $name -ErrorAction SilentlyContinue)) {
            try {
                $exe = $process.MainModule.FileName
                if (-not [string]::IsNullOrWhiteSpace($exe)) { $dirs.Add((Split-Path -Parent $exe)) }
            } catch { }
        }
    }
    foreach ($root in @('C:\WeGameApps', 'D:\WeGameApps', 'E:\WeGameApps', 'F:\WeGameApps')) {
        if (-not (Test-Path -LiteralPath $root)) { continue }
        foreach ($child in @(Get-ChildItem -LiteralPath $root -Directory -ErrorAction SilentlyContinue)) {
            $client = Join-Path $child.FullName 'LeagueClient'
            if (Test-Path -LiteralPath $client) { $dirs.Add($client) }
        }
    }
    return @($dirs | Select-Object -Unique)
}

function Get-PortAndTokenFromLog([string]$Directory) {
    $logs = @(Get-ChildItem -LiteralPath $Directory -Filter '*_LeagueClientUx.log' -File -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending | Select-Object -First 3)
    foreach ($log in $logs) {
        $match = Select-String -LiteralPath $log.FullName -Pattern 'https://riot:([^@]+)@127\.0\.0\.1:(\d+)' -ErrorAction SilentlyContinue |
            Select-Object -First 1
        if ($match) {
            $token = $match.Matches[0].Groups[1].Value
            $port = [int]$match.Matches[0].Groups[2].Value
            if (-not [string]::IsNullOrWhiteSpace($token)) {
                return [pscustomobject]@{ Port = $port; Token = $token; Source = "客户端日志 ($($log.Name))"; ClientDir = $Directory }
            }
        }
    }
    return $null
}

function Get-PortAndTokenFromCommandLine {
    foreach ($name in @('LeagueClientUx', 'LeagueClient')) {
        foreach ($process in @(Get-CimInstance Win32_Process -Filter "Name='$name.exe'" -ErrorAction SilentlyContinue)) {
            $commandLine = $process.CommandLine
            if ([string]::IsNullOrWhiteSpace($commandLine)) { continue }
            $portMatch = [regex]::Match($commandLine, '--app-port=(\d+)')
            $tokenMatch = [regex]::Match($commandLine, '--remoting-auth-token=([^\s"]+)')
            if ($portMatch.Success -and $tokenMatch.Success) {
                return [pscustomobject]@{ Port = [int]$portMatch.Groups[1].Value; Token = $tokenMatch.Groups[1].Value;
                    Source = '客户端命令行'; ClientDir = $null }
            }
        }
    }
    return $null
}

function New-Basic([string]$Token) {
    return [Convert]::ToBase64String([Text.Encoding]::ASCII.GetBytes("riot:$Token"))
}

function Invoke-Http {
    param([string]$Url, [string]$Basic, [string]$Cookie, [string]$Referer, $Proxy)
    $request = [Net.WebRequest]::Create($Url)
    $request.Timeout = 10000
    $request.ReadWriteTimeout = 10000
    $request.Proxy = $Proxy
    if ($request -is [Net.HttpWebRequest]) { $request.AllowAutoRedirect = $false }
    if ($Basic) { $request.Headers.Add('Authorization', "Basic $Basic") }
    if ($Cookie) { $request.Headers.Add('Cookie', $Cookie) }
    if ($Referer) { $request.Referer = $Referer }
    $watch = [Diagnostics.Stopwatch]::StartNew()
    try {
        $response = $request.GetResponse()
        $status = [int]$response.StatusCode
        $reader = New-Object IO.StreamReader($response.GetResponseStream())
        $body = $reader.ReadToEnd()
        $reader.Dispose(); $response.Dispose(); $watch.Stop()
        return [pscustomobject]@{ Ok = $true; Status = $status; Body = $body; Ms = $watch.ElapsedMilliseconds; Error = $null }
    } catch [Net.WebException] {
        $watch.Stop()
        $status = 0
        if ($_.Exception.Response) { $status = [int]$_.Exception.Response.StatusCode }
        return [pscustomobject]@{ Ok = $false; Status = $status; Body = $null; Ms = $watch.ElapsedMilliseconds; Error = $_.Exception.Message }
    } catch {
        $watch.Stop()
        return [pscustomobject]@{ Ok = $false; Status = 0; Body = $null; Ms = $watch.ElapsedMilliseconds; Error = $_.Exception.Message }
    }
}

function Send-WsText($Stream, [byte[]]$Payload) {
    $mask = [byte[]]@(
        (Get-Random -Minimum 0 -Maximum 256),
        (Get-Random -Minimum 0 -Maximum 256),
        (Get-Random -Minimum 0 -Maximum 256),
        (Get-Random -Minimum 0 -Maximum 256)
    )
    $frame = New-Object 'System.Collections.Generic.List[byte]'
    $frame.Add(0x81)
    $length = $Payload.Length
    if ($length -lt 126) {
        $frame.Add([byte](0x80 -bor $length))
    } elseif ($length -lt 65536) {
        $frame.Add([byte](0x80 -bor 126)); $frame.Add([byte](($length -shr 8) -band 0xFF)); $frame.Add([byte]($length -band 0xFF))
    } else {
        $frame.Add([byte](0x80 -bor 127))
        for ($i = 7; $i -ge 0; $i--) { $frame.Add([byte](($length -shr (8 * $i)) -band 0xFF)) }
    }
    foreach ($b in $mask) { $frame.Add($b) }
    for ($i = 0; $i -lt $length; $i++) { $frame.Add([byte]($Payload[$i] -bxor $mask[$i % 4])) }
    $bytes = $frame.ToArray()
    $Stream.Write($bytes, 0, $bytes.Length)
    $Stream.Flush()
}

function Read-Exact($Stream, [int]$Count) {
    $out = New-Object byte[] $Count
    $filled = 0
    if ($script:WsPending) {
        $take = [Math]::Min($Count, $script:WsPending.Length - $script:WsPendingOffset)
        [Array]::Copy($script:WsPending, $script:WsPendingOffset, $out, 0, $take)
        $script:WsPendingOffset += $take
        $filled = $take
        if ($script:WsPendingOffset -ge $script:WsPending.Length) { $script:WsPending = $null; $script:WsPendingOffset = 0 }
    }
    while ($filled -lt $Count) {
        $count = $Stream.Read($out, $filled, $Count - $filled)
        if ($count -le 0) { return $null }
        $filled += $count
    }
    return ,$out
}

function Read-WsFrame($Stream) {
    $header = Read-Exact $Stream 2
    if (-not $header) { return $null }
    $length = $header[1] -band 0x7F
    if ($length -eq 126) {
        $extended = Read-Exact $Stream 2
        if (-not $extended) { return $null }
        $length = ($extended[0] -shl 8) -bor $extended[1]
    } elseif ($length -eq 127) {
        $extended = Read-Exact $Stream 8
        if (-not $extended) { return $null }
        $length = [BitConverter]::ToInt64($extended, 0)
    }
    if ($length -lt 0 -or $length -gt 65536) { return $null }
    if ($length -eq 0) { return ,([byte[]]@()) }
    return (Read-Exact $Stream $length)
}

function Get-RpcsIdentity([int]$Port, [int]$LcuPort) {
    $tcp = New-Object Net.Sockets.TcpClient
    $ssl = $null
    try {
        $connect = $tcp.ConnectAsync('127.0.0.1', $Port)
        if (-not $connect.Wait(1500)) { return [pscustomobject]@{ Ok = $false; Error = 'TCP 连接超时' } }
        $validator = [Net.Security.RemoteCertificateValidationCallback] { param($s, $c, $ch, $e) $true }
        $ssl = New-Object Net.Security.SslStream($tcp.GetStream(), $false, $validator)
        $ssl.ReadTimeout = 2000
        $ssl.WriteTimeout = 2000
        $ssl.AuthenticateAsClient('127.0.0.1')
        $request = "GET / HTTP/1.1`r`nHost: 127.0.0.1:$Port`r`nOrigin: https://127.0.0.1:$LcuPort`r`n" +
                   "Upgrade: websocket`r`nConnection: Upgrade`r`nSec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==`r`n" +
                   "Sec-WebSocket-Version: 13`r`n`r`n"
        $bytes = [Text.Encoding]::ASCII.GetBytes($request)
        $ssl.Write($bytes, 0, $bytes.Length); $ssl.Flush()
        $buffer = New-Object byte[] 1024
        $head = New-Object IO.MemoryStream
        while ($true) {
            $count = $ssl.Read($buffer, 0, $buffer.Length)
            if ($count -le 0) { break }
            $head.Write($buffer, 0, $count)
            if ([Text.Encoding]::ASCII.GetString($head.ToArray()) -match "`r`n`r`n") { break }
            if ($head.Length -gt 8192) { break }
        }
        $raw = $head.ToArray()
        $headText = [Text.Encoding]::ASCII.GetString($raw)
        if ($headText -notmatch '101') {
            $firstLine = ($headText -split "`r`n")[0]
            return [pscustomobject]@{ Ok = $false; Error = "WebSocket 握手被拒绝：$firstLine" }
        }
        $script:WsPending = $null
        $script:WsPendingOffset = 0
        $end = $headText.IndexOf("`r`n`r`n")
        if ($end -ge 0 -and $raw.Length -gt ($end + 4)) {
            $script:WsPending = [byte[]]$raw[($end + 4)..($raw.Length - 1)]
        }
        # 命令 4：读取账号身份（callback "0"）。先到的推送帧要跳过。
        Send-WsText $ssl ([byte[]](0x02, 0x04, 0x30, 0x00))
        $identityFields = $null
        for ($attempt = 0; $attempt -lt 6; $attempt++) {
            $frame = Read-WsFrame $ssl
            if (-not $frame) { break }
            if ($frame.Length -lt 2) { continue }
            $text = [Text.Encoding]::UTF8.GetString($frame)
            if ($text.Length -lt 2) { continue }
            $fields = $text.Substring(1).Split([char]0)
            if ($fields.Length -ge 5 -and $fields[1] -eq '0') { $identityFields = $fields; break }
        }
        if (-not $identityFields) { return [pscustomobject]@{ Ok = $false; Error = '握手成功但没有收到命令 4 的身份回包' } }
        $zone = 0
        [void][int]::TryParse($identityFields[4], [ref]$zone)
        return [pscustomobject]@{ Ok = $true; AccountType = $identityFields[2]; Uin = $identityFields[3]; ZoneId = $zone; Error = $null }
    } catch {
        return [pscustomobject]@{ Ok = $false; Error = $_.Exception.GetBaseException().Message }
    } finally {
        if ($ssl) { $ssl.Dispose() }
        $tcp.Close()
    }
}

function Get-MallUrl($Fields) {
    $pairs = foreach ($key in $Fields.Keys) {
        '{0}={1}' -f [Uri]::EscapeDataString([string]$key), [Uri]::EscapeDataString([string]$Fields[$key])
    }
    return 'https://apps.game.qq.com/daoju/igw/main/?' + (($pairs + '_biz_code=lol') -join '&')
}

function Get-Area([string]$Platform) {
    switch ($Platform) {
        'HN1' { return 1 }  'HN2' { return 3 }  'HN3' { return 4 }  'HN4' { return 5 }
        'HN5' { return 7 }  'HN6' { return 8 }  'HN7' { return 10 } 'HN8' { return 11 }
        'HN9' { return 13 } 'HN10' { return 14 } 'HN11' { return 15 } 'HN12' { return 17 }
        'HN13' { return 18 } 'HN14' { return 19 } 'HN15' { return 22 } 'HN16' { return 23 }
        'HN17' { return 24 } 'HN18' { return 25 } 'HN19' { return 27 }
        'WT1' { return 2 }  'WT2' { return 6 }  'WT3' { return 9 }  'WT4' { return 12 }
        'WT5' { return 16 } 'WT6' { return 20 } 'WT7' { return 26 }
        'EDU1' { return 21 } 'BGP1' { return 30 } 'BGP2' { return 31 }
        default { return 0 }
    }
}

function Get-Zone([string]$Platform) {
    switch ($Platform) {
        'EDU1' { return 65539 }
        'BGP1' { return 261 }
        'BGP2' { return 517 }
    }
    if ($Platform -match '^(HN|WT)(\d+)$') {
        $number = [int]$Matches[2]
        if ($Matches[1] -eq 'HN') { return $number * 256 + 1 }
        return $number * 256 + 2
    }
    return 0
}

function Get-Masked([string]$Value) {
    if ([string]::IsNullOrWhiteSpace($Value)) { return '(空)' }
    if ($Value.Length -le 4) { return '****' }
    return $Value.Substring(0, 3) + '****' + $Value.Substring($Value.Length - 2)
}

Write-Host '魄罗商店读取链路检查' -ForegroundColor White
Write-Host ("时间 {0:yyyy-MM-dd HH:mm:ss}  管理员 {1}" -f (Get-Date), (Get-Elevated)) -ForegroundColor DarkGray

# ---------------------------------------------------------------- 1. LCU 凭据
Write-Step 1 'LCU 登录态与凭据'
$clientDirectories = Get-ClientDirectories
$candidates = New-Object System.Collections.Generic.List[object]
foreach ($directory in $clientDirectories) {
    $lockfile = Read-Lockfile $directory
    if ($lockfile) { $candidates.Add($lockfile) }
}
if ($candidates.Count -eq 0) {
    $fromCommandLine = Get-PortAndTokenFromCommandLine
    if ($fromCommandLine) { $candidates.Add($fromCommandLine) }
}
foreach ($directory in $clientDirectories) {
    $fromLog = Get-PortAndTokenFromLog $directory
    if ($fromLog) { $candidates.Add($fromLog) }
}

$lcu = $null
foreach ($candidate in $candidates) {
    $basic = New-Basic $candidate.Token
    $probe = Invoke-Http -Url "https://127.0.0.1:$($candidate.Port)/lol-rso-auth/v1/authorization" -Basic $basic -Proxy $null
    if ($probe.Ok -and $probe.Status -eq 200) {
        $lcu = $candidate
        $script:Authorization = $probe.Body
        break
    }
}
if (-not $lcu) {
    Write-Fail '读不到可用的 LCU 凭据（lockfile 为空、命令行无权限、日志无记录）'
    Write-Note '以管理员身份运行；确认 LOL 客户端已完成登录，不只是打开了启动器。'
    Write-Note "已尝试：$($candidates.Count) 个来源；客户端目录：$($clientDirectories -join '; ')"
    exit 1
}
Write-Pass "凭据来源 $($lcu.Source)，LCU 端口 $($lcu.Port)"
$basic = New-Basic $lcu.Token

$authorization = $script:Authorization | ConvertFrom-Json
$platform = [string]$authorization.currentPlatformId
Write-Note "currentPlatformId=$platform  accountId=$($authorization.currentAccountId)  subject=$($authorization.subject)"

# ---------------------------------------------------------------- 2. 区服映射
Write-Step 2 '区服映射'
$area = Get-Area $platform
$zone = Get-Zone $platform
if ($area -eq 0) {
    Write-Fail "区服 $platform 不在商城 area 映射表内，GetMallSession 会直接抛『当前区服或腾讯登录态未确认』"
} else {
    Write-Pass "平台 $platform -> area $area，RPC zone 应为 $zone"
}
$script:Session = [pscustomobject]@{ Area = $area; Platform = $platform }

# ---------------------------------------------------------------- 3. Cookie Relay
Write-Step 3 '腾讯 Cookie Relay'
$relayProbe = Invoke-Http -Url "https://127.0.0.1:$($lcu.Port)/lol-tencent-cookie-relay/v1/tft-cookies" -Basic $basic -Proxy $null
if (-not $relayProbe.Ok -or $relayProbe.Status -ne 200) {
    Write-Fail "读取 /lol-tencent-cookie-relay/v1/tft-cookies 失败（HTTP $($relayProbe.Status)）：$($relayProbe.Error)"
    Write-Note '国服客户端应有 rcp-be-lol-tencent-cookie-relay；外服客户端没有这个端点。'
} else {
    $relay = $relayProbe.Body | ConvertFrom-Json
    $cookie = $relay.'https://apps.game.qq.com'
    if (-not $cookie) {
        Write-Fail 'Cookie Relay 中没有 apps.game.qq.com 的条目，GetMallSession 会抛『当前区服或腾讯登录态未确认』'
        Write-Note "现有域：$(($relay.PSObject.Properties.Name) -join ', ')"
    } elseif ([string]::IsNullOrWhiteSpace([string]$cookie.uin) -or [string]::IsNullOrWhiteSpace([string]$cookie.skey)) {
        Write-Fail 'apps.game.qq.com 的 uin 或 skey 为空，商城请求没有登录态'
    } else {
        Write-Pass "uin=$(Get-Masked ([string]$cookie.uin))  skey 长度=$(([string]$cookie.skey).Length)"
        $script:Session | Add-Member -NotePropertyName Cookie -NotePropertyValue "uin=$($cookie.uin); skey=$($cookie.skey)" -Force
        $script:Session | Add-Member -NotePropertyName Uin -NotePropertyValue ([string]$cookie.uin).TrimStart('o', '0') -Force
    }
}

# ---------------------------------------------------------------- 4. RPCS 身份
Write-Step 4 'RPCS 账号身份'
$rpcsPort = 30022 + ($lcu.Port % 1000)
$identity = Get-RpcsIdentity -Port $rpcsPort -LcuPort $lcu.Port
if (-not $identity.Ok) {
    Write-Fail "RPCS 端口 $rpcsPort 不可用：$($identity.Error)"
    Write-Note '该端口由 30022 + (LCU 端口 % 1000) 得出；若被其它进程占用，客户端会换端口。'
} else {
    $script:Identity = $identity
    $typeName = if ($identity.AccountType -eq '1') { 'QQ' } elseif ($identity.AccountType -eq '2') { '微信/其它' } else { "类型 $($identity.AccountType)" }
    Write-Pass "账号类型 $typeName  uin=$(Get-Masked $identity.Uin)  zone=$($identity.ZoneId)（端口 $rpcsPort）"
    if ($identity.AccountType -ne '1') {
        Write-Fail 'RPC 返回的账号类型不是 1（QQ），ValidatePoroIdentity 会拒绝'
    }
    if ($script:Session.Uin -and $identity.Uin -ne $script:Session.Uin) {
        Write-Fail "RPC uin 与 Cookie Relay uin 不一致（$($identity.Uin) != $($script:Session.Uin)）"
    }
    if ($zone -ne 0 -and $identity.ZoneId -ne $zone) {
        Write-Fail "RPC zone $($identity.ZoneId) 与平台 $platform 推算的 $zone 不一致"
    }
}

# ---------------------------------------------------------------- 5/6. 商城接口
$hasCookie = $script:Session.PSObject.Properties['Cookie'] -and -not [string]::IsNullOrWhiteSpace([string]$script:Session.Cookie)
if ($area -eq 0 -or -not $hasCookie) {
    Write-Step 5 '商城余额接口'
    Write-Fail '缺少 area 或商城 Cookie，无法继续；这也是真实调用会中断的位置'
    Write-Step 6 '魄罗商品目录'
    Write-Fail '同上，未执行'
} else {
    $proxy = $null
    $ie = $null
    try { $ie = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings' -ErrorAction SilentlyContinue } catch { }
    if ($ie -and $ie.ProxyEnable -eq 1 -and -not [string]::IsNullOrWhiteSpace($ie.ProxyServer)) {
        $proxy = New-Object Net.WebProxy("http://$($ie.ProxyServer)")
    }
    $proxyText = if ($proxy) { "系统代理 $($ie.ProxyServer)" } else { '未启用系统代理' }

    Write-Step 5 '商城余额接口（不走代理）'
    $walletUrl = Get-MallUrl ([ordered]@{
        _service = 'welink.usertask.QueryLolCloudTicket'; acctid = 'A100213'; id = '1,3'
        area = "$area,$area"; level = '1'
    })
    $wallet = Invoke-Http -Url $walletUrl -Cookie $script:Session.Cookie -Referer 'https://lol.qq.com/taskcenter/view/dailytask/luckmall.html' -Proxy $null
    if (-not $wallet.Ok) {
        Write-Fail "直连失败（HTTP $($wallet.Status) $($wallet.Ms)ms）：$($wallet.Error)"
    } else {
        $json = $wallet.Body | ConvertFrom-Json
        $silver = $json.data.PSObject.Properties['1'].Value
        $gold = $json.data.PSObject.Properties['3'].Value
        if ($json.ret_code -ne '0') {
            Write-Fail "ret_code=$($json.ret_code)，接口拒绝了登录态（$($json.msg)）"
        } else {
            Write-Pass "ret_code=0  赏银=$silver  赏金=$gold  等级=$($json.data.summonerLevel)  $($wallet.Ms)ms"
        }
    }

    Write-Step 6 '魄罗商品目录（不走代理）'
    $catalogUrl = Get-MallUrl ([ordered]@{
        _service = 'goods.lol.judou.limit'; _act_id = '4719'; _dh_act_id = '4718'; biz = 'lol'; _zone_id = "$area"
    })
    $catalog = Invoke-Http -Url $catalogUrl -Cookie $script:Session.Cookie -Referer 'https://lol.qq.com/taskcenter/view/dailytask/luckmall.html' -Proxy $null
    if (-not $catalog.Ok) {
        Write-Fail "直连失败（HTTP $($catalog.Status) $($catalog.Ms)ms）：$($catalog.Error)"
    } else {
        $json = $catalog.Body | ConvertFrom-Json
        if ($json.result -ne '0') {
            Write-Fail "result=$($json.result)，目录接口未返回商品"
        } else {
            $goods = @($json.dh_data.goods)
            $tradeable = @($goods | Where-Object { $_.iType -in @('38', '42') })
            $foreign = @($goods | Where-Object { $_.sAppIds -ne '1003' -and $_.iType -in @('38', '42') })
            Write-Pass "result=0  商品 $($goods.Count) 条，可兑换类型 $($tradeable.Count) 条，$($catalog.Ms)ms"
            if ($tradeable.Count -eq 0) { Write-Fail '没有 iType=38/42 的商品，客户端会显示空目录' }
            if ($foreign.Count -gt 0) { Write-Fail "有 $($foreign.Count) 条商品 sAppIds 不是 1003，解析会抛『魄罗商品信息格式变化』" }
            $badPrice = @($tradeable | Where-Object { -not ([string]$_.iPrice -match '^\d+$') })
            if ($badPrice.Count -gt 0) { Write-Fail "有 $($badPrice.Count) 条商品价格不是纯数字" }
        }
    }

    if (-not $SkipProxyCompare -and $proxy) {
        Write-Step 7 "系统代理对比（$proxyText）"
        $throughProxy = Invoke-Http -Url $walletUrl -Cookie $script:Session.Cookie -Referer 'https://lol.qq.com/taskcenter/view/dailytask/luckmall.html' -Proxy $proxy
        if (-not $throughProxy.Ok) {
            Write-Fail "经系统代理访问 apps.game.qq.com 失败（HTTP $($throughProxy.Status)）：$($throughProxy.Error)"
            Write-Note '助手 Rewards 的 HttpClientHandler 默认 UseProxy=true，会走系统代理；直连能通、代理不通时，商店必然读取失败。'
        } else {
            $json = $throughProxy.Body | ConvertFrom-Json
            if ($json.ret_code -ne '0') { Write-Fail "经代理 ret_code=$($json.ret_code)（$($json.msg)）" }
            else { Write-Pass "经代理 ret_code=0，$($throughProxy.Ms)ms（直连 $($wallet.Ms)ms）" }
        }
    } else {
        Write-Step 7 '系统代理对比'
        Write-Note "跳过：$proxyText"
    }
}

Write-Host ''
if ($script:Failures -eq 0) {
    Write-Host '结论：这条机器上的链路全部通过，商店应当能正常读取。' -ForegroundColor Green
    Write-Host '      若助手仍失败，看诊断日志里的「魄罗商店 | 读取失败」条目确认异常文本。' -ForegroundColor Green
} else {
    Write-Host "结论：共 $($script:Failures) 处失败，按上面的 FAIL 行修正即可。" -ForegroundColor Yellow
    Write-Host '      助手界面现在会把真实原因显示在余额行，并在诊断日志记录异常。' -ForegroundColor Yellow
}
exit $script:Failures
