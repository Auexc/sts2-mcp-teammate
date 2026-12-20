[CmdletBinding()]
param(
    [string]$GameDir,
    [ValidateSet('Local','Mcp','Hybrid')][string]$Mode = 'Hybrid',
    [ValidateSet('Auto','Codex','Antigravity','Both','Manual')][string]$Client = 'Auto',
    [ValidateRange(1024,65535)][int]$Port,
    [string]$ModelZip,
    [switch]$Interactive,
    [switch]$ForceVersion,
    [switch]$SkipMcpConfig,
    [switch]$SkipSkill,
    [switch]$DryRun
)

. (Join-Path $PSScriptRoot 'installer-common.ps1')
. (Join-Path $PSScriptRoot 'models.ps1')

function Set-ClientConfig($Key) {
    $path = $Targets[$Key]
    if ($Key -eq 'Codex') {
        if (!(Get-Command codex -ErrorAction SilentlyContinue)) { throw '未找到 codex 命令，请安装 Codex CLI 或选择 Manual。' }
        Save-Original $Key
        & codex mcp add sts2-teammate --url $endpoint
        if ($LASTEXITCODE -ne 0) { throw 'Codex MCP 配置失败。' }
        $result = & codex mcp get sts2-teammate --json
        if ($LASTEXITCODE -ne 0 -or ($result | Out-String | ConvertFrom-Json).transport.url -ne $endpoint) {
            throw 'Codex MCP 端点验证失败。'
        }
        return
    }
    $config = Read-JsonFile $path
    if (!$config.mcpServers) { Set-Field $config 'mcpServers' ([PSCustomObject]@{}) }
    if ($config.mcpServers -isnot [PSCustomObject]) { throw "mcpServers 格式错误：$path" }
    $entry = $config.mcpServers.'sts2-teammate'
    if ($entry.serverUrl -eq $endpoint -or $entry.url -eq $endpoint) { return }
    Save-Original $Key
    Set-Field $config.mcpServers 'sts2-teammate' ([PSCustomObject]@{ serverUrl = $endpoint })
    Write-JsonFile $path $config
}

function Install-Skill($Key) {
    if ($Key -eq 'CodexSkill' -and (Test-Path -LiteralPath $Targets.LegacySkill)) {
        $Key = 'LegacySkill'
    }
    $dest = $Targets[$Key]
    Save-Original $Key
    [IO.Directory]::CreateDirectory((Split-Path -Parent $dest)) | Out-Null
    Copy-Item -LiteralPath $skillSource -Destination $dest -Force
    Write-Host "已安装 Skill：$dest"
}

function Install-Client($Name) {
    if (!$SkipMcpConfig) {
        Set-ClientConfig $Name
        if ($Name -eq 'Antigravity' -and (Test-Path -LiteralPath $Targets.AntigravityAlt)) {
            Set-ClientConfig 'AntigravityAlt'
        }
    }
    if (!$SkipSkill) { Install-Skill ($Name + 'Skill') }
}

if ($Interactive -and !$GameDir) {
    try { $GameDir = Resolve-GameDir '' } catch { $GameDir = Read-Host '输入游戏根目录' }
}

Initialize-Installer $GameDir
$withAdvisor = $Mode -ne 'Mcp'
$withMcp = $Mode -ne 'Local'
if ($withAdvisor -and $withMcp) { Write-Host 'Sts2McpTeammate · 全量安装' }
$package = $PSScriptRoot
$mods = Join-Path $package 'mods'
if (!(Test-Path -LiteralPath $mods)) {
    $package = Split-Path -Parent $PSScriptRoot
    $mods = Join-Path $package 'dist'
}
$skillSource = Join-Path $package 'skill\sts2-coop-strategist\SKILL.md'
$advisorSource = Join-Path $mods 'SpireAdvisor'
$modNames = @('Sts2McpTeammate')
if ($withAdvisor) { $modNames += 'SpireAdvisor' }
$targetVersion = $null
foreach ($name in $modNames) {
    $source = Join-Path $mods $name
    $manifest = Read-JsonFile (Join-Path $source "$name.json")
    if ($manifest.id -ne $name -or !(Test-Path -LiteralPath (Join-Path $source "$name.dll") -PathType Leaf)) {
        throw "缺少 $name 构建，请解压完整发行包。"
    }
    if (!$manifest.min_game_version -or ($targetVersion -and $targetVersion -ne "v$($manifest.min_game_version)")) {
        throw '发行包内的游戏版本要求缺失或冲突，请重新下载完整发行包。'
    }
    $targetVersion = "v$($manifest.min_game_version)"
    Assert-ModPath $Targets[$name]
    $old = Read-JsonFile (Join-Path $Targets[$name] "$name.json")
    if ($old.version) { Write-Host "$name 将备份 v$($old.version) 并安装 v$($manifest.version)" }
    else { Write-Host "将安装 $name v$($manifest.version)" }
}
try {
    $currentVersion = (Read-JsonFile (Join-Path $GameRoot 'release_info.json')).version
} catch {
    Write-Warning "读取游戏版本失败：$($_.Exception.Message)"
    $currentVersion = $null
}
if (!$currentVersion) { $currentVersion = '未知' }
if ($currentVersion -ne $targetVersion) {
    Write-Warning "当前游戏版本：$currentVersion，安装包支持版本：$targetVersion。强制安装后可能无法启动或正常联机。"
    if (!$ForceVersion -and !$DryRun) {
        if (!$Interactive -and [Console]::IsInputRedirected) {
            Write-Warning '请询问玩家是否强制安装，确认后加 -ForceVersion 重新执行。'
            exit 2
        }
        $answer = Read-Host '是否强制安装？[y/N]'
        if ($answer -notin 'y','yes','是') {
            Write-Host '已按选择取消安装。'
            exit 2
        }
    }
    if (!$DryRun) { Write-Host '已确认强制安装。' }
} else {
    Write-Host "游戏版本：$currentVersion"
}
if ($withAdvisor) {
    foreach ($file in 'server\start_server.ps1','server\advisor_server.py','vocab\vocab.json','vocab\catalog.json') {
        if (!(Test-Path -LiteralPath (Join-Path $advisorSource $file) -PathType Leaf)) { throw "缺少 $file" }
    }
    if ($manifest.version -notmatch '-coop\.') { throw '需要配套 SpireAdvisor 多人版。' }
    $library = Split-Path -Parent (Split-Path -Parent $GameRoot)
    $workshop = Join-Path $library 'workshop\content\2868840'
    if ((Test-Path -LiteralPath $workshop) -and
        (Get-ChildItem -LiteralPath $workshop -Filter SpireAdvisor.dll -Recurse -File | Select-Object -First 1)) {
        throw '检测到创意工坊版 SpireAdvisor，请先在 Steam 中取消订阅同名版本，完成同步后再试。'
    }
    Write-Host "将检查推理环境及权重：$ModelRoot"
    if ($DryRun) {
        $missing = @(Get-MissingModels)
        if ($missing.Count) {
            Write-Warning "缺少模型权重：$($missing -join '、')"
            Show-ModelHelp
        }
    }
}
$settings = Read-JsonFile $Targets.Settings
if (!$Port) {
    $Port = if ($settings.Port -ge 1024 -and $settings.Port -le 65535) { $settings.Port } else { 15529 }
}
$endpoint = "http://127.0.0.1:$Port/mcp"
$clients = @()
if ($withMcp) {
    if ($Client -eq 'Auto') {
        if (Get-Command codex -ErrorAction SilentlyContinue) { $clients += 'Codex' }
        if ((Test-Path -LiteralPath (Split-Path -Parent $Targets.Antigravity) -PathType Container) -or
            (Test-Path -LiteralPath $Targets.AntigravityAlt -PathType Leaf)) {
            $clients += 'Antigravity'
        }
    } elseif ($Client -eq 'Both') {
        $clients = @('Codex','Antigravity')
    } elseif ($Client -ne 'Manual') {
        $clients += $Client
    }
    $manualMcp = !$clients.Count -or $SkipMcpConfig
    if ($manualMcp) { Write-Host "MCP 需手动接入 · $endpoint" }
    else { Write-Host "将配置 MCP · $($clients -join '、') · $endpoint" }
}
if ($DryRun) { Write-Host '预览结束。'; return }

Invoke-InstallationChange {
    if ($withAdvisor) { $script:ModelsReady = Install-Models $advisorSource $ModelZip }
    foreach ($name in $modNames) {
        Save-Original $name
        Replace-Mod $name (Join-Path $mods $name)
        if ($name -eq 'SpireAdvisor') {
            foreach ($item in 'SpireAdvisor.config.json','models') {
                $old = Join-Path $Backup "$name\$item"
                if (Test-Path -LiteralPath $old) {
                    Copy-Item -LiteralPath $old -Destination $Targets[$name] -Recurse -Force
                }
            }
        }
        $installed = Join-Path $Targets[$name] "$name.dll"
        $expected = Join-Path $mods "$name\$name.dll"
        if ((Get-FileHash -LiteralPath $installed).Hash -ne (Get-FileHash -LiteralPath $expected).Hash) {
            throw "$name 安装校验失败。"
        }
    }
    $settings = Read-JsonFile $Targets.Settings
    Save-Original 'Settings'
    Set-Field $settings 'LocalModelEnabled' $withAdvisor
    if ($null -eq $settings.LocalModelTeammateCount) { Set-Field $settings 'LocalModelTeammateCount' 1 }
    if ($withMcp) { Set-Field $settings 'Port' $Port }
    Write-JsonFile $Targets.Settings $settings
    foreach ($clientName in $clients) { Install-Client $clientName }
    if ($withMcp -and $Client -eq 'Auto' -and !$clients.Count -and !$SkipSkill) {
        Install-Skill 'CodexSkill'
    }
}

Write-Host "安装完成。请从 Steam 启动游戏，允许加载 Mod，打开主菜单「AI 队友」。"
if ($withAdvisor) {
    if ($ModelsReady) {
        Write-Host "六角色权重已就绪：$ModelRoot"
    } else {
        Write-Warning 'Mod 已安装，模型待补齐或验证。需要本地 AI 时请补齐权重或重新运行安装器。'
        Show-ModelHelp
    }
    Write-Host '点击「重新扫描本地模型」，确认六角色权重后创建多人房间。'
}
if ($withMcp) {
    if ($manualMcp) {
        Write-Host "请在客户端手动添加 Streamable HTTP 服务 sts2-teammate，地址：$endpoint"
        if (!$SkipSkill) { Write-Host "联机策略 Skill 随包目录：$(Split-Path -Parent $skillSource)" }
    }
    Write-Host "点击「启动 MCP 服务」，刷新客户端会话。连接地址：$endpoint"
}
