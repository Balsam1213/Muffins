param(
    [Parameter(Mandatory)]
    [string] $InnoCompiler,
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string] $Version,
    [string] $DotNet = 'dotnet'
)

$ErrorActionPreference = 'Stop'
$Project = Join-Path $PSScriptRoot 'Muffins.csproj'
if (-not $PSBoundParameters.ContainsKey('Version')) {
    $Version = ([xml](Get-Content -LiteralPath $Project -Raw)).Project.PropertyGroup.Version
}
$Compiler = (Get-Item -LiteralPath $InnoCompiler).FullName
if ([IO.Path]::GetFileName($Compiler) -ne 'ISCC.exe') {
    throw 'Pass the path to the Inno Setup 7 ISCC.exe compiler.'
}

$OutputDir = Join-Path $PSScriptRoot "dist/$Version"
$Portable = Join-Path $OutputDir "Muffins-$Version-win-x64-Portable.zip"
$SetupName = "Muffins-$Version-win-x64-Setup"
$Setup = Join-Path $OutputDir "$SetupName.exe"
if ((Test-Path -LiteralPath $Portable) -or (Test-Path -LiteralPath $Setup)) {
    throw "Release files already exist in $OutputDir. Move them before rebuilding this version."
}

$Stage = Join-Path $PSScriptRoot "obj/release/$Version/$([guid]::NewGuid().ToString('N'))"
$Published = Join-Path $Stage 'Muffins'
& $DotNet publish $Project -c Release -r win-x64 --self-contained true "-p:Version=$Version" -o $Published
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE." }

foreach ($Document in 'README.md', 'CHANGELOG.md', 'AGENTS.md') {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $Document) -Destination $Published
}

$CompilerArguments = @(
    "/DAppVersion=$Version", "/DSourceDir=$Published", "/F$SetupName", "/O$Stage",
    (Join-Path $PSScriptRoot 'installer/Muffins.iss')
)
& $Compiler @CompilerArguments
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed with exit code $LASTEXITCODE." }

$StagedZip = Join-Path $Stage ([IO.Path]::GetFileName($Portable))
Compress-Archive -LiteralPath $Published -DestinationPath $StagedZip
New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null
Move-Item -LiteralPath (Join-Path $Stage "$SetupName.exe") -Destination $Setup
Move-Item -LiteralPath $StagedZip -Destination $Portable
Get-FileHash -LiteralPath $Setup, $Portable -Algorithm SHA256 | Select-Object Hash, Path
