#!/usr/bin/env pwsh
# One-click MSI packager for yopet
param(
    [switch]$InPlace,
    [string]$InstallDir,
    [string]$Version = "",
    # ReadyToRun 预编译：启动更快，发布目录大约 +25%，MSI 压缩后约 +3-5MB。
    # 需要最小体积时传 -NoReadyToRun。
    [switch]$NoReadyToRun
)

$ErrorActionPreference = "Stop"

$dotnetCmd = Get-Command dotnet -ErrorAction SilentlyContinue
if ($dotnetCmd -and (-not $env:DOTNET_ROOT -or -not (Test-Path (Join-Path $env:DOTNET_ROOT "dotnet.exe")))) {
    $env:DOTNET_ROOT = Split-Path -Parent $dotnetCmd.Source
}

# ── Config ──
if ($InstallDir) { $InPlace = $true }
if (-not $Version) { $Version = if ($InPlace) { "1.0.1" } else { "1.0.0" } }
$Configuration = "Release"
$Runtime       = "win-x64"
$UpgradeCode   = "649E83B3-1177-464F-9AAE-396C8EC3EE66"
$AppName       = "yopet"
$Manufacturer  = "Zhuoyue(9486983)"
$ExeName       = "yopet.exe"
$ExeDesc      = "desktop pet companion"
$RegistryKey   = "Software\$Manufacturer\$AppName"

$ScriptDir     = Split-Path -Parent $PSCommandPath
$ProjectRoot   = Split-Path -Parent $ScriptDir
$PublishDir    = Join-Path $ProjectRoot "yopet\bin\$Configuration\net10.0\$Runtime\publish"
$PluginsDir    = Join-Path $PublishDir "plugins"
$PluginDepsDir = Join-Path $PluginsDir "deps"
$WxsFile       = Join-Path $env:TEMP "pet-yue-build.wxs"
$OutputMsi     = Join-Path $ScriptDir "yopet-$Version.msi"

function ConvertTo-XmlText([string]$Value) {
    return [System.Security.SecurityElement]::Escape($Value)
}

function Get-InstalledDirectory([string]$ExplicitDir) {
    if ($ExplicitDir) {
        return $ExplicitDir
    }

    $config = Get-ItemProperty -Path "HKCU:\$RegistryKey" -ErrorAction SilentlyContinue
    if ($config.InstallDir) {
        return [string]$config.InstallDir
    }

    $shortcut = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs\$AppName\$AppName.lnk"
    if (Test-Path -LiteralPath $shortcut) {
        $shell = New-Object -ComObject WScript.Shell
        $target = $shell.CreateShortcut($shortcut).TargetPath
        if ($target -and (Test-Path -LiteralPath $target)) {
            return Split-Path -Parent $target
        }
    }

    $uninstallRoots = @(
        "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall",
        "HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall",
        "HKLM:\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
    )
    foreach ($root in $uninstallRoots) {
        $entry = Get-ItemProperty -Path (Join-Path $root "*") -ErrorAction SilentlyContinue |
            Where-Object { $_.DisplayName -eq $AppName -and $_.InstallLocation } |
            Select-Object -First 1
        if ($entry) {
            return [string]$entry.InstallLocation
        }
    }

    throw "未找到已安装目录。请使用 -InstallDir 指定路径，或先安装一次。"
}

if ($InPlace) {
    $InstallDir = [System.IO.Path]::GetFullPath((Get-InstalledDirectory $InstallDir).Trim())
    $InstallDir = $InstallDir.TrimEnd("\")
    if ($InstallDir -match '^[A-Za-z]:$') {
        throw "安装目录不能是盘符根目录: $InstallDir"
    }

    $targetExe = Join-Path $InstallDir $ExeName
    if (-not (Test-Path -LiteralPath $targetExe)) {
        throw "安装目录中未找到 ${ExeName}: $InstallDir"
    }

    $running = Get-Process -Name $AppName -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -and [string]::Equals($_.Path, $targetExe, [System.StringComparison]::OrdinalIgnoreCase) }
    if ($running) {
        throw "目标程序正在运行，请先退出: $targetExe"
    }

    Write-Host "Install directory: $InstallDir"
    Write-Host "Version: $Version"
}

# ── 1. Ensure WiX installed ──
if (-not (Get-Command wix.exe -ErrorAction SilentlyContinue)) {
    Write-Host "[1/5] Installing WiX Toolset..."
    dotnet tool install --global wix --version 5.*
}

# ── 2. Publish main project ──
Write-Host "[2/5] Publishing main project..."
$readyToRun = if ($NoReadyToRun) { "false" } else { "true" }
dotnet publish (Join-Path $ProjectRoot "yopet\yopet.csproj") `
    --configuration $Configuration --runtime $Runtime --self-contained false `
    -p:NuGetAudit=false -p:PublishReadyToRun=$readyToRun
if ($LASTEXITCODE -ne 0) { throw "Publish failed" }

# ── 3. Build plugins and copy to publish/plugins/ ──
Write-Host "[3/5] Building plugins..."
if (Test-Path $PluginsDir) { Remove-Item $PluginsDir -Recurse -Force }
New-Item -ItemType Directory -Path $PluginsDir | Out-Null
New-Item -ItemType Directory -Path $PluginDepsDir | Out-Null

$skipDlls = @("yopet.Sdk.dll", "yopet.Core.dll",
              "yopet.Services.dll", "yopet.ViewModels.dll", "yopet.UI.dll",
              "TKCode.Arc.dll", "TKCode.Arc.Core.dll", "TKCode.Arc.Foundation.dll",
              "TKCode.Arc.Fonts.dll", "Avalonia.dll", "Avalonia.Base.dll",
              "Avalonia.Controls.dll", "Lang.Avalonia.dll", "Lang.Avalonia.Json.dll")

$projFiles = Get-ChildItem -Path (Join-Path $ProjectRoot "plugins") -Recurse -Filter "*.csproj"
if ($projFiles.Count -eq 0) { throw "No plugin projects found under plugins/" }

Write-Host "  Discovered $($projFiles.Count) plugin project(s): $($projFiles.BaseName -join ', ')"
foreach ($proj in $projFiles) {
    Write-Host "  Building $($proj.BaseName)..."
    dotnet build $proj.FullName --configuration $Configuration 2>&1 | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Plugin $($proj.BaseName) build failed" }

    # 绝大多数插件是 net10.0，个别插件（AirPodsPlugin 用 WinRT 监听蓝牙）是 net10.0-windows10.0.x：
    # 按 csproj 里声明的 TargetFramework 找输出目录 —— 不能随便取 bin 下第一个目录：
    # 换过 TFM 的工程 bin 里会残留旧 TFM 目录（比如旧的 net10.0），会挑到旧 dll 打进安装包
    $tfm = ([xml](Get-Content $proj.FullName -Raw)).Project.PropertyGroup.TargetFramework |
        Where-Object { $_ } | Select-Object -First 1
    if ($tfm) { $tfm = $tfm.Trim() }
    $binDir = if ($tfm) { Join-Path $proj.Directory.FullName "bin\$Configuration\$tfm" } else { $null }
    if (-not $binDir -or -not (Test-Path $binDir)) {
        # 回退：bin/<Configuration> 下最新的 TFM 目录
        $binDir = Get-ChildItem -Path (Join-Path $proj.Directory.FullName "bin\$Configuration") -Directory -ErrorAction SilentlyContinue |
            Sort-Object LastWriteTime -Descending | Select-Object -First 1 -ExpandProperty FullName
    }
    if (-not $binDir -or -not (Test-Path $binDir)) { throw "Plugin $($proj.BaseName) output not found under bin\$Configuration" }

    $pluginAssembly = Join-Path $binDir "$($proj.BaseName).dll"
    if (-not (Test-Path $pluginAssembly)) {
        throw "Plugin assembly not found: $pluginAssembly"
    }
    Copy-Item $pluginAssembly (Join-Path $PluginsDir "$($proj.BaseName).dll") -Force

    foreach ($f in Get-ChildItem -File $binDir -Filter "*.dll") {
        if ($f.Name -eq "$($proj.BaseName).dll") { continue }
        if ($f.Name -notin $skipDlls -and
            $f.Name -notlike "TKCode.*" -and
            $f.Name -notlike "Avalonia*" -and
            $f.Name -notlike "Lang.Avalonia*" -and
            $f.Name -notlike "SkiaSharp*" -and
            -not (Test-Path (Join-Path $PublishDir $f.Name))) {
            Copy-Item $f.FullName (Join-Path $PluginDepsDir $f.Name) -Force
        }
    }
}
$pluginCount = (Get-ChildItem $PluginsDir -Filter "*.dll").Count
$depCount = (Get-ChildItem $PluginDepsDir -Filter "*.dll").Count
Write-Host "  $pluginCount plugin dll(s), $depCount plugin dependency dll(s) copied"

# ── 4. Generate .wxs ──
Write-Host "[4/5] Generating WiX source file..."

$safeInstallDir = ConvertTo-XmlText $InstallDir
$safeRegistryKey = ConvertTo-XmlText $RegistryKey
$sb = New-Object System.Text.StringBuilder
$sb.AppendLine('<?xml version="1.0" encoding="utf-8"?>') | Out-Null
$sb.AppendLine('<Wix xmlns="http://wixtoolset.org/schemas/v4/wxs"') | Out-Null
$sb.AppendLine('     xmlns:ui="http://wixtoolset.org/schemas/v4/wxs/ui">') | Out-Null
$sb.AppendLine("  <Package Name=`"$( $AppName )`" Language=`"2052`" Version=`"$Version`" Manufacturer=`"$( $Manufacturer )`"") | Out-Null
$sb.AppendLine("           UpgradeCode=`"$UpgradeCode`" InstallerVersion=`"200`" Scope=`"perUser`" Codepage=`"65001`">") | Out-Null
if ($InPlace) {
    $sb.AppendLine('    <MajorUpgrade AllowSameVersionUpgrades="yes" DowngradeErrorMessage="!(loc.DowngradeMsg)" />') | Out-Null
} else {
    $sb.AppendLine('    <MajorUpgrade DowngradeErrorMessage="!(loc.DowngradeMsg)" />') | Out-Null
}
$sb.AppendLine('    <MediaTemplate CompressionLevel="high" EmbedCab="yes" />') | Out-Null
if ($InPlace) {
    $sb.AppendLine('    <ui:WixUI Id="WixUI_Minimal" />') | Out-Null
    $sb.AppendLine("    <Property Id=`"INSTALLFOLDER`" Value=`"$safeInstallDir`" />") | Out-Null
    $sb.AppendLine('    <Property Id="INSTALLDIR_FROM_REGISTRY">') | Out-Null
    $sb.AppendLine("      <RegistrySearch Id=`"InstalledDirSearch`" Root=`"HKCU`" Key=`"$safeRegistryKey`" Name=`"InstallDir`" Type=`"raw`" />") | Out-Null
    $sb.AppendLine('    </Property>') | Out-Null
    $sb.AppendLine('    <SetProperty Id="INSTALLFOLDER" Value="[INSTALLDIR_FROM_REGISTRY]" Before="CostInitialize" Sequence="both" Condition="INSTALLDIR_FROM_REGISTRY" />') | Out-Null
} else {
    $sb.AppendLine('    <ui:WixUI Id="WixUI_InstallDir" InstallDirectory="INSTALLFOLDER" />') | Out-Null
}
$sb.AppendLine('') | Out-Null
$sb.AppendLine("    <StandardDirectory Id=`"LocalAppDataFolder`">") | Out-Null
if ($InPlace) {
    $sb.AppendLine("      <Directory Id=`"INSTALLFOLDER`" Name=`"$( $AppName )`">") | Out-Null
} else {
    $sb.AppendLine("      <Directory Id=`"PublisherFolder`" Name=`"$( $Manufacturer )`">") | Out-Null
    $sb.AppendLine("        <Directory Id=`"INSTALLFOLDER`" Name=`"$( $AppName )`">") | Out-Null
}

$compRefs = New-Object System.Collections.Generic.List[string]

# Main files
$pubFiles = Get-ChildItem -File $PublishDir | Where-Object { $_.Extension -notin '.pdb' }
foreach ($file in $pubFiles) {
    $baseId = "f_" + [System.IO.Path]::GetFileNameWithoutExtension($file.Name) -replace '[^a-zA-Z0-9_]', '_'
    $id = $baseId; $suffix = 0
    while ($compRefs -contains $id) { $suffix++; $id = "${baseId}_$suffix" }
    $compRefs.Add($id)
    $sb.AppendLine("          <Component Id=`"$id`" Guid=`"*`">") | Out-Null
    $sb.AppendLine("            <File Source=`"!(bindpath.pub)\$($file.Name)`" />") | Out-Null
    $sb.AppendLine("          </Component>") | Out-Null
}

# plugins/ subdirectory
$sb.AppendLine('          <Directory Id="pluginsDir" Name="plugins">') | Out-Null

# plugins/deps/ subdirectory
$sb.AppendLine('            <Directory Id="pluginDepsDir" Name="deps">') | Out-Null
foreach ($file in Get-ChildItem -File $PluginDepsDir) {
    $baseId = "pd_" + [System.IO.Path]::GetFileNameWithoutExtension($file.Name) -replace '[^a-zA-Z0-9_]', '_'
    $id = $baseId; $suffix = 0
    while ($compRefs -contains $id) { $suffix++; $id = "${baseId}_$suffix" }
    $compRefs.Add($id)
    $sb.AppendLine("              <Component Id=`"$id`" Guid=`"*`">") | Out-Null
    $sb.AppendLine("                <File Source=`"!(bindpath.plugindeps)\$($file.Name)`" />") | Out-Null
    $sb.AppendLine("              </Component>") | Out-Null
}
$sb.AppendLine('            </Directory>') | Out-Null

$pluginFiles = Get-ChildItem -File $PluginsDir
foreach ($file in $pluginFiles) {
    $baseId = "p_" + [System.IO.Path]::GetFileNameWithoutExtension($file.Name) -replace '[^a-zA-Z0-9_]', '_'
    $id = $baseId; $suffix = 0
    while ($compRefs -contains $id) { $suffix++; $id = "${baseId}_$suffix" }
    $compRefs.Add($id)
    $sb.AppendLine("            <Component Id=`"$id`" Guid=`"*`">") | Out-Null
    $sb.AppendLine("              <File Source=`"!(bindpath.plugins)\$($file.Name)`" />") | Out-Null
    $sb.AppendLine("            </Component>") | Out-Null
}
$sb.AppendLine('          </Directory>') | Out-Null

# I18n localization JSON files subdirectory
$i18nPublishDir = Join-Path $PublishDir "I18n"
if (Test-Path $i18nPublishDir) {
    $sb.AppendLine('          <Directory Id="i18nDir" Name="I18n">') | Out-Null
    foreach ($file in Get-ChildItem -File $i18nPublishDir -Filter "*.json") {
        $baseId = "i18n_" + [System.IO.Path]::GetFileNameWithoutExtension($file.Name) -replace '[^a-zA-Z0-9_]', '_'
        $id = $baseId; $suffix = 0
        while ($compRefs -contains $id) { $suffix++; $id = "${baseId}_$suffix" }
        $compRefs.Add($id)
        $sb.AppendLine("            <Component Id=`"$id`" Guid=`"*`">") | Out-Null
        $sb.AppendLine("              <File Source=`"!(bindpath.i18n)\$($file.Name)`" />") | Out-Null
        $sb.AppendLine("            </Component>") | Out-Null
    }
    $sb.AppendLine('          </Directory>') | Out-Null
}

$sb.AppendLine('        </Directory>') | Out-Null
if (-not $InPlace) {
    $sb.AppendLine('      </Directory>') | Out-Null
}
$sb.AppendLine('    </StandardDirectory>') | Out-Null
$sb.AppendLine('') | Out-Null

# Start menu shortcut
$sb.AppendLine('    <StandardDirectory Id="ProgramMenuFolder">') | Out-Null
$sb.AppendLine("      <Directory Id=`"AppShortcutFolder`" Name=`"$( $AppName )`">") | Out-Null
$sb.AppendLine('        <Component Id="ShortcutComponent" Guid="*">') | Out-Null
$sb.AppendLine("          <Shortcut Id=`"PetShortcut`" Name=`"$( $AppName )`" Description=`"$( $ExeDesc )`"") | Out-Null
$sb.AppendLine("                    Target=`"[INSTALLFOLDER]$ExeName`" />") | Out-Null
$sb.AppendLine('          <RemoveFolder Id="RemoveShortcutFolder" Directory="AppShortcutFolder" On="uninstall" />') | Out-Null
$sb.AppendLine("          <RegistryValue Root=`"HKCU`" Key=`"$safeRegistryKey`" Name=`"installed`" Type=`"integer`" Value=`"1`" />") | Out-Null
if ($InPlace) {
    $sb.AppendLine("          <RegistryValue Root=`"HKCU`" Key=`"$safeRegistryKey`" Name=`"InstallDir`" Type=`"string`" Value=`"[INSTALLFOLDER]`" />") | Out-Null
}
$sb.AppendLine('        </Component>') | Out-Null
$sb.AppendLine('      </Directory>') | Out-Null
$sb.AppendLine('    </StandardDirectory>') | Out-Null
$sb.AppendLine('') | Out-Null
$sb.AppendLine('    <Feature Id="Main">') | Out-Null
$sb.AppendLine('      <ComponentGroupRef Id="PublishedFiles" />') | Out-Null
$sb.AppendLine('      <ComponentRef Id="ShortcutComponent" />') | Out-Null
$sb.AppendLine('    </Feature>') | Out-Null
$sb.AppendLine('  </Package>') | Out-Null
$sb.AppendLine('') | Out-Null
$sb.AppendLine('  <Fragment>') | Out-Null
$sb.AppendLine('    <ComponentGroup Id="PublishedFiles">') | Out-Null

foreach ($id in $compRefs) {
    $sb.AppendLine("      <ComponentRef Id=`"$id`" />") | Out-Null
}

$sb.AppendLine('    </ComponentGroup>') | Out-Null
$sb.AppendLine('  </Fragment>') | Out-Null
$sb.AppendLine('</Wix>') | Out-Null

[System.IO.File]::WriteAllText($WxsFile, $sb.ToString(), [System.Text.UTF8Encoding]::new($false))

# ── 4b. Localization file (keeps Chinese strings separate from WXS) ──
$locSb = New-Object System.Text.StringBuilder
$locSb.AppendLine('<?xml version="1.0" encoding="utf-8"?>') | Out-Null
$locSb.AppendLine('<WixLocalization xmlns="http://wixtoolset.org/schemas/v4/wxl" Culture="zh-CN">') | Out-Null
$locSb.AppendLine('  <String Id="DowngradeMsg" Value="A newer version is already installed. Uninstall the previous version first." />') | Out-Null
$locSb.AppendLine('</WixLocalization>') | Out-Null
$locWxl = Join-Path $env:TEMP "pet-yue-loc.wxl"
[System.IO.File]::WriteAllText($locWxl, $locSb.ToString(), [System.Text.UTF8Encoding]::new($false))

# ── 5. Build MSI ──
Write-Host "[5/5] Building MSI..."
wix build $WxsFile -out $OutputMsi -arch x64 -ext WixToolset.UI.wixext `
    -loc $locWxl `
    -bindpath pub="$PublishDir" -bindpath plugins="$PluginsDir" `
    -bindpath plugindeps="$PluginDepsDir" `
    -bindpath i18n="$(Join-Path $PublishDir 'I18n')" `
    -intermediatefolder "$env:TEMP\_wix_build"
if ($LASTEXITCODE -ne 0) { throw "MSI build failed" }

# ── Cleanup ──
Remove-Item $WxsFile, $locWxl -Force -ErrorAction SilentlyContinue
if (Test-Path "$env:TEMP\_wix_build") {
    Remove-Item "$env:TEMP\_wix_build" -Recurse -Force -ErrorAction SilentlyContinue
}

$size = [math]::Round((Get-Item $OutputMsi).Length / 1MB, 1)
Write-Host "`n[Done] $OutputMsi (${size} MB)"
if ($InPlace) {
    Write-Host "Install directory embedded: $InstallDir"
}
