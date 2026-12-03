param(
    [string]$Version = '0.1.0',
    [string]$RobotStudioBin = 'C:\Program Files (x86)\ABB\RobotStudio 2026\Bin',
    [string]$DotNet = 'dotnet'
)
$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw 'Version must be numeric, for example 0.1.0.' }
$root = Split-Path -Parent $PSScriptRoot
$outputDirectory = Join-Path $root 'dist'
$packageName = "VitalikMk.RobotStudioApiCore-$Version"
$output = Join-Path $outputDirectory "$packageName.rspak"
if (Test-Path -LiteralPath $output) { throw "Package already exists: $output" }
$staging = Join-Path ([IO.Path]::GetTempPath()) ('robotstudio-api-package-' + [guid]::NewGuid().ToString('N'))
try {
    & $DotNet build (Join-Path $root 'src\RobotStudioApiCore.csproj') --configuration Release "-p:RobotStudioBin=$RobotStudioBin"
    if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
    $packageRoot = Join-Path $staging $packageName
    $addinDir = Join-Path $packageRoot 'RobotStudio\Add-In-net10.0'
    $docDir = Join-Path $packageRoot 'Documentation'
    New-Item -ItemType Directory -Force -Path $addinDir, $docDir | Out-Null
    Copy-Item -LiteralPath (Join-Path $root 'src\bin\Release\net10.0-windows\RobotStudioApiCore.dll') -Destination $addinDir
    Copy-Item -LiteralPath (Join-Path $root 'README.md'), (Join-Path $root 'LICENSE') -Destination $docDir
    [xml]$addin = Get-Content -Raw (Join-Path $root 'src\RobotStudioApiCore.rsaddin.template')
    $ns = [Xml.XmlNamespaceManager]::new($addin.NameTable)
    $ns.AddNamespace('a', 'urn:abb-robotics-robotstudio-addin')
    $pathNode = $addin.SelectSingleNode('/a:RobotStudioAddIn/a:Assembly/a:Path', $ns)
    if (-not $pathNode) { throw 'Missing template assembly path.' }
    [void]$pathNode.ParentNode.RemoveChild($pathNode)
    $addin.Save((Join-Path $addinDir 'RobotStudioApiCore.rsaddin'))
    $manifest = @'
<?xml version="1.0" encoding="utf-8"?>
<DistributionPackage>
  <Title>RobotStudio API Core</Title>
  <Creator>VitalikMk</Creator>
  <Description>Experimental local HTTP bridge for RobotStudio</Description>
  <SideBySide>false</SideBySide>
</DistributionPackage>
'@
    [IO.File]::WriteAllText((Join-Path $packageRoot 'manifest.xml'), $manifest, [Text.UTF8Encoding]::new($false))
    New-Item -ItemType Directory -Force -Path $outputDirectory | Out-Null
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($staging, $output)
    Write-Output "Experimental package created: $output"
} finally {
    if (Test-Path -LiteralPath $staging) {
        $resolvedStaging = (Resolve-Path -LiteralPath $staging).Path
        $resolvedTemp = (Resolve-Path -LiteralPath ([IO.Path]::GetTempPath())).Path.TrimEnd('\')
        if ((Split-Path -Parent $resolvedStaging).TrimEnd('\') -ne $resolvedTemp -or
            (Split-Path -Leaf $resolvedStaging) -notmatch '^robotstudio-api-package-[0-9a-f]{32}$') {
            throw 'Unexpected staging path; temporary files were not removed.'
        }
        Remove-Item -LiteralPath $resolvedStaging -Recurse -Force
    }
}
