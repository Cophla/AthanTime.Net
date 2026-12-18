param([string]$Version = "", [string]$NsisCompiler = "", [switch]$RuntimeNotIncluded)

$ErrorActionPreference = "Stop"
$repository = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
if ([string]::IsNullOrWhiteSpace($Version)) {
    $Version = [string]([xml](Get-Content -LiteralPath (Join-Path $repository "Directory.Build.props") -Raw)).Project.PropertyGroup.Version
}
$publishParent = [IO.Path]::GetFullPath((Join-Path $repository "artifacts/publish"))
$publishDirectory = [IO.Path]::GetFullPath((Join-Path $publishParent ("setup-" + [Guid]::NewGuid().ToString("N"))))
if (-not $publishDirectory.StartsWith($publishParent + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw "Invalid packaging staging path."
}
$outputDirectory = Join-Path $repository "artifacts/packages"
$uninstallInclude = Join-Path $publishParent ("uninstall-" + [Guid]::NewGuid().ToString("N") + ".nsh")
$signScript = Join-Path $PSScriptRoot 'Sign-Code.ps1'
$signing = -not [string]::IsNullOrWhiteSpace($env:ATHAN_SIGNING_CERTIFICATE_THUMBPRINT)
$format = if ($RuntimeNotIncluded) { 'native-no-runtime' } else { 'native' }
$setupSuffix = if ($RuntimeNotIncluded) { '-Setup-Runtime-Not-Included.exe' } else { '-Setup.exe' }
$packageName = "AthanTime-$Version-Windows-x64$setupSuffix"
if ($signing -or $env:ATHAN_REQUIRE_SIGNING -eq '1') { & $signScript -CheckOnly }
$signedOutput = [IO.Path]::GetFullPath((Join-Path $publishParent ("signed-" + [Guid]::NewGuid().ToString("N"))))
if (-not $signedOutput.StartsWith($publishParent + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Invalid signed-package staging path.'
}

if ([string]::IsNullOrWhiteSpace($NsisCompiler)) {
    # Direct recipe calls share the same discovery/bootstrap path as the root launcher.
    dotnet run --project (Join-Path $repository "tools/InstallerBuilder/InstallerBuilder.csproj") `
        -c Release -- --version $Version --format $format
    if ($LASTEXITCODE -ne 0) { throw "InstallerBuilder failed with exit code $LASTEXITCODE." }
    return
}
if (-not (Test-Path -LiteralPath $NsisCompiler -PathType Leaf)) { throw "NSIS compiler was not found: $NsisCompiler" }

try {
$selfContained = (-not $RuntimeNotIncluded).ToString().ToLowerInvariant()
dotnet publish (Join-Path $repository "AthanTime.Net/AthanTime.Net.csproj") `
    -c Release -r win-x64 --self-contained $selfContained -p:Version=$Version `
    "-p:AthanRuntimeNotIncluded=$($RuntimeNotIncluded.IsPresent)" `
    -p:PublishSingleFile=false -p:DebugType=None -o $publishDirectory
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE." }
if ($RuntimeNotIncluded) {
    $configPath = Join-Path $publishDirectory 'AthanTime.Net.runtimeconfig.json'
    $framework = (Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json).runtimeOptions.framework
    if ($framework.name -ne 'Microsoft.NETCore.App' -or $framework.version -notmatch '^\d+\.\d+\.\d+$') {
        throw 'Runtime-free Setup requires a stable Microsoft.NETCore.App version.'
    }
    $runtimeSeries = ([version]$framework.version).ToString(2)
    $runtimeUrl = "https://dotnet.microsoft.com/en-us/download/dotnet/$runtimeSeries"
    @"
Athan Time for Windows x64

1. Open $runtimeUrl
2. Under .NET Runtime $runtimeSeries, download the Windows x64 installer.
3. Run the Microsoft installer, then run Athan Time Setup again.

Use the latest patch in the $runtimeSeries series (minimum $($framework.version)).
You can confirm it is installed by running dotnet --list-runtimes.
Look for Microsoft.NETCore.App $runtimeSeries.x in the x64 installation.
"@ | Set-Content -LiteralPath (Join-Path $publishDirectory 'INSTALL-DOTNET-RUNTIME.txt') -Encoding UTF8
}
if ($signing) { & $signScript -Path $publishDirectory }

# Compile an exact payload list into the uninstaller; preserve user-added files.
$instructions = [Collections.Generic.List[string]]::new()
$instructions.Add('!macro RemovePublishedFiles')
foreach ($file in Get-ChildItem -LiteralPath $publishDirectory -Recurse -File) {
    $relative = $file.FullName.Substring($publishDirectory.Length + 1).Replace('$', '$$')
    $instructions.Add('  Delete "$INSTDIR\' + $relative + '"')
}
foreach ($directory in (Get-ChildItem -LiteralPath $publishDirectory -Recurse -Directory | Sort-Object { $_.FullName.Length } -Descending)) {
    $relative = $directory.FullName.Substring($publishDirectory.Length + 1).Replace('$', '$$')
    $instructions.Add('  RMDir "$INSTDIR\' + $relative + '"')
}
$instructions.Add('!macroend')
[IO.File]::WriteAllLines($uninstallInclude, $instructions, [Text.UTF8Encoding]::new($false))

New-Item -ItemType Directory -Force -Path $outputDirectory | Out-Null
$compilerOutput = $outputDirectory
if ($signing) {
    New-Item -ItemType Directory -Force -Path $signedOutput | Out-Null
    $compilerOutput = $signedOutput
}
$compilerArguments = @("/DAPP_VERSION=$Version", "/DPUBLISH_DIR=$publishDirectory",
    "/DOUTPUT_DIR=$compilerOutput", "/DUNINSTALL_INCLUDE=$uninstallInclude")
if ($RuntimeNotIncluded) { $compilerArguments += @("/DDOTNET_SERIES=$runtimeSeries", "/DDOTNET_MIN_VERSION=$($framework.version)") }
if ($signing) { $compilerArguments += "/DSIGN_SCRIPT=$signScript" }
& $NsisCompiler @compilerArguments (Join-Path $PSScriptRoot "AthanTime.nsi")
if ($LASTEXITCODE -ne 0) { throw "NSIS failed with exit code $LASTEXITCODE." }
if ($signing) {
    $package = Join-Path $signedOutput $packageName
    & $signScript -Path $package
    Move-Item -LiteralPath $package -Destination (Join-Path $outputDirectory $packageName) -Force
}
} finally {
    if (Test-Path -LiteralPath $publishDirectory) {
        Remove-Item -LiteralPath $publishDirectory -Recurse -Force
    }
    if (Test-Path -LiteralPath $uninstallInclude) { Remove-Item -LiteralPath $uninstallInclude -Force }
    if (Test-Path -LiteralPath $signedOutput) { Remove-Item -LiteralPath $signedOutput -Recurse -Force }
}
