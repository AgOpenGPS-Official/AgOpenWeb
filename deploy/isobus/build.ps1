# Windows x64, PowerShell 7, Git, CMake 3.28+, Visual Studio C++ and .NET 10 SDK.
param([string]$Output = "$PSScriptRoot/../../dist/agopenweb-win-x64")
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot/../..").Path
$work = (New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ("aow-" + [guid]::NewGuid().ToString("N")))).FullName
function Invoke-BuildStep($exe, [string[]]$arguments) {
    & $exe @arguments
    if ($LASTEXITCODE) { throw "$exe failed ($LASTEXITCODE)" }
}
function Get-PinnedSource($repo, $revision, $name) {
    $dir = Join-Path $work $name
    Invoke-BuildStep git @('init','-q',$dir)
    Invoke-BuildStep git @('-C',$dir,'fetch','--depth=1',"https://github.com/$repo.git",$revision)
    Invoke-BuildStep git @('-C',$dir,'checkout','--detach',$revision)
    if (Test-Path "$PSScriptRoot/$name.patch") {
        Invoke-BuildStep git @('-C',$dir,'apply',"$PSScriptRoot/$name.patch")
    }
}
Write-Host "Dependency sources and intermediate files: $work"
Get-PinnedSource 'chriskinal/SharpIsoTerm' '99ad66a5fd19cda1311648180dfa205d14edadfd' 'SharpIsoTerm'
Get-PinnedSource 'Open-Agriculture/AgIsoStack-plus-plus' '62d47e3c4ae98eade01d0165d913b674ac7f1488' 'AgIsoStack'
Get-PinnedSource 'AgOpenGPS-Official/AOG-TaskController' '4af9d6f060750c43c0670c7eeaa6edb2f816e1a6' 'TC'
Copy-Item "$PSScriptRoot/embedded_tc.cpp" "$work/SharpIsoTerm/native/"
Invoke-BuildStep cmake @('-S',"$work/SharpIsoTerm/native",'-B',"$work/build",'-A','x64',"-DISOSHIM_STACK_DIR=$work/AgIsoStack","-DAOG_TC_DIR=$work/TC")
Invoke-BuildStep cmake @('--build',"$work/build",'--config','Release','--target','isoshim','--parallel','3')
Invoke-BuildStep dotnet @('publish',"$root/Platforms/AgOpenWeb.Desktop",'-c','Release','-r','win-x64','--self-contained','true',"-p:SharpIsoTermDir=$work/SharpIsoTerm",'-p:EnablePcanTc=true','-p:DesktopOnly=true','-o',$Output)
Copy-Item "$work/build/Release/isoshim.dll" "$Output/isoshim.dll"
Write-Host "Enable VT with AGOPENWEB_FEATURES=vt and launch $Output/AgOpenWeb.Desktop.exe"
