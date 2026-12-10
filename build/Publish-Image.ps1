#!/usr/bin/env pwsh
<#
.SYNOPSIS
    用项目的 Dockerfile 构建认证服务镜像，默认加载到本机 Docker。
.DESCRIPTION
    -Archive 额外生成 docker load 可读的 gzip 归档；-Push 推送到指定仓库（先 docker login）。
    -SkipLocal 可与上述两项组合，不加载本机标签。所有模式均需要可用的 Docker Buildx 构建器。
.EXAMPLE
    pwsh ./build/Publish-Image.ps1 -Archive -SkipLocal
.EXAMPLE
    pwsh ./build/Publish-Image.ps1 -Push -Tag v1
#>
[CmdletBinding()]
param(
    [string]$Tag = 'latest',
    [string]$Repository = 'velashell/identity',
    [string]$OutputDir = $PSScriptRoot,
    [string]$Registry = 'harbor.easilynet.top',
    [switch]$Push,
    [switch]$Archive,
    [switch]$SkipLocal,
    [string]$Configuration = 'Release'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($SkipLocal -and -not ($Archive -or $Push)) { throw '-SkipLocal 必须搭配 -Archive 或 -Push。' }
if ($Push -and [string]::IsNullOrWhiteSpace($Registry)) { throw '-Push 需要非空的 Registry。' }

$root = Split-Path -Parent $PSScriptRoot
$image = "${Repository}:$Tag"
$remote = "$($Registry.TrimEnd('/'))/$image"
$build = @('buildx', 'build', '--file', (Join-Path $root 'src/VelaShell.Identity/Dockerfile'), '--build-arg', "BUILD_CONFIGURATION=$Configuration")
if (Get-Command git -ErrorAction SilentlyContinue) {
    $revision = git -C $root rev-parse --short HEAD 2>$null
    if ($LASTEXITCODE -eq 0) {
        if (git -C $root status --porcelain) { $revision = "$revision-dirty" }
        $build += @('--label', "org.opencontainers.image.revision=$revision", '--label', 'org.opencontainers.image.source=https://github.com/VelaShell/velashell-identity')
    }
}

function Invoke-Docker([string[]]$Arguments) {
    & docker @Arguments
    if ($LASTEXITCODE -ne 0) { throw "docker $($Arguments[0]) 失败（退出码 $LASTEXITCODE）。" }
}

if ($Archive) {
    $dir = (New-Item -ItemType Directory -Force -Path $OutputDir).FullName
    $archivePath = Join-Path $dir 'velashell-identity.tar.gz'
    $tar = [IO.Path]::GetTempFileName()
    $partial = "$archivePath.$([guid]::NewGuid()).tmp"
    try {
        Invoke-Docker ($build + @('--tag', $image, '--output', "type=docker,dest=$tar", $root))
        $inputFile = [IO.File]::OpenRead($tar)
        try {
            $file = [IO.File]::Create($partial)
            try {
                $gzip = [IO.Compression.GZipStream]::new($file, [IO.Compression.CompressionMode]::Compress)
                try { $inputFile.CopyTo($gzip) } finally { $gzip.Dispose() }
            } finally { $file.Dispose() }
        } finally { $inputFile.Dispose() }
        [IO.File]::Move($partial, $archivePath, $true)
        Write-Host "已导出：$archivePath"
        if (-not $SkipLocal) { Invoke-Docker @('load', '--input', $tar) }
    } finally {
        [IO.File]::Delete($tar)
        [IO.File]::Delete($partial)
    }
} elseif (-not $SkipLocal) {
    Invoke-Docker ($build + @('--tag', $image, '--load', $root))
}

if ($Push) {
    if ($SkipLocal) {
        Invoke-Docker ($build + @('--tag', $remote, '--push', $root))
    } else {
        Invoke-Docker @('tag', $image, $remote)
        Invoke-Docker @('push', $remote)
    }
    Write-Host "已推送：$remote"
}
