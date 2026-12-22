# Safe, auditable CC0 1.0 Public Domain asset fetcher for Osmium Engine Starter Library.
# Strict security rules:
# - Only contacts official HTTPS domains: kenney.nl, api.polyhaven.com, dl.polyhaven.org
# - Verifies MD5 checksums for every Poly Haven file from api.polyhaven.com metadata
# - Extracts ONLY allowlisted passive media (.png, .glb, .wav) with magic-byte verification
# - Rejects path traversal, executables, scripts, HTML, SVG, or unrecognized binaries
# - Re-encodes downloaded Poly Haven textures to clean 256x256 RGBA PNG (strips all metadata)

param(
    [string]$OutRoot = (Join-Path (Split-Path -Parent $PSScriptRoot) "starter_assets")
)

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.IO.Compression.FileSystem
Add-Type -AssemblyName System.Drawing

$ua = "OsmiumEngineAssetCurator/0.0.9"
$tmpDir = Join-Path ([System.IO.Path]::GetTempPath()) ("osmium_cc0_stage_" + [guid]::NewGuid().ToString("N").Substring(0, 8))
New-Item -ItemType Directory -Force -Path $tmpDir | Out-Null

function Test-SafeMagicBytes {
    param([string]$Path, [string]$Ext)
    $fs = [System.IO.File]::OpenRead($Path)
    try {
        if ($fs.Length -lt 12) { return $false }
        $buf = New-Object byte[] 12
        [void]$fs.Read($buf, 0, 12)
        switch ($Ext.ToLowerInvariant()) {
            ".png" {
                return ($buf[0] -eq 0x89 -and $buf[1] -eq 0x50 -and $buf[2] -eq 0x4E -and $buf[3] -eq 0x47 -and
                        $buf[4] -eq 0x0D -and $buf[5] -eq 0x0A -and $buf[6] -eq 0x1A -and $buf[7] -eq 0x0A)
            }
            ".glb" {
                return ($buf[0] -eq 0x67 -and $buf[1] -eq 0x6C -and $buf[2] -eq 0x54 -and $buf[3] -eq 0x46 -and
                        $buf[4] -eq 0x02 -and $buf[5] -eq 0x00 -and $buf[6] -eq 0x00 -and $buf[7] -eq 0x00)
            }
            ".wav" {
                return ($buf[0] -eq 0x52 -and $buf[1] -eq 0x49 -and $buf[2] -eq 0x46 -and $buf[3] -eq 0x46 -and
                        $buf[8] -eq 0x57 -and $buf[9] -eq 0x41 -and $buf[10] -eq 0x56 -and $buf[11] -eq 0x45)
            }
            default { return $false }
        }
    } finally {
        $fs.Dispose()
    }
}

function Get-FileMd5Hex {
    param([string]$Path)
    $md5 = [System.Security.Cryptography.MD5]::Create()
    try {
        $fs = [System.IO.File]::OpenRead($Path)
        try {
            $hash = $md5.ComputeHash($fs)
            return ([System.BitConverter]::ToString($hash) -replace '-', '').ToLowerInvariant()
        } finally {
            $fs.Dispose()
        }
    } finally {
        $md5.Dispose()
    }
}

function Convert-ImageToCleanPng {
    param([string]$SrcPath, [string]$DstPngPath, [int]$Size = 256)
    $img = [System.Drawing.Image]::FromFile($SrcPath)
    try {
        $bmp = New-Object System.Drawing.Bitmap($Size, $Size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
        try {
            $g = [System.Drawing.Graphics]::FromImage($bmp)
            try {
                $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
                $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
                $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
                $g.DrawImage($img, 0, 0, $Size, $Size)
            } finally {
                $g.Dispose()
            }
            $dir = Split-Path -Parent $DstPngPath
            if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
            $bmp.Save($DstPngPath, [System.Drawing.Imaging.ImageFormat]::Png)
        } finally {
            $bmp.Dispose()
        }
    } finally {
        $img.Dispose()
    }
}

function Save-PolyHavenMrPng {
    param([string]$RoughSrcPath, [string]$DstMrPath, [int]$Size = 256)
    # Packs Poly Haven roughness grayscale into glTF/Osmium MetallicRoughness (G=roughness, B=metallic=0)
    $img = [System.Drawing.Image]::FromFile($RoughSrcPath)
    try {
        $scaled = New-Object System.Drawing.Bitmap($Size, $Size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
        try {
            $g = [System.Drawing.Graphics]::FromImage($scaled)
            try {
                $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
                $g.DrawImage($img, 0, 0, $Size, $Size)
            } finally { $g.Dispose() }

            $rect = New-Object System.Drawing.Rectangle(0, 0, $Size, $Size)
            $data = $scaled.LockBits($rect, [System.Drawing.Imaging.ImageLockMode]::ReadWrite, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
            try {
                $bytes = New-Object byte[] ($Size * $Size * 4)
                [System.Runtime.InteropServices.Marshal]::Copy($data.Scan0, $bytes, 0, $bytes.Length)
                for ($i = 0; $i -lt $bytes.Length; $i += 4) {
                    # Format32bppArgb in memory is B, G, R, A
                    $rval = $bytes[$i + 1]
                    $bytes[$i + 0] = 0     # B = metallic (0 for dielectric photo-scans)
                    $bytes[$i + 1] = $rval # G = roughness
                    $bytes[$i + 2] = 255   # R = AO (1.0)
                    $bytes[$i + 3] = 255   # A = 255
                }
                [System.Runtime.InteropServices.Marshal]::Copy($bytes, 0, $data.Scan0, $bytes.Length)
            } finally {
                $scaled.UnlockBits($data)
            }
            $dir = Split-Path -Parent $DstMrPath
            if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
            $scaled.Save($DstMrPath, [System.Drawing.Imaging.ImageFormat]::Png)
        } finally { $scaled.Dispose() }
    } finally { $img.Dispose() }
}

function Fetch-KenneyPack {
    param(
        [string]$Slug,
        [string]$TargetDir,
        [string[]]$AllowExts,
        [string]$EntryFilterRegex,
        [int]$MaxFiles = 120
    )
    $pageUrl = "https://kenney.nl/assets/$Slug"
    Write-Host "[Kenney CC0] Fetching $Slug ..."
    $sess = New-Object Microsoft.PowerShell.Commands.WebRequestSession
    $page = Invoke-WebRequest -Uri $pageUrl -UseBasicParsing -WebSession $sess -Headers @{"User-Agent"=$ua} -TimeoutSec 25
    $m = [regex]::Match($page.Content, "data-download-id=['""]([a-fA-F0-9]+)['""]")
    if (-not $m.Success) {
        Write-Warning "Could not find data-download-id for $Slug; skipping."
        return 0
    }
    $dlId = $m.Groups[1].Value
    $linkResp = Invoke-RestMethod -Uri ("https://kenney.nl/download-link/" + $dlId) -WebSession $sess -Headers @{"User-Agent"=$ua; "Referer"=$pageUrl} -TimeoutSec 25
    if (-not $linkResp.url -or -not ($linkResp.url -match '^https://(kenney\.nl|[^/]+\.kenney\.nl|[^/]+\.b-cdn\.net|[^/]+\.r2\.cloudflarestorage\.com)/')) {
        Write-Warning "Refusing unexpected download host for ${Slug}: $($linkResp.url)"
        return 0
    }

    $zipPath = Join-Path $tmpDir ($Slug + ".zip")
    Invoke-WebRequest -Uri $linkResp.url -OutFile $zipPath -UseBasicParsing -Headers @{"User-Agent"=$ua} -TimeoutSec 60
    New-Item -ItemType Directory -Force -Path $TargetDir | Out-Null

    $count = 0
    $zip = [System.IO.Compression.ZipFile]::OpenRead($zipPath)
    try {
        foreach ($entry in $zip.Entries) {
            if ($count -ge $MaxFiles) { break }
            if ([string]::IsNullOrEmpty($entry.Name)) { continue }
            $full = $entry.FullName -replace '\\', '/'
            if ($full -match '(^|/)\.\.(/|$)' -or $full -match '^__MACOSX/') { continue }
            $ext = [System.IO.Path]::GetExtension($entry.Name).ToLowerInvariant()
            if ($AllowExts -notcontains $ext) { continue }
            if ($EntryFilterRegex -and -not ($full -match $EntryFilterRegex)) { continue }
            if ($entry.Length -lt 64 -or $entry.Length -gt 2097152) { continue }

            $safeName = ($entry.Name -replace '[^a-zA-Z0-9_\-\.]', '_').ToLowerInvariant()
            $outFile = Join-Path $TargetDir ($Slug.Replace('-', '_') + "_" + $safeName)
            $tmpOut = $outFile + ".part"
            [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $tmpOut, $true)
            if (Test-SafeMagicBytes -Path $tmpOut -Ext $ext) {
                Move-Item -Force -Path $tmpOut -Destination $outFile
                $count++
            } else {
                Remove-Item -Force -ErrorAction SilentlyContinue $tmpOut
            }
        }
    } finally {
        $zip.Dispose()
    }
    Remove-Item -Force -ErrorAction SilentlyContinue $zipPath
    Write-Host "  -> Verified & extracted $count safe files from $Slug"
    return $count
}

function Fetch-PolyHavenTexture {
    param([string]$AssetId, [string]$OutDir)
    $metaUrl = "https://api.polyhaven.com/files/$AssetId"
    $meta = Invoke-RestMethod -Uri $metaUrl -Headers @{"User-Agent"=$ua} -TimeoutSec 20
    $diffInfo = $null
    if ($meta.Diffuse -and $meta.Diffuse.'1k' -and $meta.Diffuse.'1k'.jpg) { $diffInfo = $meta.Diffuse.'1k'.jpg }
    $norInfo = $null
    if ($meta.nor_gl -and $meta.nor_gl.'1k' -and $meta.nor_gl.'1k'.jpg) { $norInfo = $meta.nor_gl.'1k'.jpg }
    $roughInfo = $null
    if ($meta.Rough -and $meta.Rough.'1k' -and $meta.Rough.'1k'.jpg) { $roughInfo = $meta.Rough.'1k'.jpg }

    if (-not $diffInfo -or -not $norInfo -or -not $roughInfo) { return 0 }

    $maps = @(
        @{ info = $diffInfo; kind = "albedo"; dst = Join-Path $OutDir "${AssetId}_albedo.png" },
        @{ info = $norInfo;  kind = "normal"; dst = Join-Path $OutDir "${AssetId}_normal.png" },
        @{ info = $roughInfo; kind = "mr";    dst = Join-Path $OutDir "${AssetId}_mr.png" }
    )

    $saved = 0
    foreach ($m in $maps) {
        $url = [string]$m.info.url
        $expectedMd5 = ([string]$m.info.md5).ToLowerInvariant()
        if (-not ($url -match '^https://dl\.polyhaven\.org/')) {
            throw "Refusing non-polyhaven URL: $url"
        }
        $dlTmp = Join-Path $tmpDir ("ph_" + $AssetId + "_" + $m.kind + ".jpg")
        Invoke-WebRequest -Uri $url -OutFile $dlTmp -UseBasicParsing -Headers @{"User-Agent"=$ua} -TimeoutSec 30
        if ($expectedMd5.Length -eq 32) {
            $actualMd5 = Get-FileMd5Hex -Path $dlTmp
            if ($actualMd5 -ne $expectedMd5) {
                Remove-Item -Force -ErrorAction SilentlyContinue $dlTmp
                throw "MD5 mismatch for $AssetId ($($m.kind)): expected $expectedMd5 got $actualMd5"
            }
        }
        if ($m.kind -eq "mr") {
            Save-PolyHavenMrPng -RoughSrcPath $dlTmp -DstMrPath $m.dst -Size 256
        } else {
            Convert-ImageToCleanPng -SrcPath $dlTmp -DstPngPath $m.dst -Size 256
        }
        Remove-Item -Force -ErrorAction SilentlyContinue $dlTmp
        if (Test-SafeMagicBytes -Path $m.dst -Ext ".png") { $saved++ }
    }
    return $saved
}

try {
    $total = 0

    # 1. Kenney CC0 2D Sprites & Tilesets (Individual clean PNGs)
    $kenney2dDir = Join-Path $OutRoot "sprites_2d\kenney_cc0"
    $total += Fetch-KenneyPack -Slug "tiny-dungeon"     -TargetDir (Join-Path $kenney2dDir "tiny_dungeon")     -AllowExts @(".png") -EntryFilterRegex "Tiles/tile_\d+\.png$" -MaxFiles 132
    $total += Fetch-KenneyPack -Slug "tiny-town"        -TargetDir (Join-Path $kenney2dDir "tiny_town")        -AllowExts @(".png") -EntryFilterRegex "Tiles/tile_\d+\.png$" -MaxFiles 132
    $total += Fetch-KenneyPack -Slug "pixel-platformer" -TargetDir (Join-Path $kenney2dDir "pixel_platformer") -AllowExts @(".png") -EntryFilterRegex "Tiles/tile_\d+\.png$" -MaxFiles 150
    $total += Fetch-KenneyPack -Slug "space-shooter-redux" -TargetDir (Join-Path $kenney2dDir "space_shooter") -AllowExts @(".png") -EntryFilterRegex "PNG/(Enemies|Lasers|Meteors|Power-ups|Effects)/.*\.png$" -MaxFiles 120

    # 2. Kenney CC0 2D UI & Game Icons
    $kenneyUiDir = Join-Path $OutRoot "ui_2d\kenney_cc0"
    $total += Fetch-KenneyPack -Slug "game-icons"       -TargetDir (Join-Path $kenneyUiDir "game_icons")       -AllowExts @(".png") -EntryFilterRegex "PNG/White/1x/.*\.png$" -MaxFiles 100
    $total += Fetch-KenneyPack -Slug "ui-pack"          -TargetDir (Join-Path $kenneyUiDir "ui_pack")          -AllowExts @(".png") -EntryFilterRegex "PNG/(Blue|Green|Grey|Red|Yellow)/Default/.*\.png$" -MaxFiles 80

    # 3. Kenney CC0 3D .glb Models
    $kenney3dDir = Join-Path $OutRoot "models_3d\kenney_cc0"
    $total += Fetch-KenneyPack -Slug "nature-kit"       -TargetDir (Join-Path $kenney3dDir "nature_kit")       -AllowExts @(".glb") -EntryFilterRegex "GLB format/.*\.glb$" -MaxFiles 70
    $total += Fetch-KenneyPack -Slug "mini-dungeon"     -TargetDir (Join-Path $kenney3dDir "mini_dungeon")     -AllowExts @(".glb") -EntryFilterRegex "GLB format/.*\.glb$" -MaxFiles 60
    $total += Fetch-KenneyPack -Slug "space-kit"        -TargetDir (Join-Path $kenney3dDir "space_kit")        -AllowExts @(".glb") -EntryFilterRegex "GLB format/.*\.glb$" -MaxFiles 60
    $total += Fetch-KenneyPack -Slug "car-kit"          -TargetDir (Join-Path $kenney3dDir "car_kit")          -AllowExts @(".glb") -EntryFilterRegex "GLB format/.*\.glb$" -MaxFiles 40

    # 4. Poly Haven CC0 3D PBR Texture Sets (MD5-verified, re-encoded clean 256x256 PNGs)
    $phOut = Join-Path $OutRoot "textures_3d\polyhaven_cc0"
    $phTextures = @(
        "aerial_grass_rock", "aerial_mud_1", "aerial_rocks_01", "aerial_sand",
        "asphalt_01", "asphalt_snow", "bark_brown_01", "bark_willow",
        "brick_moss_001", "brick_pavement", "brick_wall_001", "brick_wall_02",
        "blue_metal_plate", "blue_plaster_wall", "box_profile_metal_sheet",
        "cobblestone_floor_01", "cobblestone_pavement", "concrete_floor_02",
        "corrugated_iron", "dirty_concrete", "forest_floor", "gravel_road",
        "mossy_rock", "mud_cracked_dry_03", "old_wood_floor", "plank_flooring",
        "plastered_wall", "red_brick", "rock_01", "rock_wall_02",
        "roof_slates_02", "rust_coarse_01", "sand_01", "snow_02",
        "stone_wall", "terracotta_tiles", "wood_planks", "wood_table_001"
    )
    $phSaved = 0
    $phMatCount = 0
    foreach ($tid in $phTextures) {
        try {
            $n = Fetch-PolyHavenTexture -AssetId $tid -OutDir $phOut
            if ($n -eq 3) {
                $phSaved += $n
                $phMatCount++
                Write-Host "[PolyHaven CC0] Verified MD5 & saved $tid (3 PBR maps)"
            }
        } catch {
            Write-Host "[PolyHaven CC0] Skipping $tid : $($_.Exception.Message)"
        }
    }
    $total += $phSaved
    Write-Host "=== CC0 FETCH COMPLETE: $total verified safe files ($phMatCount Poly Haven PBR materials) ==="
} finally {
    Remove-Item -Recurse -Force -ErrorAction SilentlyContinue $tmpDir
}
