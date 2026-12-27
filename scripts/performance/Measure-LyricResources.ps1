param(
    [Parameter(Mandatory)][string]$BaselineAssembly,
    [string]$CurrentDirectory = 'HyPlayer.Playback.Tests/bin/x64/Release/net10.0-windows10.0.26100.0/win-x64',
    [ValidateRange(1, 30)][int]$Rounds = 5,
    [ValidateRange(48, 384)][int]$Dpi = 96,
    [string]$OutputDirectory = 'artifacts/performance/lyric-resources',
    [ValidateSet('Layout','Playback','Paced')][string]$Scenario = 'Layout'
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$current = (Resolve-Path -LiteralPath $CurrentDirectory).Path
$assemblies = @{
    before = (Resolve-Path -LiteralPath $BaselineAssembly).Path
    after = (Resolve-Path -LiteralPath (Join-Path $current 'HyPlayer.dll')).Path
}
# Only the managed app assembly changes. The two builds must use matching dependencies.
$run = New-Item -ItemType Directory -Path (Join-Path $OutputDirectory (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
$probe = New-Item -ItemType Directory -Path (Join-Path $run.FullName 'probe')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'LyricResourceProbe.cs') -Destination $probe.FullName
Copy-Item -LiteralPath (Join-Path $repo 'HyPlayer.Playback.Tests/Win2DTestHost.cs') -Destination $probe.FullName
$references = foreach ($name in 'HyPlayer','Microsoft.Graphics.Canvas.Interop','ALRC.Abstraction','WinRT.Runtime') {
    $path = [System.Security.SecurityElement]::Escape((Join-Path $current "$name.dll"))
    "<Reference Include=`"$name`"><HintPath>$path</HintPath></Reference>"
}
@"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0-windows10.0.26100.0</TargetFramework>
    <WindowsSdkPackageVersion>10.0.26100.87</WindowsSdkPackageVersion>
    <UseUwp>true</UseUwp><OutputType>Exe</OutputType>
    <RuntimeIdentifier>win-x64</RuntimeIdentifier><PlatformTarget>x64</PlatformTarget>
    <AssemblyName>HyPlayer.Playback.Tests</AssemblyName>
    <ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>$($references -join "`n")</ItemGroup>
</Project>
"@ | Set-Content (Join-Path $probe.FullName 'Probe.csproj')
Push-Location $probe.FullName
try {
    dotnet build Probe.csproj -c Release -r win-x64 --verbosity quiet --configfile (Join-Path $repo 'nuget.config')
    if ($LASTEXITCODE) { throw 'Probe compilation failed.' }
    $bin = Join-Path $probe.FullName 'bin/Release/net10.0-windows10.0.26100.0/win-x64'
    Get-ChildItem -LiteralPath $current -Filter '*.dll' |
        Where-Object Name -ne 'HyPlayer.Playback.Tests.dll' | Copy-Item -Destination $bin
    @(
        "SDK=$(dotnet --version)"
        "DPI=$Dpi"
        "Scenario=$Scenario"
        $helper = Join-Path $bin 'HyPlayer.LyricDrawing.dll'
        if (Test-Path -LiteralPath $helper) { "LyricDrawing=$((Get-FileHash -LiteralPath $helper).Hash)" }
        "OS=$([Environment]::OSVersion.VersionString)"
        "CPU=$((Get-CimInstance Win32_Processor).Name)"
        Get-CimInstance Win32_VideoController | ForEach-Object { "GPU=$($_.Name) $($_.DriverVersion)" }
        powercfg /getactivescheme
        foreach ($key in 'before','after') { "$key=$((Get-FileHash -LiteralPath $assemblies[$key]).Hash)" }
    ) | Set-Content (Join-Path $run.FullName 'environment.txt')
    foreach ($round in 1..$Rounds) {
        $order = if ($round % 2) { 'before','after' } else { 'after','before' }
        foreach ($key in $order) {
            Copy-Item -LiteralPath $assemblies[$key] -Destination (Join-Path $bin 'HyPlayer.dll')
            dotnet (Join-Path $bin 'HyPlayer.Playback.Tests.dll') $Dpi $Scenario > (Join-Path $run.FullName "$key-$round.csv")
            if ($LASTEXITCODE) { throw "Probe failed on $key, round $round." }
        }
        if ($Scenario -ne 'Layout') {
            $before = Import-Csv -LiteralPath (Join-Path $run.FullName "before-$round.csv")
            $after = Import-Csv -LiteralPath (Join-Path $run.FullName "after-$round.csv")
            if (-not $before.pixels -or ($before.pixels -join ',') -ne ($after.pixels -join ',')) {
                throw "Different playback frames in round $round."
            }
        }
    }
    Write-Output $run.FullName
}
finally { Pop-Location }
