<#
.SYNOPSIS
Verifies a supplied Chaff .nupkg, or packs the current checkout, in a fresh consumer solution.

.DESCRIPTION
Builds a two-project consumer that references the packed Chaff package (not the projects) with the SDK
that `dotnet --version` resolves in the repo root, then checks that:
- the package ships buildTransitive/Chaff.props and its preset .globalconfig files;
- every rule reports from the installed package, with SLOP0013 and SLOP0014 opted in through .editorconfig;
- <ChaffPreset>warn</ChaffPreset> raises default-on rules (SLOP0001-SLOP0012, SLOP0015-SLOP0017) to warning and leaves SLOP0013 and SLOP0014 off;
- <ChaffPreset>strict</ChaffPreset> raises every rule to warning, and .editorconfig still overrides it;
- <ChaffPreset>error</ChaffPreset> fails on default-on rules and respects an override;
- an unknown <ChaffPreset> fails the build with CHAFF001;
- generated files stay quiet;
- no analyzer throws (AD0001) or fails to load (CS8032, CS8033, CS9057);
- `dotnet format analyzers` loads the package's code fix and rewrites the eligible SLOP0002 summary to
  `/// <inheritdoc />`, and the consumer still builds.

Runs on Windows PowerShell 5.1 and PowerShell 7.

.EXAMPLE
./scripts/verify-package.ps1 -TargetFramework net8.0
#>
param(
    [string] $TargetFramework = 'net10.0',

    # CI supplies the exact package destined for NuGet. Local runs can pack from source.
    [string] $PackagePath,

    # Leave the temporary consumer, feed and package folder in place for inspection.
    [switch] $KeepWorkDirectory
)

$ErrorActionPreference = 'Stop'

$repo = Split-Path -Parent $PSScriptRoot
$version = ([xml] (Get-Content -Raw -LiteralPath (Join-Path $repo 'Directory.Build.props'))).SelectSingleNode('//Version').InnerText

function Invoke-Dotnet {
    $output = & dotnet @args
    $exitCode = $LASTEXITCODE
    $output | ForEach-Object { Write-Host $_ }
    if ($exitCode -ne 0) {
        throw "dotnet $args failed with exit code $exitCode."
    }
    return $output
}

function Assert-True([bool] $condition, [string] $message) {
    if (-not $condition) {
        throw "Package verification failed: $message"
    }
}

function Write-Utf8([string] $path, [string] $text) {
    [IO.File]::WriteAllText($path, $text)
}

function Read-Sarif([string] $path) {
    $log = Get-Content -Raw -LiteralPath $path | ConvertFrom-Json
    foreach ($result in $log.runs[0].results) {
        $file = ''
        if ($result.PSObject.Properties['locations'] -and $result.locations) {
            $file = [IO.Path]::GetFileName(([Uri] $result.locations[0].physicalLocation.artifactLocation.uri).LocalPath)
        }
        # SARIF's default level is warning.
        $level = 'warning'
        if ($result.PSObject.Properties['level']) {
            $level = $result.level
        }
        [pscustomobject] @{ Id = $result.ruleId; File = $file; Level = $level }
    }
}

function Build-Consumer([string] $consumer) {
    # ReportAnalyzer's per-assembly timings only reach detailed verbosity, so they go to a file log.
    $log = Join-Path $consumer 'build.log'
    Invoke-Dotnet build (Join-Path $consumer 'App/App.csproj') '-nologo' '-tl:off' '--no-incremental' '-p:ReportAnalyzer=true' '-fl' "-flp:logfile=$log;verbosity=detailed" | Out-Null
    $output = Get-Content -LiteralPath $log
    $broken = @($output | Where-Object { $_ -match '\b(AD0001|CS8032|CS8033|CS9057)\b' })
    Assert-True ($broken.Count -eq 0) "analyzers threw or failed to load:`n$($broken -join "`n")"
    Assert-True (@($output | Where-Object { $_ -match "Chaff\.Analyzers, Version=$([regex]::Escape($version))" }).Count -gt 0) `
        "the ReportAnalyzer summary does not list Chaff.Analyzers $version."

    $results = @(Read-Sarif (Join-Path $consumer 'App/App.sarif')) + @(Read-Sarif (Join-Path $consumer 'Abstractions/Abstractions.sarif'))
    Assert-True (@($results | Where-Object { $_.Id -eq 'AD0001' }).Count -eq 0) 'the SARIF log has AD0001.'
    return @($results | Where-Object { $_.Id -like 'SLOP*' })
}

Push-Location $repo
try {
    $sdk = "$(& dotnet --version)".Trim()
}
finally {
    Pop-Location
}

$work = Join-Path ([IO.Path]::GetTempPath()) ('chaff-e2e-' + [Guid]::NewGuid().ToString('N').Substring(0, 12))
$feed = Join-Path $work 'feed'
$packages = Join-Path $work 'packages'
$consumer = Join-Path $work 'consumer'
New-Item -ItemType Directory -Path $work, $feed, $packages, $consumer,
    (Join-Path $consumer 'Abstractions'), (Join-Path $consumer 'App') | Out-Null
Write-Host "Verifying Chaff $version with SDK $sdk targeting $TargetFramework in $work"

$enteredConsumer = $false
try {
    $nupkg = Join-Path $feed "Chaff.$version.nupkg"
    if ($PackagePath) {
        Copy-Item -LiteralPath $PackagePath -Destination $nupkg
    }
    else {
        Push-Location $repo
        try {
            Invoke-Dotnet pack 'src/Chaff.CodeFixes/Chaff.CodeFixes.csproj' '-c' 'Release' '-o' $feed '-nologo' '-tl:off' | Out-Null
        }
        finally {
            Pop-Location
        }
    }
    Assert-True (Test-Path -LiteralPath $nupkg -PathType Leaf) "Missing package $nupkg."

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead($nupkg)
    try {
        $entries = @($zip.Entries | ForEach-Object { $_.FullName })
    }
    finally {
        $zip.Dispose()
    }
    foreach ($assembly in 'Chaff.Analyzers.dll', 'Chaff.CodeFixes.dll') {
        Assert-True ($entries -contains "analyzers/dotnet/cs/$assembly") "the package has no analyzers/dotnet/cs/$assembly."
    }
    Assert-True (@($entries | Where-Object { $_ -like 'lib/*' }).Count -eq 0) 'the package ships a lib/ folder.'
    foreach ($file in 'Chaff.props', 'config/warn.globalconfig', 'config/strict.globalconfig', 'config/error.globalconfig') {
        Assert-True ($entries -contains "buildTransitive/$file") "the package has no buildTransitive/$file."
    }

    # The consumer pins the same SDK, restores Chaff only from the local feed, and uses its own package folder,
    # so a same-version package from nuget.org or an earlier run cannot stand in for this build.
    Write-Utf8 (Join-Path $consumer 'global.json') "{ `"sdk`": { `"version`": `"$sdk`", `"rollForward`": `"disable`" } }"
    # The CLI resolves global.json relative to its working directory.
    Push-Location $consumer
    $enteredConsumer = $true
    if ((& dotnet --version).Trim() -ne $sdk) { throw "Consumer did not resolve SDK $sdk." }
    Write-Utf8 (Join-Path $consumer 'nuget.config') @"
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <config>
    <add key="globalPackagesFolder" value="$packages" />
  </config>
  <packageSources>
    <clear />
    <add key="local" value="$feed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="local">
      <package pattern="Chaff" />
    </packageSource>
    <packageSource key="nuget.org">
      <package pattern="*" />
    </packageSource>
  </packageSourceMapping>
</configuration>
"@
    Write-Utf8 (Join-Path $consumer 'Directory.Packages.props') '<Project />'
    Write-Utf8 (Join-Path $consumer 'Directory.Build.props') (@'
<Project>
  <PropertyGroup>
    <TargetFramework>{TFM}</TargetFramework>
    <Nullable>enable</Nullable>
    <ErrorLog>$(MSBuildProjectDirectory)/$(MSBuildProjectName).sarif,version=2.1</ErrorLog>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Chaff" Version="{VERSION}" PrivateAssets="all" />
  </ItemGroup>
</Project>
'@.Replace('{TFM}', $TargetFramework).Replace('{VERSION}', $version))
    Copy-Item -LiteralPath (Join-Path $repo 'tests/Chaff.Dogfood/.editorconfig') -Destination $consumer

    # Abstractions parses doc comments (GenerateDocumentationFile); App leaves `///` as plain comments.
    Write-Utf8 (Join-Path $consumer 'Abstractions/Abstractions.csproj') @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <GenerateDocumentationFile>true</GenerateDocumentationFile>
    <NoWarn>$(NoWarn);CS1591</NoWarn>
  </PropertyGroup>
</Project>
'@
    Write-Utf8 (Join-Path $consumer 'Abstractions/Contracts.cs') @'
namespace Consumer.Abstractions;

public interface IAuditSink
{
    /// <summary>Gets the name.</summary>
    string Name { get; }
}
'@

    Write-Utf8 (Join-Path $consumer 'App/App.csproj') @'
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <ProjectReference Include="../Abstractions/Abstractions.csproj" />
  </ItemGroup>
</Project>
'@
    Copy-Item -Path (Join-Path $repo 'tests/Chaff.Dogfood/*.cs') -Destination (Join-Path $consumer 'App')
    Write-Utf8 (Join-Path $consumer 'App/Legacy.cs') @'
#nullable disable
namespace Consumer;

public sealed class Legacy
{
    /// <summary>Gets the title.</summary>
    public string Title { get; set; }

    public string Label(string value) => $"{value ?? ""}";
}
'@
    $generatedBody = @'
#nullable enable
namespace Consumer;

public sealed class {NAME}
{
    /// <summary>Gets the name.</summary>
    public string Name { get; set; } = "";

    public string Render(string? value) => $"{value ?? ""}";

    public void ValidateAndSave()
    {
        // Arrange
        Name = "ready";
    }

    #region Members
    public void Fail() => throw new System.InvalidOperationException("The token is invalid or expired.");
    #endregion

    public void Call() => Optional("explicit");

    private void Optional(string value = "unused") => Name = value;
}
'@
    Write-Utf8 (Join-Path $consumer 'App/Client.g.cs') $generatedBody.Replace('{NAME}', 'GeneratedClient')
    Write-Utf8 (Join-Path $consumer 'App/AutoGenerated.cs') ("// <auto-generated />`n" + $generatedBody.Replace('{NAME}', 'HeaderGeneratedClient'))

    $reported = @(Build-Consumer $consumer)
    $restored = Join-Path $packages "chaff/$version/analyzers/dotnet/cs/Chaff.Analyzers.dll"
    Assert-True (Test-Path -LiteralPath $restored) "Chaff $version was not restored into the isolated package folder."

    $expected = @(
        'SLOP0001 Contracts.cs', 'SLOP0001 Legacy.cs', 'SLOP0008 Partial.Other.cs') +
        @(1..17 | Where-Object { $_ -ne 8 } | ForEach-Object { 'SLOP{0:D4} PositiveExamples.cs' -f $_ })
    $actual = @($reported | ForEach-Object { "$($_.Id) $($_.File)" } | Sort-Object -Unique)
    $missing = @($expected | Where-Object { $actual -notcontains $_ })
    Assert-True ($missing.Count -eq 0) "expected diagnostics did not fire: $($missing -join ', ')"
    $stray = @($reported | Where-Object { @('PositiveExamples.cs', 'Partial.Other.cs', 'Legacy.cs', 'Contracts.cs') -notcontains $_.File })
    Assert-True ($stray.Count -eq 0) "diagnostics fired in quiet or generated files: $(($stray | ForEach-Object { "$($_.Id) $($_.File)" }) -join ', ')"

    # Presets: ChaffPreset is set in the project body, which NuGet imports Chaff.props before, and no .editorconfig sets a severity.
    # Contracts.cs belongs to Abstractions, which has no preset.
    $appProject = Join-Path $consumer 'App/App.csproj'
    $appProjectText = [IO.File]::ReadAllText($appProject)
    $editorConfig = Join-Path $consumer '.editorconfig'
    # On Linux, dotfiles carry the Hidden attribute, so Remove-Item fails without -Force.
    [IO.File]::Delete($editorConfig)

    function Set-Preset([string] $preset) {
        Write-Utf8 $appProject $appProjectText.Replace('<ItemGroup>', "<PropertyGroup><ChaffPreset>$preset</ChaffPreset></PropertyGroup>`n  <ItemGroup>")
    }

    function Assert-Preset([string] $preset, [string[]] $ids) {
        Set-Preset $preset
        $results = @(Build-Consumer $consumer | Where-Object { $_.File -ne 'Contracts.cs' })
        $actual = @($results | ForEach-Object { $_.Id } | Sort-Object -Unique)
        Assert-True (($actual -join ', ') -eq ($ids -join ', ')) "ChaffPreset $preset reported $($actual -join ', '); expected $($ids -join ', ')."
        $belowWarning = @($results | Where-Object { $_.Level -ne 'warning' } | ForEach-Object { "$($_.Id) ($($_.Level))" })
        Assert-True ($belowWarning.Count -eq 0) "ChaffPreset $preset did not raise to warning: $($belowWarning -join ', ')"
    }

    $defaultOn = @((1..12) + (15..17) | ForEach-Object { 'SLOP{0:D4}' -f $_ })
    Assert-Preset 'warn' $defaultOn
    Write-Utf8 $editorConfig "root = true`n`n[*.cs]`ndotnet_diagnostic.SLOP0012.severity = none`n"
    Assert-Preset 'Strict' (@((@($defaultOn | Where-Object { $_ -ne 'SLOP0012' }) + 'SLOP0013', 'SLOP0014') | Sort-Object))

    # A non-zero exit alone could mean restore failed. Check the actual IDs and
    # levels, including the override of an otherwise build-breaking rule.
    Set-Preset 'error'
    Write-Utf8 $editorConfig "root = true`n`n[*.cs]`ndotnet_diagnostic.SLOP0012.severity = warning`n"
    $failedBuild = & dotnet build $appProject '-nologo' '-tl:off' '--no-incremental'
    $errorExit = $LASTEXITCODE
    Assert-True ($errorExit -ne 0 -and @($failedBuild | Where-Object { $_ -match 'error SLOP' }).Count -gt 0) `
        "ChaffPreset error did not fail with Chaff diagnostics:`n$($failedBuild -join "`n")"
    $results = @(Read-Sarif (Join-Path $consumer 'App/App.sarif') | Where-Object { $_.Id -like 'SLOP*' })
    $actual = @($results | ForEach-Object { "$($_.Id) $($_.Level)" } | Sort-Object -Unique)
    $expectedLevels = @($defaultOn | ForEach-Object { if ($_ -eq 'SLOP0012') { "$_ warning" } else { "$_ error" } })
    Assert-True (($actual -join ', ') -eq ($expectedLevels -join ', ')) `
        "Unexpected ChaffPreset error severities: $($actual -join ', ')."

    Set-Preset 'bogus'
    $bogus = & dotnet build $appProject '-nologo' '-tl:off'
    $bogusExit = $LASTEXITCODE
    Assert-True ($bogusExit -ne 0 -and @($bogus | Where-Object { $_ -match "CHAFF001.*'bogus'" }).Count -gt 0) `
        "ChaffPreset bogus did not fail the build with CHAFF001:`n$($bogus -join "`n")"

    Write-Utf8 $appProject $appProjectText
    Copy-Item -LiteralPath (Join-Path $repo 'tests/Chaff.Dogfood/.editorconfig') -Destination $consumer -Force

    $positive = Join-Path $consumer 'App/PositiveExamples.cs'
    $expectedPositive = [regex]::Replace([IO.File]::ReadAllText($positive),
        '/// <summary>Writes progress to the audit stream\.</summary>(\r?\n\s*public override void Run\(\))', '/// <inheritdoc />$1')

    # Both events receive the same XML, but only Updated has a member to inherit from.
    Write-Utf8 (Join-Path $consumer 'App/SharedEvents.cs') @'
using System;
public interface ISource
{
    /// <summary>Raised after a successful synchronization.</summary>
    event Action? Updated;
}
public class Source : ISource
{
    /// <summary>Raised after a successful synchronization.</summary>
    public event Action? Updated, Synced;
    public void Raise() { Updated?.Invoke(); Synced?.Invoke(); }
}
'@
    Write-Utf8 $appProject $appProjectText.Replace('<ItemGroup>', '<PropertyGroup><DocumentationFile>events.xml</DocumentationFile><NoWarn>$(NoWarn);CS1591</NoWarn></PropertyGroup><ItemGroup>')

    Invoke-Dotnet format analyzers (Join-Path $consumer 'App/App.csproj') '--diagnostics' 'SLOP0002' '--severity' 'info' | Out-Null
    Assert-True ([IO.File]::ReadAllText($positive) -ceq $expectedPositive) 'dotnet format did not rewrite only the eligible SLOP0002 summary in PositiveExamples.cs.'

    $afterFormat = @(Build-Consumer $consumer)
    Assert-True (@($afterFormat | Where-Object { $_.Id -eq 'SLOP0002' }).Count -eq 0) 'SLOP0002 still reports after dotnet format.'
    $xml = [xml](Get-Content -Raw -LiteralPath (Join-Path $consumer 'App/events.xml'))
    $sibling = $xml.SelectSingleNode("/doc/members/member[@name='E:Source.Synced']/summary")
    Assert-True ($null -ne $sibling -and $sibling.InnerText -eq 'Raised after a successful synchronization.') 'Formatting lost the sibling event summary.'

    Write-Host "Chaff $version package verified with SDK $sdk on $TargetFramework."
}
finally {
    if ($enteredConsumer) { Pop-Location }
    if ($KeepWorkDirectory) {
        Write-Host "Kept $work"
    }
    else {
        Remove-Item -LiteralPath $work -Recurse -Force
    }
}
