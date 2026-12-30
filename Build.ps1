#Requires -Version 7.2
param([version]$Version=((Get-Content -LiteralPath "$PSScriptRoot\Release.json" -Raw | ConvertFrom-Json).version),[switch]$QA,[switch]$Deliver,
      [string]$SourceCommit,[string]$SourceSha256)
$ErrorActionPreference="Stop"
Set-Location -LiteralPath $PSScriptRoot
$base='F:\UserData\DiskTidy'
if (!(Test-Path -LiteralPath 'F:\') -or (Get-PSDrive F).Free -lt 1GB){ throw 'F 盘目录不可用或空间不足。' }
if ($Version.Build -lt 0 -or $Version.Revision -ge 0){throw '版本号应为三段数字'}
if (!$QA -and (Test-Path -LiteralPath "$base\Build\published-$Version.json")){ throw '此版本已发布，请递增版本号。' }
if (!(Test-Path -LiteralPath $base) -and (Test-Path -LiteralPath "$env:LOCALAPPDATA\Programs\DiskTidy\DiskTidy.exe")){throw '已有安装版且原工作区缺失，请先恢复 F 盘数据。'}
$build=Join-Path $base 'Build'
[IO.Directory]::CreateDirectory($build) | Out-Null
[IO.Directory]::CreateDirectory("$base\QA") | Out-Null
$env:TEMP=$env:TMP=$build
$v=$Version.ToString(3)
$out=if ($QA){"$base\QA\release-$v"}else{"$build\release-$v"}
[IO.Directory]::CreateDirectory("$out\Updates") | Out-Null
$fx='C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
$flags=@('/nologo','/platform:x64','/optimize+','/codepage:65001',"/r:$fx\WPF\PresentationCore.dll","/r:$fx\WPF\PresentationFramework.dll","/r:$fx\WPF\WindowsBase.dll","/r:$fx\System.Xaml.dll","/r:$fx\System.Runtime.Serialization.dll","/r:$fx\Microsoft.CSharp.dll","/r:$fx\System.Security.dll","/r:$fx\System.Web.Extensions.dll")
$src=@('UserPaths.cs','Core.cs','Space.cs','SpaceUI.cs','Reports.cs','Removal.cs','Recycling.cs','Storage.cs','Advice.cs','AI.cs','Agents.cs','Models.cs','ReviewUI.cs','OperationUI.cs','Preferences.cs','Schedule.cs','Filters.cs','Shell.cs','Remote.cs','FolderPicker.cs','UI.cs')
if ($QA){ $flags+='/define:QA';$src+='UiTests.cs' }
function Invoke-Compiler([string[]]$Inputs){
    & "$fx\csc.exe" @flags @Inputs
    if($LASTEXITCODE -ne 0){ throw '编译失败' }
}
$icon=Join-Path $build 'DiskTidy.ico'
Add-Type -AssemblyName System.Drawing
$bmp=[Drawing.Bitmap]::new(64,64)
$g=[Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode='AntiAlias'
$bg=[Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml('#70E1BF'))
$fg=[Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml('#143446'))
$round=[Drawing.Drawing2D.GraphicsPath]::new()
$round.AddArc(0,0,28,28,180,90);$round.AddArc(35,0,28,28,270,90);$round.AddArc(35,35,28,28,0,90);$round.AddArc(0,35,28,28,90,90);$round.CloseFigure()
$g.FillPath($bg,$round)
$g.FillPolygon($fg,[Drawing.Point[]]@([Drawing.Point]::new(14,14),[Drawing.Point]::new(37,14),[Drawing.Point]::new(50,24),[Drawing.Point]::new(27,24)))
$g.FillPolygon($fg,[Drawing.Point[]]@([Drawing.Point]::new(14,28),[Drawing.Point]::new(50,28),[Drawing.Point]::new(50,38),[Drawing.Point]::new(24,38)))
$g.FillRectangle($fg,14,42,36,9)
$png=[IO.MemoryStream]::new()
$bmp.Save($png,[Drawing.Imaging.ImageFormat]::Png)
$w=[IO.BinaryWriter]::new([IO.File]::Create($icon))
$w.Write([byte[]](0,0,1,0,1,0,64,64,0,0,1,0,32,0));$w.Write([int]$png.Length);$w.Write([int]22);$w.Write($png.ToArray())
$w.Dispose();$png.Dispose();$g.Dispose();$bmp.Dispose();$round.Dispose();$bg.Dispose();$fg.Dispose()
$keyPath=Join-Path $build 'local-signing.dpapi'
$rsa=[Security.Cryptography.RSA]::Create(2048)
$scope=[Security.Cryptography.DataProtectionScope]::CurrentUser
if(Test-Path -LiteralPath $keyPath){
    $bytes=[Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($keyPath),$null,$scope)
    $read=0
    $rsa.ImportRSAPrivateKey($bytes,[ref]$read)
    [Array]::Clear($bytes,0,$bytes.Length)
}else{
    if((Test-Path -LiteralPath "$base\App\DiskTidy.exe") -or (Test-Path -LiteralPath "$env:LOCALAPPDATA\Programs\DiskTidy\DiskTidy.exe")){throw '缺少原签名密钥，已停止构建。'}
    [IO.File]::WriteAllBytes($keyPath,[Security.Cryptography.ProtectedData]::Protect($rsa.ExportRSAPrivateKey(),$null,$scope))
}
[IO.File]::WriteAllText("$build\public.xml",$rsa.ToXmlString($false))
$asm='[assembly:System.Reflection.AssemblyVersion("'+$v+'.0")][assembly:System.Reflection.AssemblyProduct("DiskTidy")]'
[IO.File]::WriteAllText("$build\Version.cs",$asm)
Invoke-Compiler (@('/target:library',"/out:$build\DiskTidy.Core.dll",'/resource:Main.xaml,Main.xaml',"$build\Version.cs")+$src)
$stream=[IO.MemoryStream]::new()
$deflate=[IO.Compression.DeflateStream]::new($stream,[IO.Compression.CompressionLevel]::Optimal,$true)
$deflate.Write([IO.File]::ReadAllBytes("$build\DiskTidy.Core.dll"))
$deflate.Dispose()
$body=$stream.ToArray()
$sig=$rsa.SignData($body,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1)
$stream.Dispose()
[IO.File]::WriteAllBytes("$out\Updates\DiskTidy.dtu",[byte[]]($sig+$body))
Invoke-Compiler @('/target:winexe',"/out:$out\DiskTidy.exe","/win32icon:$icon","/resource:$build\public.xml,public.xml","$build\Version.cs",'UserPaths.cs','SystemEntry.cs','Loader.cs')
function Invoke-Health([string]$Folder){
    $p=Start-Process -FilePath "$Folder\DiskTidy.exe" -ArgumentList @('--health',"$v.0") -WindowStyle Hidden -WorkingDirectory $Folder -Wait -PassThru
    if($p.ExitCode -ne 0){throw "启动自检失败 $($p.ExitCode)"}
}
Invoke-Health $out
if($Deliver -and $QA){ throw '禁止部署 QA。' }
if(!$QA){
    $dist="$base\Releases\$v"
    [IO.Directory]::CreateDirectory($dist) | Out-Null
    Copy-Item -LiteralPath "$out\Updates\DiskTidy.dtu" -Destination "$dist\DiskTidy-$v.dtu" -Force
    $archive="$dist\DiskTidy-$v-full.zip"
    if(Test-Path -LiteralPath $archive){[IO.File]::Delete($archive)}
    $zip=[IO.Compression.ZipFile]::Open($archive,[IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach($item in 'DiskTidy.exe','Updates/DiskTidy.dtu'){
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,"$out\$item",$item) | Out-Null
        }
    } finally {$zip.Dispose()}
    Invoke-Compiler @('/target:winexe',"/out:$dist\DiskTidy-$v-Setup.exe","/win32icon:$icon","/resource:$out\DiskTidy.exe,launcher","/resource:$out\Updates\DiskTidy.dtu,app","$build\Version.cs",'UserPaths.cs','SystemEntry.cs','Setup.cs')
    $patch=Get-Item -LiteralPath "$dist\DiskTidy-$v.dtu"
    $identity=[ordered]@{product='DiskTidy.Windows.x64';version=$v;asset=$patch.Name;bytes=$patch.Length;sha256=(Get-FileHash -LiteralPath $patch.FullName).Hash.ToLowerInvariant()}
    if ($SourceCommit -or $SourceSha256) {
        if($SourceCommit -cnotmatch '^[0-9a-f]{40}$' -or $SourceSha256 -cnotmatch '^[0-9a-f]{64}$'){throw '提交或源码哈希格式不正确。'}
        $identity.commit=$SourceCommit
        $identity.sourceSha256=$SourceSha256
    }
    $payload=$identity | ConvertTo-Json -Compress
    $signature=$rsa.SignData([Text.Encoding]::UTF8.GetBytes($payload),[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $envelope=[ordered]@{payload=$payload;signature=[Convert]::ToBase64String($signature)} | ConvertTo-Json -Compress
    [IO.File]::WriteAllText("$dist\latest.json",$envelope,[Text.UTF8Encoding]::new($false))
    Get-ChildItem -LiteralPath $dist -File | Where-Object Extension -In '.exe','.dtu','.zip','.json' | Get-FileHash -Algorithm SHA256 |
        ForEach-Object { $_.Hash+'  '+[IO.Path]::GetFileName($_.Path) } | Set-Content -LiteralPath "$dist\SHA256SUMS.txt" -Encoding ascii
}
$rsa.Dispose()
if($Deliver){
    $p=Start-Process -FilePath "$dist\DiskTidy-$v-Setup.exe" -ArgumentList '--silent' -WindowStyle Hidden -PassThru -Wait
    if($p.ExitCode -ne 0){throw '安装未完成，请检查 F 盘 setup.log。'}
    Invoke-Health "$env:LOCALAPPDATA\Programs\DiskTidy"
}
Write-Output "OK v$v  $out"
