$Roles = @('IRONCLAD', 'SILENT', 'DEFECT', 'REGENT', 'NECROBINDER', 'FOOL')

$RoleNames = @{
    IRONCLAD = '铁甲战士'; SILENT = '静默猎手'; DEFECT = '故障机器人'
    REGENT = '储君'; NECROBINDER = '亡灵契约师'; FOOL = '愚者'
}
$ModelPage = 'https://github.com/YuuLuo/spirenet/releases'
$ModelPageShown = $false

function Get-MissingModels {
    $files = @()
    if (Test-Path -LiteralPath $ModelRoot -PathType Container) {
        $files = @(Get-ChildItem -LiteralPath $ModelRoot -Filter '*.pt' -File |
            Where-Object { $_.Length -gt 0 -and $_.Name -notmatch 'dread' })
    }
    foreach ($role in $Roles) {
        if (!($files.Name -match "^$role[-_][\w.-]+\.pt$")) { $RoleNames[$role] }
    }
}

function Show-ModelHelp {
    Write-Host "SpireNet 六角色标准权重下载页：$ModelPage"
    Write-Host "手动下载时，请解压并将六份 .pt 文件直接放在：$ModelRoot"
    if ($DryRun -or $script:ModelPageShown) { return }
    $script:ModelPageShown = $true
    try {
        Start-Process -FilePath $ModelPage -ErrorAction Stop
    } catch {
        Write-Warning '无法打开默认浏览器，请复制上面的链接手动访问。'
    }
}

function Get-ModelBundle {
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    $release = Invoke-RestMethod -Uri 'https://api.github.com/repos/YuuLuo/spirenet/releases/latest' -TimeoutSec 30
    $zips = @($release.assets | Where-Object { $_.name -match '\.zip$' -and $_.name -notmatch 'dread' })
    if ($zips.Count -gt 1) { $zips = @($zips | Where-Object { $_.name -match '(six|6)[-_ ]?(roles?|characters?)' }) }
    if ($zips.Count -ne 1 -or $zips[0].browser_download_url -notlike 'https://github.com/YuuLuo/spirenet/releases/download/*') {
        throw '无法唯一确定最新版六角色标准权重附件。'
    }
    $asset = $zips[0]
    if ($asset.digest -notmatch '^sha256:[0-9a-f]{64}$') { throw '上游未提供 ZIP 的 SHA-256。' }
    $files = @($release.assets | Where-Object { $_.name -match '\.pt$' -and $_.name -notmatch 'dread' })
    Write-Host "SpireNet $($release.tag_name) · $($asset.name) · $([Math]::Ceiling($asset.size / 1MB)) MiB"
    return [PSCustomObject]@{ Asset = $asset; Files = $files }
}

function Test-ModelFile($Path, $Asset) {
    if (!$Asset -or $Asset.digest -notmatch '^sha256:[0-9a-f]{64}$' -or !(Test-Path -LiteralPath $Path -PathType Leaf)) {
        return $false
    }
    return ('sha256:' + (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash) -eq $Asset.digest
}

function Save-ModelBundle($Asset, $Output) {
    $ProgressPreference = 'SilentlyContinue'
    Write-Host '正在下载六角色权重…'
    try {
        Invoke-WebRequest -UseBasicParsing -Uri $Asset.browser_download_url -OutFile $Output -TimeoutSec 1800
    } catch {
        if ($Asset.id -notmatch '^\d+$') { throw }
        Write-Warning '直连下载失败，正在通过 GitHub 附件 API 重试…'
        $url = "https://api.github.com/repos/YuuLuo/spirenet/releases/assets/$($Asset.id)"
        Invoke-WebRequest -UseBasicParsing -Uri $url -Headers @{ Accept = 'application/octet-stream' } -OutFile $Output -TimeoutSec 1800
    }
}

function Expand-ModelBundle($Bundle, $Zip, $Output) {
    if (!(Test-ModelFile $Zip $Bundle.Asset)) { throw 'SpireNet 压缩包校验失败，请重新下载。' }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead($Zip)
    try {
        foreach ($role in $Roles) {
            $pattern = "^$role[-_][\w.-]+\.pt$"
            $weights = @($archive.Entries | Where-Object { $_.Name -match $pattern -and $_.Name -notmatch 'dread' })
            if ($weights.Count -ne 1) { throw "权重包中 $role 的标准权重数量异常。" }
            $entry = $weights[0]
            $path = Join-Path $Output $entry.Name
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $path)
            $asset = $Bundle.Files | Where-Object { $_.name -eq $entry.Name }
            if ($asset.digest -and !(Test-ModelFile $path $asset)) { throw "权重校验失败：$($entry.Name)" }
        }
    } finally {
        $archive.Dispose()
    }
}

function Prepare-ModelFiles($ModelZip, $Stage, $Download) {
    $bundle = Get-ModelBundle
    $reuse = @()
    if (!$ModelZip) {
        foreach ($role in $Roles) {
            $assets = @($bundle.Files | Where-Object { $_.name -match "^$role[-_][\w.-]+\.pt$" })
            if ($assets.Count -eq 1 -and (Test-ModelFile (Join-Path $ModelRoot $assets[0].name) $assets[0])) {
                $reuse += $assets[0].name
            }
        }
        if ($reuse.Count -eq $Roles.Count) {
            Write-Host '已校验并复用六份权重。'
            foreach ($name in $reuse) { Copy-Item -LiteralPath (Join-Path $ModelRoot $name) -Destination $Stage }
            return $reuse
        }
        Save-ModelBundle $bundle.Asset $Download
        $ModelZip = $Download
    }
    Expand-ModelBundle $bundle $ModelZip $Stage
    return $reuse
}

function Test-ModelLoad($ServerRoot, $Directory) {
    $start = Join-Path $ServerRoot 'server\start_server.ps1'
    Write-Host '正在检查 Python 环境并逐个加载模型…'
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $start -ModelsDir $Directory -VocabDir (Join-Path $ServerRoot 'vocab') -CheckModels | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "推理环境或模型验证失败，退出码 $LASTEXITCODE。" }
}

function Install-Models($ServerRoot, $ModelZip) {
    $stage = Join-Path $Backup 'model-staging'
    $download = Join-Path $Backup 'spirenet.zip'
    [IO.Directory]::CreateDirectory($ModelRoot) | Out-Null
    [IO.Directory]::CreateDirectory($stage) | Out-Null
    $retry = $false
    try {
        while ($true) {
            $missing = @(Get-MissingModels)
            if ($missing.Count) {
                Write-Warning "缺少模型权重：$($missing -join '、')"
                Show-ModelHelp
            }
            $manual = $false
            if ($Interactive -and ($retry -or ($missing.Count -and !$ModelZip))) {
                $choice = Read-Host '1 自动下载（默认）  2 已手动放入，重新扫描  3 先安装 Mod，稍后补齐'
                if ($choice -eq '3' -or $null -eq $choice) { return $false }
                if ($choice -notin '', '1', '2') { continue }
                $manual = $choice -eq '2'
                if ($manual -and @(Get-MissingModels).Count) { continue }
                $ModelZip = $null
            }
            try {
                if ($manual) {
                    Test-ModelLoad $ServerRoot $ModelRoot
                    return $true
                }
                $reuse = @(Prepare-ModelFiles $ModelZip $stage $download)
                Test-ModelLoad $ServerRoot $stage
                break
            } catch {
                Write-Warning "权重准备未完成：$($_.Exception.Message)"
                Show-ModelHelp
                if (!$Interactive) { return $false }
                $retry = $true
                Get-ChildItem -LiteralPath $stage -File -Filter '*.pt' | Remove-Item -Force
            }
        }

        # 文件替换失败须交由外层安装事务回滚。
        foreach ($file in Get-ChildItem -LiteralPath $stage -Filter '*.pt' -File) {
            $role = ($file.Name -split '[-_]')[0]
            foreach ($old in Get-ChildItem -LiteralPath $ModelRoot -File -Filter '*.pt') {
                if ($old.Name -match "^$role[-_][\w.-]+\.pt$" -and $old.Name -notmatch 'dread' -and $old.Name -ne $file.Name) {
                    Save-Original $old.Name
                    Remove-Item -LiteralPath $old.FullName
                }
            }
            if ($file.Name -notin $reuse) {
                Save-Original $file.Name
                Copy-Item -LiteralPath $file.FullName -Destination $ModelRoot -Force
            }
        }
        return $true
    } finally {
        if (Test-Path -LiteralPath $download) { Remove-Item -LiteralPath $download -Force }
        foreach ($file in Get-ChildItem -LiteralPath $stage -File -Filter '*.pt') {
            Remove-Item -LiteralPath $file.FullName -Force
        }
        [IO.Directory]::Delete($stage)
    }
}
