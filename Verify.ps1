#Requires -Version 7.2
param([version]$Previous=((Get-Content -LiteralPath "$PSScriptRoot\Release.json" -Raw | ConvertFrom-Json).previous),
      [version]$Current=((Get-Content -LiteralPath "$PSScriptRoot\Release.json" -Raw | ConvertFrom-Json).version))
$ErrorActionPreference='Stop'
$base="F:\UserData\DiskTidy"
$qa="$base\QA"
$env:TEMP=$env:TMP="$base\Build"
$old=$Previous.ToString(3);$new=$Current.ToString(3)
if($Current -le $Previous){throw '升级版本必须高于原版本'}
function Invoke-HiddenCheck($Exe,[string[]]$Params,[int]$Expected){
    $p=Start-Process -FilePath $Exe -ArgumentList $Params -WindowStyle Hidden -WorkingDirectory (Split-Path $Exe) -Wait -PassThru
    if($p.ExitCode -ne $Expected){throw "$Exe $Params returned $($p.ExitCode)"}
}
$folder=Join-Path $qa ('upgrade-'+[Guid]::NewGuid().ToString('N'))
$updates="$folder\Updates"
[IO.Directory]::CreateDirectory($updates) | Out-Null
$bin="$folder\DiskTidy.exe"
$now="$updates\DiskTidy.dtu"
$prior="$base\Releases\$old\DiskTidy-$old.dtu"
$patch="$base\Releases\$new\DiskTidy-$new.dtu"
Copy-Item -LiteralPath "$qa\release-$new\DiskTidy.exe" -Destination $bin
Copy-Item -LiteralPath $prior -Destination $now
$original=(Get-FileHash -LiteralPath $now).Hash
$dataBefore=Get-ChildItem -LiteralPath "$base\Data" -File -Recurse | Where-Object Extension -NE '.lock' | Get-FileHash | Sort-Object Path
Invoke-HiddenCheck $bin @('--health',"$old.0") 0
$bad=[IO.File]::ReadAllBytes($patch)
$bad[300]=$bad[300] -bxor 1
[IO.File]::WriteAllBytes("$updates\tampered.dtu",$bad)
Invoke-HiddenCheck $bin @('--test-update') 9
if((Get-FileHash -LiteralPath $now).Hash -ne $original){throw '错误更新包影响了原文件'}
[IO.File]::WriteAllText("$folder\fail-boot.test",'QA only')
Copy-Item -LiteralPath $patch -Destination "$updates\new.dtu"
Invoke-HiddenCheck $bin @('--test-update') 1
if((Get-FileHash -LiteralPath $now).Hash -ne $original){throw '回滚校验失败'}
Invoke-HiddenCheck $bin @('--health',"$old.0") 0
Rename-Item -LiteralPath "$folder\fail-boot.test" -NewName 'rollback-tested.txt'
Copy-Item -LiteralPath $patch -Destination "$updates\new.dtu"
Invoke-HiddenCheck $bin @('--test-update') 0
Invoke-HiddenCheck $bin @('--health',"$new.0") 0
if((Get-FileHash -LiteralPath $now).Hash -ne (Get-FileHash -LiteralPath $patch).Hash){throw '升级校验失败'}
if(Test-Path -LiteralPath "$updates\new.dtu"){throw '遗留已安装更新包'}
Copy-Item -LiteralPath $prior -Destination "$updates\old.dtu"
Invoke-HiddenCheck $bin @('--test-update') 9
$setup="$base\Releases\$new\DiskTidy-$new-Setup.exe"
Invoke-HiddenCheck $setup @('--qa') 0
$dataAfter=Get-ChildItem -LiteralPath "$base\Data" -File -Recurse | Where-Object Extension -NE '.lock' | Get-FileHash | Sort-Object Path
if(Compare-Object @($dataBefore) @($dataAfter) -Property Path,Hash){throw '更新改动了用户数据'}
Get-Content -LiteralPath "$folder\verified.txt"
"PASS $old -> $new, signature rejection, rollback, restart, no consumed package left, downgrade rejection, preserved data, full install."
