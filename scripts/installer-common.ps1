# Shared by the interactive and unattended installers. Only known targets can be restored.
$ErrorActionPreference = 'Stop'
$script:Utf8 = [Text.UTF8Encoding]::new($false)

function Resolve-GameDir([string]$Preferred) {
    if ($Preferred) {
        $candidates = @($Preferred)
    } else {
        $steam = (Get-ItemProperty 'HKCU:\Software\Valve\Steam' -ErrorAction SilentlyContinue).SteamPath
        $roots = @($steam, 'C:\Program Files (x86)\Steam', 'C:\Program Files\Steam', 'D:\Steam')
        if ($steam) {
            $vdf = Join-Path $steam 'steamapps\libraryfolders.vdf'
            if (Test-Path -LiteralPath $vdf) {
                $content = Get-Content -LiteralPath $vdf -Raw -Encoding UTF8
                foreach ($m in [regex]::Matches($content, '"path"\s+"([^"]+)"')) {
                    $roots += $m.Groups[1].Value.Replace('\\', '\')
                }
            }
        }
        $roots += Get-PSDrive -PSProvider FileSystem | ForEach-Object { Join-Path $_.Root 'SteamLibrary' }
        $candidates = $roots | Where-Object { $_ } | ForEach-Object { Join-Path $_ 'steamapps\common\Slay the Spire 2' }
    }
    foreach ($dir in $candidates) {
        if (Test-Path -LiteralPath (Join-Path $dir 'data_sts2_windows_x86_64\sts2.dll') -PathType Leaf) {
            return (Get-Item -LiteralPath $dir).FullName
        }
    }
    throw '找不到游戏。请通过 -GameDir 指定包含 release_info.json 的游戏目录。'
}

function Read-JsonFile($Path) {
    if (Test-Path -LiteralPath $Path) {
        $data = Get-Content -LiteralPath $Path -Encoding UTF8 -Raw
        if ($data -and $data.Trim()) {
            $value = ConvertFrom-Json -InputObject $data
            if ($value -isnot [PSCustomObject]) { throw "JSON 根节点应为对象：$Path" }
            return $value
        }
    }
    return [PSCustomObject]@{}
}

function Write-JsonFile($Path, $Value) {
    [IO.Directory]::CreateDirectory((Split-Path -Parent $Path)) | Out-Null
    $temp = "$Path.$([guid]::NewGuid()).tmp"
    [IO.File]::WriteAllText($temp, (ConvertTo-Json -InputObject $Value -Depth 100), $script:Utf8)
    if ([IO.File]::Exists($Path)) {
        [IO.File]::Replace($temp, $Path, "$temp.old")
        [IO.File]::Delete("$temp.old")
    } else {
        [IO.File]::Move($temp, $Path)
    }
}

function Set-Field($Object, $Name, $Value) {
    $Object | Add-Member -NotePropertyName $Name -NotePropertyValue $Value -Force
}

function Initialize-Installer($GameDir) {
    $script:GameRoot = Resolve-GameDir $GameDir
    $script:ModRoot = Join-Path $GameRoot 'mods'
    $script:ModelRoot = Join-Path $env:LOCALAPPDATA 'SpireAdvisor\models'
    $script:DataRoot = Join-Path $env:LOCALAPPDATA 'Sts2McpTeammate'
    $script:History = Join-Path $DataRoot 'install-backups'
    $codexDir = if ($env:CODEX_HOME) { $env:CODEX_HOME } else { Join-Path $env:USERPROFILE '.codex' }
    $skill = 'skills\sts2-coop-strategist\SKILL.md'
    $script:Targets = @{
        Sts2McpTeammate = Join-Path $ModRoot 'Sts2McpTeammate'
        SpireAdvisor = Join-Path $ModRoot 'SpireAdvisor'
        Settings = Join-Path $DataRoot 'config.json'
        Codex = Join-Path $codexDir 'config.toml'
        CodexSkill = Join-Path $env:USERPROFILE ".agents\$skill"
        LegacySkill = Join-Path $codexDir $skill
        Antigravity = Join-Path $env:USERPROFILE '.gemini\antigravity\mcp_config.json'
        AntigravityAlt = Join-Path $env:USERPROFILE '.gemini\config\mcp_config.json'
        AntigravitySkill = Join-Path $env:USERPROFILE ".gemini\config\$skill"
    }
    Write-Host "游戏目录：$GameRoot"
    if (Get-Process -Name SlayTheSpire2 -ErrorAction SilentlyContinue) {
        throw '游戏正在运行，请退出游戏后重试。'
    }
}

function Get-Target([string]$Key) {
    if ($Targets.ContainsKey($Key)) { return $Targets[$Key] }
    if ($Key -match '^(IRONCLAD|SILENT|DEFECT|REGENT|NECROBINDER|FOOL)[-_][\w.-]+\.pt$') {
        return Join-Path $ModelRoot $Key
    }
    throw "未知安装项目：$Key"
}

function Assert-ModPath($Path) {
    if ($Path -notin @($Targets.Sts2McpTeammate, $Targets.SpireAdvisor) -or
        [IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($Path)) -ne $ModRoot) {
        throw "无效 Mod 路径：$Path"
    }
    foreach ($item in @($ModRoot, $Path)) {
        if ((Test-Path -LiteralPath $item) -and
            (Get-Item -Force -LiteralPath $item).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
            throw "检测到链接目录，请手动处理：$item"
        }
    }
    if (Test-Path -LiteralPath $Path) {
        if ((Resolve-Path -LiteralPath $Path).ProviderPath -ne $Path -or
            (Get-ChildItem -LiteralPath $Path -Recurse -Force -Attributes ReparsePoint | Select-Object -First 1)) {
            throw "请先检查 Mod 中的链接：$Path"
        }
    }
}

function Save-Original([string]$Key) {
    $path = Get-Target $Key
    if ($Journal.Keys -contains $Key) { return }
    if ($Key -in 'Sts2McpTeammate','SpireAdvisor') { Assert-ModPath $path }
    if (Test-Path -LiteralPath $path) {
        $item = Get-Item -LiteralPath $path -Force
        if ($item.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { throw "请手动处理链接：$path" }
        Copy-Item -LiteralPath $path -Destination (Join-Path $Backup $Key) -Recurse -Force
    }
    $Journal.Keys += $Key
    Write-JsonFile (Join-Path $Backup 'pending.json') $Journal
}

function Replace-Mod($Key, $Source) {
    $dest = Get-Target $Key
    Assert-ModPath $dest
    if (Test-Path -LiteralPath $dest) { Remove-Item -LiteralPath $dest -Recurse -Force }
    if ($Source -and (Test-Path -LiteralPath $Source)) {
        [IO.Directory]::CreateDirectory($ModRoot) | Out-Null
        Copy-Item -LiteralPath $Source -Destination $dest -Recurse -Force
    }
}

function Restore-Original($Key, $Folder) {
    $path = Get-Target $Key
    $source = Join-Path $Folder $Key
    if ($Key -in 'Sts2McpTeammate','SpireAdvisor') {
        Replace-Mod $Key $source
    } elseif (Test-Path -LiteralPath $source -PathType Leaf) {
        [IO.Directory]::CreateDirectory((Split-Path -Parent $path)) | Out-Null
        Copy-Item -LiteralPath $source -Destination $path -Force
    } elseif (Test-Path -LiteralPath $path -PathType Leaf) {
        Remove-Item -LiteralPath $path -Force
    }
}

function Undo-Pending($Folder) {
    $pending = Join-Path $Folder 'pending.json'
    if (!(Test-Path -LiteralPath $pending)) { return }
    $state = Read-JsonFile $pending
    if ($state.Game -ne $GameRoot) { return }
    $keys = @($state.Keys)
    [array]::Reverse($keys)
    foreach ($key in $keys) { Restore-Original $key $Folder }
    Rename-Item -LiteralPath $pending -NewName 'rolled-back.json'
    Write-Host "已恢复安装前的文件。备份目录：$Folder"
}

function Invoke-InstallationChange([scriptblock]$Action, [string]$Receipt = 'installed.json') {
    $lock = [Threading.Mutex]::new($false, 'Local\Sts2McpTeammateSetup')
    $locked = $false
    try {
        try { $locked = $lock.WaitOne(0) } catch [Threading.AbandonedMutexException] { $locked = $true }
        if (!$locked) { throw '安装或卸载正在运行。' }
        if (Test-Path -LiteralPath $History) {
            foreach ($folder in (Get-ChildItem -LiteralPath $History -Directory)) {
                Undo-Pending $folder.FullName
            }
        }
        $script:Backup = Join-Path $History ((Get-Date -Format 'yyyyMMdd-HHmmss-fff') + '-' + [guid]::NewGuid())
        $script:Journal = [PSCustomObject]@{ Game = $GameRoot; Keys = @(); Hashes = @{} }
        [IO.Directory]::CreateDirectory($Backup) | Out-Null
        try {
            & $Action
            foreach ($key in $Journal.Keys) {
                $path = Get-Target $key
                if (Test-Path -LiteralPath $path -PathType Leaf) {
                    $Journal.Hashes[$key] = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
                }
            }
            Write-JsonFile (Join-Path $Backup 'pending.json') $Journal
            Rename-Item -LiteralPath (Join-Path $Backup 'pending.json') -NewName $Receipt
            Write-Host "本次操作备份：$Backup"
        } catch {
            Undo-Pending $Backup
            throw
        }
    } finally {
        if ($locked) { $lock.ReleaseMutex() }
        $lock.Dispose()
    }
}
