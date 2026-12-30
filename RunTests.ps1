#Requires -Version 7.2
param([version]$Version=((Get-Content -LiteralPath "$PSScriptRoot\Release.json" -Raw | ConvertFrom-Json).version))
$ErrorActionPreference='Stop'
Set-Location -LiteralPath $PSScriptRoot
$base='F:\UserData\DiskTidy'
$qa="$base\QA"
if (!(Test-Path -LiteralPath "$base\Build") -or !(Test-Path -LiteralPath $qa)){throw '请先运行 Build.ps1。'}
$env:TEMP=$env:TMP="$base\Build"
$fx='C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
& "$fx\csc.exe" /nologo /optimize+ /target:winexe /platform:x64 /define:QA /codepage:65001 /out:"$qa\checks.exe" UserPaths.cs Core.cs Space.cs Advice.cs Removal.cs Recycling.cs Storage.cs Reports.cs Schedule.cs Checks.cs
if($LASTEXITCODE -ne 0){throw 'compile failure'}
$proc=Start-Process -FilePath "$qa\checks.exe" -WindowStyle Hidden -PassThru -Wait
Get-Content -LiteralPath "$qa\checks.txt"
if($proc.ExitCode -ne 0){throw 'checks failed'}
& "$fx\csc.exe" /nologo /platform:x64 /optimize+ /codepage:65001 /target:winexe /define:QA "/r:$fx\System.Runtime.Serialization.dll" "/r:$fx\Microsoft.CSharp.dll" "/r:$fx\System.Security.dll" "/r:$fx\System.Web.Extensions.dll" "/out:$qa\advice-checks.exe" UserPaths.cs Core.cs Space.cs Advice.cs AI.cs Agents.cs Models.cs AiChecks.cs
if($LASTEXITCODE -ne 0){throw 'AI 测试程序编译失败'}
$test=Start-Process -FilePath "$qa\advice-checks.exe" -WindowStyle Hidden -WorkingDirectory $qa -Wait -PassThru
Get-Content -LiteralPath "$qa\ai-offline.txt" -Encoding UTF8
if($test.ExitCode -ne 0){throw 'AI 离线验证失败'}
& "$PSScriptRoot\Build.ps1" -Version $Version -QA
$proc=Start-Process -FilePath "$qa\release-$Version\DiskTidy.exe" -ArgumentList '--render' -WindowStyle Hidden -PassThru -Wait
Get-Content -LiteralPath "$qa\ui-check.txt"
if(Test-Path -LiteralPath "$qa\window.txt"){Get-Content -LiteralPath "$qa\window.txt"}
if($proc.ExitCode -ne 0){Get-Content -LiteralPath "$base\startup.log" -Tail 15;throw 'UI tests failed'}
