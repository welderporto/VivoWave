[CmdletBinding()]
param(
    [string]$Dotnet = 'dotnet',
    [switch]$Verify
)

$ErrorActionPreference = 'Stop'
$appProject = Join-Path $PSScriptRoot 'VivoWave/VivoWave.csproj'
$installerProject = Join-Path $PSScriptRoot 'VivoWaveInstaller/VivoWaveInstaller.csproj'
$output = Join-Path $PSScriptRoot 'dist/installer'
$build = Join-Path $PSScriptRoot ("dist/work/" + [Guid]::NewGuid().ToString('N'))
$app = Join-Path $build 'app'
$payload = Join-Path $build 'payload.zip'
$setup = Join-Path $build 'setup'

try {
    & $Dotnet publish $appProject -c Release -r win-x64 --self-contained true -o $app
    if ($LASTEXITCODE -ne 0) { throw 'Falha ao publicar o VivoWave.' }

    $pawnTarget = Join-Path $app 'PawnIO'
    New-Item -ItemType Directory -Path $pawnTarget -Force | Out-Null
    foreach ($candidate in @(
        (Join-Path $PSScriptRoot 'PawnIO\RyzenSMU.bin'),
        (Join-Path $env:ProgramFiles 'VivoWave\PawnIO\RyzenSMU.bin'),
        (Join-Path $env:LOCALAPPDATA 'VivoWave\PawnIO\RyzenSMU.bin')
    )) {
        if (Test-Path -LiteralPath $candidate) {
            Copy-Item -LiteralPath $candidate -Destination (Join-Path $pawnTarget 'RyzenSMU.bin') -Force
            break
        }
    }
    foreach ($candidate in @(
        (Join-Path $PSScriptRoot 'PawnIO\PawnIO_setup.exe'),
        (Join-Path $env:ProgramFiles 'VivoWave\PawnIO\PawnIO_setup.exe'),
        (Join-Path $env:LOCALAPPDATA 'VivoWave\PawnIO\PawnIO_setup.exe'),
        (Join-Path ([Environment]::GetFolderPath('UserProfile')) 'Downloads\PawnIO_setup.exe')
    )) {
        if (Test-Path -LiteralPath $candidate) {
            Copy-Item -LiteralPath $candidate -Destination (Join-Path $pawnTarget 'PawnIO_setup.exe') -Force
            break
        }
    }

    Get-ChildItem -Path $app -Filter '*.pdb' -Recurse | Remove-Item -Force -ErrorAction SilentlyContinue

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($app, $payload)

    & $Dotnet publish $installerProject -c Release -r win-x64 --self-contained true -o $setup `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=portable "-p:VivoWavePayload=$payload"
    if ($LASTEXITCODE -ne 0) { throw 'Falha ao publicar o instalador.' }

    $setupExe = Join-Path $setup 'VivoWave-Setup.exe'
    if ($Verify) {
        $ui = Start-Process -FilePath $Dotnet -ArgumentList "`"$(Join-Path $app 'VivoWave.dll')`" --self-test-ui" -Wait -PassThru -WindowStyle Hidden
        if ($ui.ExitCode -ne 0) { throw "Falha no teste das telas (código $($ui.ExitCode))." }

        $zipCheck = [IO.Compression.ZipFile]::OpenRead($payload)
        try {
            foreach ($reqName in @('VivoWave.exe', 'VivoWave.dll', 'PawnIO/RyzenSMU.bin', 'PawnIO/PawnIO_setup.exe')) {
                $entry = $zipCheck.Entries | Where-Object { $_.FullName.Replace('\', '/').Equals($reqName, [StringComparison]::OrdinalIgnoreCase) -and $_.Length -gt 0 } | Select-Object -First 1
                if ($null -eq $entry) { throw "Arquivo obrigatório ausente no payload: $reqName" }
            }
        }
        finally {
            $zipCheck.Dispose()
        }

        if (-not (Test-Path -LiteralPath $setupExe) -or (Get-Item -LiteralPath $setupExe).Length -lt 50MB) {
            throw 'Executável do instalador ausente ou incompleto.'
        }
    }

    $version = ([xml](Get-Content -LiteralPath $installerProject -Raw)).Project.PropertyGroup.Version
    [IO.Directory]::CreateDirectory($output) | Out-Null
    $installer = Join-Path $output "VivoWave-Setup-$version.exe"
    Copy-Item -LiteralPath $setupExe -Destination $installer -Force
    Write-Output $installer
}
finally {
    if ([IO.Directory]::Exists($build)) { [IO.Directory]::Delete($build, $true) }
}
