[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$GameDir,
    [string]$AdvisorRoot = (Join-Path (Split-Path -Parent $PSScriptRoot) 'spire-advisor'),
    [switch]$SkipBuild,
    [ValidateSet('public', 'public-beta')][string]$Branch = 'public-beta'
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$game = Get-Content -LiteralPath (Join-Path $GameDir 'release_info.json') -Encoding UTF8 -Raw | ConvertFrom-Json
$mod = Get-Content -LiteralPath (Join-Path $root 'Sts2McpTeammate.json') -Encoding UTF8 -Raw | ConvertFrom-Json
$coop = $Branch -eq 'public-beta'
$target = if ($coop) { "v$($mod.min_game_version)" } else { 'v0.111.1' }
if ($game.version -ne $target) { throw "Expected STS2 $target; installed $($game.version)." }
$name = "Sts2McpTeammate-v$($mod.version)-STS2-$target"
$buildDir = Join-Path $root 'dist\Sts2McpTeammate'
if (!$coop) {
    $name = "Sts2McpTeammate-v$($mod.version)-public-$target"
    $buildDir = Join-Path $root 'dist\public\Sts2McpTeammate'
}
if ($coop) {
    $AdvisorRoot = (Resolve-Path -LiteralPath $AdvisorRoot).ProviderPath
    $source = Get-Content -LiteralPath (Join-Path $AdvisorRoot 'mod\SpireAdvisor.json') -Encoding UTF8 -Raw | ConvertFrom-Json
    if ($source.version -ne '1.9.0-coop.1' -or "v$($source.min_game_version)" -ne $target) {
        throw '请使用 Auexc/spire-advisor 的 v1.9.0-coop.1 标签。'
    }
}
if (!$SkipBuild) {
    & (Join-Path $root 'build.ps1') -GameDir $GameDir -Branch $Branch
    if ($coop) {
        $data = Join-Path $GameDir 'data_sts2_windows_x86_64'
        $refs = Join-Path $root 'obj\advisor-refs'
        [IO.Directory]::CreateDirectory($refs) | Out-Null
        foreach ($file in '0Harmony.dll','GodotSharp.dll') {
            Copy-Item -LiteralPath (Join-Path $data $file) -Destination $refs -Force
        }
        & dotnet run --project (Join-Path $AdvisorRoot 'scripts\Publicizer') -c Release -- (Join-Path $data 'sts2.dll') (Join-Path $refs 'sts2.publicized.dll')
        if ($LASTEXITCODE -ne 0) { throw '生成编译引用失败。' }
        & (Join-Path $AdvisorRoot 'scripts\build_mod.ps1') -RefsDir $refs
    }
}

$release = Join-Path $root 'release'
[IO.Directory]::CreateDirectory($release) | Out-Null
$staging = Join-Path $release ('.stage-' + [guid]::NewGuid())
$bundle = Join-Path $staging $name
$dest = Join-Path $bundle 'mods\Sts2McpTeammate'
$skills = Join-Path $bundle 'skill\sts2-coop-strategist'
$licenses = Join-Path $bundle 'licenses'
foreach ($dir in $dest,$skills,$licenses) { [IO.Directory]::CreateDirectory($dir) | Out-Null }
$compiled = Get-Content -LiteralPath (Join-Path $buildDir 'Sts2McpTeammate.json') -Encoding UTF8 -Raw | ConvertFrom-Json
if ($compiled.version -ne $mod.version -or "v$($compiled.min_game_version)" -ne $target) { throw '队友构建版本不匹配。' }
foreach ($ext in 'json','dll') {
    Copy-Item -LiteralPath (Join-Path $buildDir "Sts2McpTeammate.$ext") -Destination $dest
}
Copy-Item -LiteralPath (Join-Path $root 'LICENSE') -Destination (Join-Path $licenses 'Sts2McpTeammate-LICENSE')
if ($coop) {
    $advisor = Join-Path $AdvisorRoot 'dist\SpireAdvisor'
    foreach ($file in 'SpireAdvisor.dll','SpireAdvisor.json','server\start_server.ps1','server\advisor_server.py','server\requirements.txt','server\spire\vocab.py','vocab\vocab.json','vocab\catalog.json') {
        if (!(Test-Path -LiteralPath (Join-Path $advisor $file))) { throw "Missing $file" }
    }
    $manifest = Get-Content -LiteralPath (Join-Path $advisor 'SpireAdvisor.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($manifest.version -ne $source.version -or $manifest.min_game_version -ne $source.min_game_version) { throw '顾问构建版本不匹配。' }
    $advisorDest = Join-Path $bundle 'mods\SpireAdvisor'
    foreach ($file in Get-ChildItem -LiteralPath $advisor -File -Recurse) {
        $relative = $file.FullName.Substring($advisor.Length + 1)
        if ($relative -match '\\__pycache__\\.*\.pyc$') { continue }
        if ($relative -notmatch '^(SpireAdvisor\.(dll|json)|server\\(spire\\)?[\w.-]+\.(py|sh|ps1)|server\\requirements\.txt|vocab\\(v01131\\)?[\w.-]+\.json)$') {
            throw "顾问输出包含意外文件，请重新构建：$relative"
        }
        # 游戏会将 mods 下所有 .json 当作 Mod 清单，评分表的数字版本会触发反序列化错误。
        if ($file.Name -eq 'removal-ratings.json') {
            $relative = [IO.Path]::ChangeExtension($relative, '.dat')
        }
        $to = Join-Path $advisorDest $relative
        [IO.Directory]::CreateDirectory((Split-Path -Parent $to)) | Out-Null
        Copy-Item -LiteralPath $file.FullName -Destination $to
    }
    Copy-Item -LiteralPath (Join-Path $AdvisorRoot 'LICENSE') -Destination (Join-Path $licenses 'SpireAdvisor-LICENSE')
}
Copy-Item -LiteralPath (Join-Path $root 'skill\sts2-coop-strategist\SKILL.md') -Destination $skills
foreach ($file in 'install.ps1','uninstall.ps1','installer-common.ps1','models.ps1','一键安装.bat','一键卸载.bat') {
    Copy-Item -LiteralPath (Join-Path $root "scripts\$file") -Destination $bundle
}
foreach ($file in 'README.md','详细安装说明.md','test_mcp.py') {
    Copy-Item -LiteralPath (Join-Path $root $file) -Destination $bundle
}
[IO.Directory]::CreateDirectory((Join-Path $bundle 'docs\images')) | Out-Null
Copy-Item -LiteralPath (Join-Path $root 'docs\images\ai-teammate-settings.jpg') -Destination (Join-Path $bundle 'docs\images')
Copy-Item -LiteralPath (Join-Path $root 'LICENSE') -Destination $bundle
$guide = if ($coop) {
    "仅支持 Windows 游戏 $target。完整解压后双击「一键安装.bat」即可全量安装队友 Mod、多人版 SpireAdvisor、推理环境、六角色权重和联机策略 Skill。安装器会自动配置检测到的 Codex CLI 和 Antigravity，其他 MCP 客户端可按提示手动接入。版本不匹配时可选择强制安装。缺少权重时会打开下载页，可自动下载、手动补齐或先安装 Mod。详细步骤见《详细安装说明.md》。"
} else { '旧版开发构建。运行 install.ps1 -Mode Mcp -Client Manual。' }
[IO.File]::WriteAllText((Join-Path $bundle '安装说明.txt'), $guide, [Text.UTF8Encoding]::new($true))
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = Join-Path $release "$name.zip"
$draft = Join-Path $staging "$name.zip"
[IO.Compression.ZipFile]::CreateFromDirectory($bundle, $draft, 'Optimal', $true)
$hash = (Get-FileHash -LiteralPath $draft -Algorithm SHA256).Hash.ToLowerInvariant()
$finalDir = Join-Path $release $name
if (Test-Path -LiteralPath $finalDir) {
    $item = Get-Item -LiteralPath $finalDir
    if ($item.Parent.FullName -ne $release -or $item.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or
        (Get-ChildItem -LiteralPath $finalDir -Force -Recurse -Attributes ReparsePoint | Select-Object -First 1)) {
        throw "Unexpected release path: $finalDir"
    }
    Remove-Item -LiteralPath $item.FullName -Recurse -Force
}
[IO.Directory]::Move($bundle, $finalDir)
Move-Item -LiteralPath $draft -Destination $zip -Force
[IO.Directory]::Delete($staging)
[IO.File]::WriteAllText("$zip.sha256", "$hash  $name.zip", [Text.Encoding]::ASCII)
Write-Host "Release: $zip ($hash)"
