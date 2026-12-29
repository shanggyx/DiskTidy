#Requires -Version 7.2
param([version]$Version=((Get-Content -LiteralPath "$PSScriptRoot\Release.json" -Raw | ConvertFrom-Json).version))
$ErrorActionPreference='Stop'
Set-Location -LiteralPath $PSScriptRoot
$base='F:\UserData\DiskTidy'
$qa="$base\QA"
if (!(Test-Path -LiteralPath "$base\Build") -or !(Test-Path -LiteralPath $qa)){throw '请先运行 Build.ps1。'}
$env:TEMP=$env:TMP="$base\Build"
$fx='C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
& "$fx\csc.exe" /nologo /optimize+ /target:winexe /platform:x64 /out:"$qa\checks.exe" Core.cs Vault.cs Reports.cs Schedule.cs Checks.cs
if($LASTEXITCODE -ne 0){throw 'compile failure'}
$proc=Start-Process -FilePath "$qa\checks.exe" -WindowStyle Hidden -PassThru -Wait
Get-Content -LiteralPath "$qa\checks.txt"
if($proc.ExitCode -ne 0){throw 'checks failed'}
& "$PSScriptRoot\Build.ps1" -Version $Version -QA
$proc=Start-Process -FilePath "$qa\release-$Version\DiskTidy.exe" -ArgumentList '--render' -WindowStyle Hidden -PassThru -Wait
Get-Content -LiteralPath "$qa\ui-check.txt"
if(Test-Path -LiteralPath "$qa\window.txt"){Get-Content -LiteralPath "$qa\window.txt"}
if($proc.ExitCode -ne 0){Get-Content -LiteralPath "$base\startup.log" -Tail 15;throw 'UI tests failed'}
