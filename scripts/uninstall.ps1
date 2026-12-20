[CmdletBinding()]
param(
    [string]$GameDir,
    [switch]$KeepSkill,
    [switch]$KeepMcpConfig,
    [switch]$DryRun
)
. (Join-Path $PSScriptRoot 'installer-common.ps1')

function Get-InstalledItems {
    $items = [ordered]@{}
    if (Test-Path -LiteralPath $History) {
        foreach ($dir in Get-ChildItem -LiteralPath $History -Directory | Sort-Object Name) {
            $removed = Read-JsonFile (Join-Path $dir.FullName 'removed.json')
            if ($removed.Game -eq $GameRoot) { $items.Clear() }
            $record = Read-JsonFile (Join-Path $dir.FullName 'installed.json')
            if ($record.Game -ne $GameRoot) { continue }
            foreach ($key in $record.Keys) {
                if (!$items.Contains($key)) {
                    $items[$key] = [PSCustomObject]@{ Original = $dir.FullName; Hash = $null }
                }
                $items[$key].Hash = $record.Hashes.$key
            }
        }
    }
    return $items
}

Initialize-Installer $GameDir
$items = Get-InstalledItems
if ($items.Count -eq 0) {
    Write-Host '未找到这个游戏目录的安装记录。手动安装的 Mod 请按《详细安装说明》卸载。'
    return
}
Write-Host "将还原安装前的文件：$($items.Keys -join ', ')"
if ($DryRun) { return }
Invoke-InstallationChange -Receipt 'removed.json' -Action {
    $items = Get-InstalledItems
    foreach ($key in $items.Keys) {
        if ($KeepSkill -and $key -like '*Skill') { continue }
        if ($KeepMcpConfig -and $key -in 'Codex','Antigravity','AntigravityAlt') { continue }
        $path = Get-Target $key
        $original = $items[$key].Original
        if ($key -notin 'SpireAdvisor','Sts2McpTeammate' -and (Test-Path -LiteralPath $path -PathType Leaf)) {
            if ((Get-FileHash -LiteralPath $path).Hash -ne $items[$key].Hash) {
                Write-Warning "保留安装后改过的文件：$path。原始备份：$original"
                continue
            }
        }
        Save-Original $key
        Restore-Original $key $original
    }
}
Write-Host '卸载完成。原有手动安装的 Mod 已按备份恢复。'
