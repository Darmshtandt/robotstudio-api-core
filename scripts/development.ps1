param(
    [string]$RobotStudioBin = 'C:\Program Files (x86)\ABB\RobotStudio 2026\Bin',
    [string]$DotNet = 'dotnet',
    [string]$PackagesDirectory = (Join-Path $env:LOCALAPPDATA 'ABB\DistributionPackages2'),
    [string]$DisableAutoloadManifest,
    [switch]$Launch
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$devRoot = Join-Path $PackagesDirectory 'VitalikMk.RobotStudioApiCore-Dev-0.1.0'
$devAddin = Join-Path $devRoot 'RobotStudio\Add-In-net10.0'
$devDll = Join-Path $devAddin 'RobotStudioApiCoreDevelopment.dll'
$exe = Join-Path $RobotStudioBin 'RobotStudio.exe'

if (Get-Process -Name RobotStudio -ErrorAction SilentlyContinue) {
    throw 'Close RobotStudio safely before deploying. This script cannot verify all open projects, controller states or temporary objects and will not close it.'
}
if (-not (Test-Path -LiteralPath $exe)) { throw 'RobotStudio executable not found.' }
if ($DisableAutoloadManifest) {
    if (-not (Test-Path -LiteralPath $DisableAutoloadManifest -PathType Leaf)) { throw 'The specified add-in manifest was not found.' }
    [xml]$old = Get-Content -Raw -LiteralPath $DisableAutoloadManifest
    if ($old.RobotStudioAddIn.ApplicationId -ne 'local.robotstudio.api.core') { throw 'The specified manifest does not have the expected production ApplicationId.' }
}
if (Test-Path -LiteralPath $devRoot) {
    $marker = Join-Path $devRoot '.robotstudio-api-core-development'
    if (-not (Test-Path -LiteralPath $marker)) { throw 'Development directory already exists without the expected marker.' }
}
if (Test-Path -LiteralPath (Join-Path $devAddin 'RobotStudioApiCore.dll')) {
    throw 'An older development DLL exists in the destination. Inspect it and resolve the duplicate manually before deploying.'
}

& $DotNet build (Join-Path $root 'src\RobotStudioApiCore.csproj') --configuration Release "-p:RobotStudioBin=$RobotStudioBin" '-p:AssemblyName=RobotStudioApiCoreDevelopment'
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
$builtDll = Join-Path $root 'src\bin\Release\net10.0-windows\RobotStudioApiCoreDevelopment.dll'
[xml]$addin = Get-Content -Raw (Join-Path $root 'src\RobotStudioApiCore.rsaddin.template')
$addin.RobotStudioAddIn.autoLoad = 'true'
$addin.RobotStudioAddIn.ApplicationId = 'local.robotstudio.api.core.development'
$addin.RobotStudioAddIn.DisplayName = 'RobotStudio API Core Development'
$addin.RobotStudioAddIn.Assembly.FileName = 'RobotStudioApiCoreDevelopment.dll'
$ns = [Xml.XmlNamespaceManager]::new($addin.NameTable)
$ns.AddNamespace('a', 'urn:abb-robotics-robotstudio-addin')
$pathNode = $addin.SelectSingleNode('/a:RobotStudioAddIn/a:Assembly/a:Path', $ns)
if (-not $pathNode) { throw 'Development template path not found.' }
[void]$pathNode.ParentNode.RemoveChild($pathNode)

if (Get-Process -Name RobotStudio -ErrorAction SilentlyContinue) { throw 'RobotStudio started during the build; deployment cancelled.' }
New-Item -ItemType Directory -Force -Path $devAddin | Out-Null
[IO.File]::WriteAllText((Join-Path $devRoot '.robotstudio-api-core-development'), 'RobotStudio API Core development deployment')
$manifest = '<DistributionPackage><Title>RobotStudio API Core Development</Title><Creator>VitalikMk</Creator><SideBySide>false</SideBySide></DistributionPackage>'
[IO.File]::WriteAllText((Join-Path $devRoot 'manifest.xml'), $manifest)
Copy-Item -LiteralPath $builtDll -Destination $devDll -Force
$addin.Save((Join-Path $devAddin 'RobotStudioApiCore.rsaddin'))
if ((Get-FileHash -LiteralPath $builtDll).Hash -ne (Get-FileHash -LiteralPath $devDll).Hash) { throw 'Deployment hash mismatch.' }
if ($DisableAutoloadManifest) {
    $old.RobotStudioAddIn.autoLoad = 'false'
    $old.Save($DisableAutoloadManifest)
    Write-Output 'Autoload disabled in the specified add-in manifest.'
}
Write-Output "Development add-in deployed to: $devAddin"

if ($Launch) {
    Start-Process -FilePath $exe -WindowStyle Hidden
    $tokenFile = Join-Path $env:LOCALAPPDATA 'RobotStudioApiCore\token.txt'
    $deadline = (Get-Date).AddSeconds(90)
    do {
        Start-Sleep -Seconds 2
        try {
            $token = (Get-Content -LiteralPath $tokenFile -Raw).Trim()
            $status = Invoke-RestMethod 'http://127.0.0.1:8766/api/status' -Headers @{ 'X-RobotStudio-Token' = $token } -TimeoutSec 2
            if ($status.assemblyPath -and ([IO.Path]::GetFullPath($status.assemblyPath) -ieq [IO.Path]::GetFullPath($devDll))) {
                Write-Output 'Development add-in loaded from the expected path.'
                $status | Select-Object station,stationFile,stationDirty,simulationState,assemblyPath
                return
            }
        } catch { }
    } while ((Get-Date) -lt $deadline)
    throw 'The expected development listener was not verified. Inspect RobotStudio and existing listeners before retrying.'
}
