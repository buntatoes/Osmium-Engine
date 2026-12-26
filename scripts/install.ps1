# SPDX-License-Identifier: Apache-2.0
# Copyright 2026 buntatoes
#
# Build and install Osmium Engine (osmium.exe, osmium_player.exe,
# osmium_agent_runner.exe, osmium_editor.exe, osmium_core.dll, optional
# osmium_jolt.dll, shaders, and samples) into -Prefix (default:
# %LOCALAPPDATA%\Programs\OsmiumEngine), and add <Prefix>\bin to user PATH.
#
# Remote usage:
#   irm https://raw.githubusercontent.com/buntatoes/Osmium-Engine/main/scripts/install.ps1 | iex
# Local checkout usage:
#   .\scripts\install.ps1 -Local [-Prefix DIR] [-Offline] [-NoPath]

[CmdletBinding()]
param(
  [string]$Prefix = "",
  [switch]$Local,
  [switch]$Offline,
  [switch]$NoPath
)

$ErrorActionPreference = "Stop"

$RepoUrl = if ($env:OSMIUM_REPO) { $env:OSMIUM_REPO } else { "https://github.com/buntatoes/Osmium-Engine.git" }
$ArchiveUrl = if ($env:OSMIUM_ZIP) { $env:OSMIUM_ZIP } else { "https://github.com/buntatoes/Osmium-Engine/archive/refs/heads/main.zip" }
$HInstallUrl = "https://h-lang.dev/install.ps1"

if ([string]::IsNullOrWhiteSpace($Prefix)) {
  if ($env:OSMIUM_PREFIX) {
    $Prefix = $env:OSMIUM_PREFIX
  } elseif ($env:LOCALAPPDATA) {
    $Prefix = Join-Path $env:LOCALAPPDATA "Programs\OsmiumEngine"
  } else {
    $Prefix = Join-Path $HOME ".local\share\osmium-engine"
  }
}

function Add-PathIfPresent {
  param([string]$Dir)
  if ($Dir -and (Test-Path $Dir) -and (($env:PATH -split ";") -notcontains $Dir)) {
    $env:PATH = "$Dir;$env:PATH"
  }
}

Add-PathIfPresent (Join-Path $Prefix "bin")
Add-PathIfPresent (Join-Path $HOME ".local\bin")
if ($env:LOCALAPPDATA) {
  Add-PathIfPresent (Join-Path $env:LOCALAPPDATA "Programs\h-lang\bin")
}

$hlcCmd = Get-Command hlc.exe -ErrorAction SilentlyContinue
if (-not $hlcCmd) {
  $hlcCmd = Get-Command hlc -ErrorAction SilentlyContinue
}
if (-not $hlcCmd) {
  if ($Offline) {
    throw "osmium install: 'hlc' not found in PATH (and -Offline was set)."
  }
  Write-Host "Installing H compiler (hlc)..."
  Invoke-RestMethod -Uri $HInstallUrl | Invoke-Expression
  Add-PathIfPresent (Join-Path $HOME ".local\bin")
  if ($env:LOCALAPPDATA) {
    Add-PathIfPresent (Join-Path $env:LOCALAPPDATA "Programs\h-lang\bin")
  }
  $hlcCmd = Get-Command hlc.exe -ErrorAction SilentlyContinue
  if (-not $hlcCmd) {
    $hlcCmd = Get-Command hlc -ErrorAction SilentlyContinue
  }
  if (-not $hlcCmd) {
    throw "osmium install: 'hlc' still not found after installing H."
  }
}

$ccCmd = Get-Command cl.exe -ErrorAction SilentlyContinue
if (-not $ccCmd) { $ccCmd = Get-Command clang.exe -ErrorAction SilentlyContinue }
if (-not $ccCmd) { $ccCmd = Get-Command gcc.exe -ErrorAction SilentlyContinue }
if (-not $ccCmd) {
  throw "osmium install: a C compiler/linker (MSVC cl.exe, clang.exe, or gcc.exe) is required. Run from a Visual Studio Developer PowerShell if using MSVC."
}

function Test-OsmiumRoot {
  param([string]$Dir)
  if (-not $Dir) { return $false }
  return (Test-Path (Join-Path $Dir "native\h_engine\engine.hln")) -and
         (Test-Path (Join-Path $Dir "tools\osmium_cli\main.hln"))
}

$ScriptRoot = ""
if ($PSScriptRoot) {
  $cand = Split-Path -Parent $PSScriptRoot
  if (Test-OsmiumRoot $cand) {
    $ScriptRoot = $cand
  }
}

$TempDir = ""
$SrcDir = ""
try {
  if ($Local) {
    if ($ScriptRoot) {
      $SrcDir = $ScriptRoot
    } elseif (Test-OsmiumRoot (Get-Location).Path) {
      $SrcDir = (Get-Location).Path
    } else {
      throw "osmium install: -Local specified, but Osmium Engine source tree was not found."
    }
  } elseif ($ScriptRoot) {
    $SrcDir = $ScriptRoot
  } else {
    if ($Offline) {
      throw "osmium install: cannot download source when -Offline is set (use -Local inside a checkout)."
    }
    $TempDir = Join-Path ([System.IO.Path]::GetTempPath()) ("osmium-install-" + [guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Force -Path $TempDir | Out-Null

    $gitCmd = Get-Command git.exe -ErrorAction SilentlyContinue
    if (-not $gitCmd) { $gitCmd = Get-Command git -ErrorAction SilentlyContinue }
    if ($gitCmd) {
      Write-Host "Cloning Osmium Engine from $RepoUrl..."
      & $gitCmd.Source clone --depth 1 $RepoUrl (Join-Path $TempDir "Osmium-Engine")
      if ($LASTEXITCODE -ne 0) {
        throw "osmium install: git clone failed (exit $LASTEXITCODE)."
      }
      $SrcDir = Join-Path $TempDir "Osmium-Engine"
    } else {
      Write-Host "Downloading Osmium Engine source archive..."
      $zipPath = Join-Path $TempDir "osmium.zip"
      Invoke-WebRequest -Uri $ArchiveUrl -OutFile $zipPath -UseBasicParsing
      Expand-Archive -Path $zipPath -DestinationPath $TempDir -Force
      $extracted = Get-ChildItem -Path $TempDir -Directory | Where-Object { Test-OsmiumRoot $_.FullName } | Select-Object -First 1
      if (-not $extracted) {
        throw "osmium install: downloaded archive did not contain an Osmium Engine source tree."
      }
      $SrcDir = $extracted.FullName
    }
  }

  $hlpkgCmd = Get-Command hlpkg.exe -ErrorAction SilentlyContinue
  if (-not $hlpkgCmd) { $hlpkgCmd = Get-Command hlpkg -ErrorAction SilentlyContinue }
  $editorDir = Join-Path $SrcDir "tools\osmium_editor"
  if ((-not $Offline) -and $hlpkgCmd -and (Test-Path (Join-Path $editorDir "h.lock"))) {
    Push-Location $editorDir
    try {
      & $hlpkgCmd.Source sync --locked *> $null
      if ($LASTEXITCODE -ne 0) {
        & $hlpkgCmd.Source sync *> $null
      }
    } finally {
      Pop-Location
    }
  }

  $hllibsDir = $env:HLLIBS_DIR
  if (-not $hllibsDir -or -not (Test-Path (Join-Path $hllibsDir "hlgui\src"))) {
    $sib = Join-Path (Split-Path -Parent $SrcDir) "hllibs"
    if (Test-Path (Join-Path $sib "hlgui\src")) {
      $hllibsDir = (Resolve-Path $sib).Path
    } else {
      $cacheRoots = @()
      if ($env:LOCALAPPDATA) { $cacheRoots += (Join-Path $env:LOCALAPPDATA "h\pkg") }
      if ($env:XDG_CACHE_HOME) { $cacheRoots += (Join-Path $env:XDG_CACHE_HOME "h\pkg") }
      $cacheRoots += (Join-Path $HOME ".cache\h\pkg")
      foreach ($cr in $cacheRoots) {
        if (Test-Path $cr) {
          $cand = Get-ChildItem -Path $cr -Directory -Filter "hllibs-*" -ErrorAction SilentlyContinue |
            Where-Object {
              (Test-Path (Join-Path $_.FullName "hlgui\src")) -and
              (Test-Path (Join-Path $_.FullName "hlgraphics\src")) -and
              (Test-Path (Join-Path $_.FullName "hlwin\src"))
            } | Select-Object -First 1
          if ($cand) {
            $hllibsDir = $cand.FullName
            break
          }
        }
      }
    }
  }

  Write-Host "Building Osmium CLI..."
  $buildBin = Join-Path $SrcDir "build\bin"
  New-Item -ItemType Directory -Force -Path $buildBin | Out-Null
  $osmiumExe = Join-Path $buildBin "osmium.exe"
  & $hlcCmd.Source build -O2 -I (Join-Path $SrcDir "tools\osmium_cli") (Join-Path $SrcDir "tools\osmium_cli\main.hln") -o $osmiumExe
  if ($LASTEXITCODE -ne 0) {
    throw "osmium install: failed to build osmium CLI (exit $LASTEXITCODE)."
  }

  $buildArgs = @("build")
  if ($Offline -and -not $hllibsDir) {
    Write-Host "note: hllibs cache not found in -Offline mode; skipping osmium_editor build"
    $buildArgs += "--skip-editor"
  }

  Write-Host "Building Osmium Engine runtime and tools..."
  Push-Location $SrcDir
  try {
    $prevOffline = $env:OSMIUM_OFFLINE
    $prevHllibs = $env:HLLIBS_DIR
    $env:OSMIUM_OFFLINE = if ($Offline) { "1" } else { "0" }
    $env:HLLIBS_DIR = if ($hllibsDir) { $hllibsDir } else { "" }
    try {
      & $osmiumExe @buildArgs
      if ($LASTEXITCODE -ne 0) {
        throw "osmium install: osmium build failed (exit $LASTEXITCODE)."
      }
    } finally {
      $env:OSMIUM_OFFLINE = $prevOffline
      $env:HLLIBS_DIR = $prevHllibs
    }
  } finally {
    Pop-Location
  }

  $instBin = Join-Path $Prefix "bin"
  New-Item -ItemType Directory -Force -Path $instBin | Out-Null

  $requiredBins = @("osmium.exe", "osmium_player.exe", "osmium_agent_runner.exe", "osmium_core.dll")
  foreach ($name in $requiredBins) {
    $srcPath = Join-Path $buildBin $name
    if (-not (Test-Path $srcPath)) {
      throw "osmium install: expected build output '$srcPath' was not found."
    }
    Copy-Item -Path $srcPath -Destination (Join-Path $instBin $name) -Force
  }

  $optionalBins = @("osmium_jolt.dll", "osmium_editor.exe")
  foreach ($name in $optionalBins) {
    $srcPath = Join-Path $buildBin $name
    if (Test-Path $srcPath) {
      Copy-Item -Path $srcPath -Destination (Join-Path $instBin $name) -Force
    }
  }

  $shaderSrc = Join-Path $buildBin "shaders"
  if (-not (Test-Path $shaderSrc)) {
    $shaderSrc = Join-Path $SrcDir "build\shaders"
  }
  if (Test-Path $shaderSrc) {
    $shaderDst = Join-Path $instBin "shaders"
    if (Test-Path $shaderDst) { Remove-Item -Recurse -Force $shaderDst }
    Copy-Item -Path $shaderSrc -Destination $shaderDst -Recurse -Force
  }

  $samplesSrc = Join-Path $SrcDir "samples"
  if (Test-Path $samplesSrc) {
    $samplesDst = Join-Path $Prefix "samples"
    if (Test-Path $samplesDst) { Remove-Item -Recurse -Force $samplesDst }
    Copy-Item -Path $samplesSrc -Destination $samplesDst -Recurse -Force
    foreach ($stale in @(
      "sandbox_2d\scripts\bin", "sandbox_2d\scripts\obj",
      "open_world_sandbox\scripts\bin", "open_world_sandbox\scripts\obj"
    )) {
      $p = Join-Path $samplesDst $stale
      if (Test-Path $p) { Remove-Item -Recurse -Force $p }
    }
  }

  $logoSrc = Join-Path $SrcDir "assets\osmium-logo.png"
  if (Test-Path $logoSrc) {
    $assetsDst = Join-Path $Prefix "assets"
    New-Item -ItemType Directory -Force -Path $assetsDst | Out-Null
    Copy-Item -Path $logoSrc -Destination (Join-Path $assetsDst "osmium-logo.png") -Force
  }

  foreach ($doc in @("LICENSE", "THIRD_PARTY_LICENSES.md")) {
    $docSrc = Join-Path $SrcDir $doc
    if (Test-Path $docSrc) {
      Copy-Item -Path $docSrc -Destination (Join-Path $Prefix $doc) -Force
    }
  }

  if (-not $NoPath) {
    $userPath = [Environment]::GetEnvironmentVariable("PATH", "User")
    $parts = if ($userPath) { $userPath -split ";" | Where-Object { $_ -ne "" } } else { @() }
    if ($parts -notcontains $instBin) {
      $newPath = ($parts + $instBin) -join ";"
      [Environment]::SetEnvironmentVariable("PATH", $newPath, "User")
      Write-Host "Added $instBin to user PATH. Restart your terminal to pick it up."
    }
  }

  Write-Host "Installed Osmium Engine binaries to $instBin"
  Write-Host "Installed samples and licenses to $Prefix"
} finally {
  if ($TempDir -and (Test-Path $TempDir)) {
    Remove-Item -Recurse -Force $TempDir -ErrorAction SilentlyContinue
  }
}
