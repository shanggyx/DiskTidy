#Requires -Version 7.2
# Post-release smoke test. Both clients are QA builds from this source tree.
# The older version number exercises the update prompt even when the actual
# previous release has a network bug. Verify.ps1 tests actual signed old modules.
param([version]$Previous=((Get-Content -LiteralPath "$PSScriptRoot\Release.json" -Raw | ConvertFrom-Json).previous),
      [version]$Current=((Get-Content -LiteralPath "$PSScriptRoot\Release.json" -Raw | ConvertFrom-Json).version))
$ErrorActionPreference='Stop'
$homeDir='F:\UserData\DiskTidy'
$qa="$homeDir\QA"
if(!(Test-Path -LiteralPath $qa) -or (Get-PSDrive F).Free -lt 1GB){throw 'F 盘测试目录不可用或空间不足'}
if($Current -le $Previous -or $Previous.Revision -ge 0 -or $Current.Revision -ge 0){throw '请指定递增的三段版本号'}
$v=$Current.ToString(3)
$old=$Previous.ToString(3)
$env:TEMP=$env:TMP="$homeDir\Build"
& "$PSScriptRoot\Build.ps1" -Version $Current -QA
& "$PSScriptRoot\Build.ps1" -Version $Previous -QA
$dist="$homeDir\Releases\$v"
$downloadDir="$qa\GitHub-$v"
$qaBin="$qa\release-$v\DiskTidy.exe"
$result=$null
foreach($attempt in 1..6){
    $start=[DateTime]::UtcNow.AddSeconds(-2)
    $test=Start-Process -FilePath $qaBin -ArgumentList '--qa-feed' -WindowStyle Hidden -WorkingDirectory $qa -Wait -PassThru
    if($test.ExitCode -eq 0 -and (Test-Path -LiteralPath "$downloadDir\check.txt")){
        $item=Get-Item -LiteralPath "$downloadDir\check.txt"
        if($item.LastWriteTimeUtc -ge $start -and (Get-Content -LiteralPath $item.FullName -Raw).StartsWith("GitHub $v ")){
            $result=$item
            break
        }
    }
    if($attempt -lt 6){Write-Output "GitHub 最新下载链接暂未就绪，等待刷新 ($attempt/6)";Start-Sleep -Seconds 8}
}
if(!$result){throw "GitHub 最新版本未能验证为 v$v，请检查网络与签名清单。"}
Get-Content -LiteralPath $result.FullName
if((Get-FileHash -LiteralPath "$downloadDir\DiskTidy-$v.dtu").Hash -ne (Get-FileHash -LiteralPath "$dist\DiskTidy-$v.dtu").Hash){throw '远端更新包与发布的内容不同'}
foreach($item in @('latest.json','SHA256SUMS.txt',"DiskTidy-$v-Setup.exe","DiskTidy-$v-full.zip","DiskTidy-$v-source.zip")){
    $url="https://github.com/shanggyx/DiskTidy/releases/latest/download/$item"
    $response=Invoke-WebRequest -Uri $url -UserAgent 'DiskTidy-Release-Validation' -TimeoutSec 40 -PassThru -OutFile "$downloadDir\$item"
    if((Get-FileHash -LiteralPath "$downloadDir\$item").Hash -ne (Get-FileHash -LiteralPath "$dist\$item").Hash){throw "公开下载校验失败 $item"}
    "$item HTTP $($response.StatusCode) matched"
}
$signed=(Get-Content -LiteralPath "$downloadDir\latest.json" -Raw | ConvertFrom-Json).payload | ConvertFrom-Json
if ($Current -ge [version]'0.3.4'){
    $head=git -C $PSScriptRoot rev-parse "refs/tags/v$v"
    if($LASTEXITCODE -ne 0 -or $signed.commit -cne $head -or
       $signed.sourceSha256 -ne (Get-FileHash -LiteralPath "$downloadDir\DiskTidy-$v-source.zip").Hash){
        throw '已下载源码与签名清单或 Git 标签不一致。'
    }
    "PASS signed source SHA256 and matching commit $head"
}
"PASS anonymous public GitHub latest, manifest signature and all six downloads"

$oldQA="$qa\release-$old"
$folder="$qa\live-test-$([Guid]::NewGuid().ToString('N'))"
[IO.Directory]::CreateDirectory("$folder\Updates")|Out-Null
Copy-Item -LiteralPath "$oldQA\DiskTidy.exe" -Destination $folder
Copy-Item -LiteralPath "$oldQA\Updates\DiskTidy.dtu" -Destination "$folder\Updates"
Copy-Item -LiteralPath "$dist\DiskTidy-$v.dtu" -Destination "$folder\Updates\qa-local-newer.dtu"
$run=Start-Process -FilePath "$folder\DiskTidy.exe" -ArgumentList '--qa-apply' -WorkingDirectory $folder -WindowStyle Hidden -Wait -PassThru
if($run.ExitCode -ne 0){Get-Content -LiteralPath "$homeDir\startup.log" -Tail 9;throw '真实远端界面升级验证失败'}
Get-Content -LiteralPath "$folder\offline-check.txt"
Get-Content -LiteralPath "$qa\live-upgrade.txt"
if ((Get-FileHash -LiteralPath "$folder\Updates\DiskTidy.dtu").Hash -ne (Get-FileHash -LiteralPath "$dist\DiskTidy-$v.dtu").Hash){throw '安装组件不匹配'}
$run=Start-Process -FilePath "$folder\DiskTidy.exe" -ArgumentList '--health',"$v.0" -WorkingDirectory $folder -WindowStyle Hidden -Wait -PassThru
if ($run.ExitCode -ne 0){throw '升级后启动失败'}
'PASS QA remote release detection, cancel, manual download, validation, install, restart'
