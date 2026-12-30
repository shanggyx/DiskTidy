#Requires -Version 7.2
# Two manual phases: build from a committed main, then release precisely those files.
[CmdletBinding()]
param([switch]$Publish,[Security.SecureString]$Token)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
Set-Location -LiteralPath $PSScriptRoot
$base='F:\UserData\DiskTidy'
if (!(Test-Path -LiteralPath "$base\Build") -or (Get-PSDrive F).Free -lt 1GB) {
    throw '请检查 F 盘、发布工作区及剩余空间。'
}
$env:TEMP=$env:TMP="$base\Build"
$env:GIT_TERMINAL_PROMPT='0'
$env:GCM_INTERACTIVE='never'
$env:GCM_GUI_PROMPT='false'
$repo='shanggyx/DiskTidy'
$origin="https://github.com/$repo.git"
$api="https://api.github.com/repos/$repo"
$release=Get-Content -LiteralPath "$PSScriptRoot\Release.json" -Raw | ConvertFrom-Json
$v=$release.version
$previous=$release.previous
if($v -notmatch '^0\.\d+\.\d+$' -or $previous -notmatch '^0\.\d+\.\d+$' -or
    ([version]$v).ToString(3) -cne $v -or [version]$v -le [version]$previous -or !$release.changes.Count){
    throw 'Release.json 版本或更新说明不完整。'
}
$tag="v$v"
$dist="$base\Releases\$v"
$receipt="$base\Build\prepared-$v.json"
$published="$base\Build\published-$v.json"
$source="DiskTidy-$v-source.zip"
$assets=@("DiskTidy-$v-Setup.exe","DiskTidy-$v.dtu","DiskTidy-$v-full.zip",$source,'latest.json')
$all=@($assets + 'SHA256SUMS.txt')
$tracked='.gitattributes .gitignore AGENTS.md AI.cs Advice.cs Agents.cs AiChecks.cs Build.ps1 Checks.cs Core.cs Filters.cs FolderPicker.cs GUIDE.md Loader.cs Main.xaml Models.cs OperationUI.cs Preferences.cs Publish.ps1 README.md RELEASING.md Recycling.cs Release.json Remote.cs Removal.cs Reports.cs ReviewUI.cs RunTests.ps1 Schedule.cs Setup.cs Shell.cs Space.cs SpaceUI.cs Storage.cs SystemEntry.cs UI.cs UiTests.cs UserPaths.cs Verify-GitHub.ps1 Verify.ps1' -split ' '

function Invoke-RepoGit {
    & git -c credential.interactive=never -c core.autocrlf=false @args
    if ($LASTEXITCODE -ne 0) {throw "Git 操作未完成 $($args[0])"}
}
function Assert-CleanSource {
    if ((Invoke-RepoGit branch --show-current) -cne 'main' -or (Invoke-RepoGit status --porcelain) -or
        (Invoke-RepoGit rev-parse HEAD) -cne $commit) {throw '请先在 main 提交全部变更，再重新准备发布。'}
    if ((Invoke-RepoGit remote get-url origin) -cne $origin -or (Invoke-RepoGit remote get-url --push origin) -cne $origin){
        throw 'origin 必须指向指定的 GitHub 仓库。'
    }
    $paths=@(Invoke-RepoGit ls-tree -r --name-only HEAD)
    if (Compare-Object $tracked $paths -CaseSensitive) {throw '源码清单发生变化，请先审查 Publish.ps1 中的公开文件列表。'}
    foreach($path in $paths){
        $item=Get-Item -LiteralPath $path -Force
        if(($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $item.Length -gt 2MB){throw "源码路径异常 $path"}
        $s=[IO.File]::ReadAllText($item.FullName)
        if($s -match '(?:sk-(?:proj-)?[a-zA-Z0-9_-]{32,}|AIza[a-zA-Z0-9_-]{28,}|AQ\.[a-zA-Z0-9_-]{30,})|BEGIN (?:RSA |EC |OPENSSH )?PRIVATE KEY|<RSAKeyValue>\s*<Modulus>[^<]+</Modulus>\s*<Exponent>[^<]+</Exponent>\s*<P>|gh[pousr]_[a-zA-Z0-9]{20,}|github_pat_[a-zA-Z0-9_]{30,}|[a-z]:[\\/]Users[\\/](?!Demo[\\/])|https://[^\s/]+:[^\s/]+@'){
            throw "请检查源码中的个人路径或凭据 $path"
        }
    }
    $log=[IO.File]::ReadAllText((Join-Path $PWD 'Shell.cs'))
    $top=[regex]::Match($log,'AddRelease\("([0-9.]+)"').Groups[1].Value
    if ($top -cne $v) {throw '应用更新日志的首个版本与 Release.json 不一致。'}
}
function Assert-ZipContents([string]$zipPath,[string[]]$names,[string]$root,[string]$prefix){
    $zip=[IO.Compression.ZipFile]::OpenRead($zipPath)
    try {
        $files=@($zip.Entries | Where-Object Name)
        $expected=@($names | ForEach-Object {$prefix+$_})
        if ($files.Count -ne $expected.Count -or (Compare-Object $expected $files.FullName -CaseSensitive)) {
            throw "压缩包文件清单不一致 $zipPath"
        }
        foreach($entry in $files){
            $path=Join-Path $root ($entry.FullName.Substring($prefix.Length))
            $stream=$entry.Open()
            try{$hash=(Get-FileHash -InputStream $stream -Algorithm SHA256).Hash}finally{$stream.Dispose()}
            if($hash -cne (Get-FileHash -LiteralPath $path).Hash){throw "压缩包内容不匹配 $path"}
        }
    } finally {$zip.Dispose()}
}
function Test-Distribution {
    $items=@(Get-ChildItem -LiteralPath $dist -Force)
    if($items.Count -ne $all.Count -or (Compare-Object $all $items.Name -CaseSensitive)){throw '发布目录附件不匹配。'}
    Assert-ZipContents "$dist\$source" $tracked $PSScriptRoot "DiskTidy-$v/"
    Assert-ZipContents "$dist\DiskTidy-$v-full.zip" @('DiskTidy.exe','Updates/DiskTidy.dtu') "$base\Build\release-$v" ''
    $hashes=[ordered]@{}
    foreach($name in $all){
        $file=Get-Item -LiteralPath "$dist\$name"
        if($file.PSIsContainer -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw "发布文件无效 $name"}
        $hashes[$name]=(Get-FileHash -LiteralPath $file.FullName).Hash
    }
    $lines=@(Get-Content -LiteralPath "$dist\SHA256SUMS.txt")
    if($lines.Count -ne $assets.Count){throw '校验值数量错误。'}
    foreach($name in $assets){if($lines -cnotcontains ($hashes[$name]+'  '+$name)){throw "校验和不匹配 $name"}}
    $envelope=Get-Content -LiteralPath "$dist\latest.json" -Raw | ConvertFrom-Json
    $rsa=[Security.Cryptography.RSA]::Create()
    try{
        $rsa.FromXmlString([IO.File]::ReadAllText("$base\Build\public.xml"))
        if(!$rsa.VerifyData([Text.Encoding]::UTF8.GetBytes($envelope.payload),[Convert]::FromBase64String($envelope.signature),
            [Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1)){throw '清单签名无效。'}
    }finally{$rsa.Dispose()}
    $info=$envelope.payload | ConvertFrom-Json
    if($info.commit -cne $commit -or $info.sourceSha256 -cne $hashes[$source].ToLowerInvariant()){
        throw '签名清单的提交号或源码包校验值不匹配。'
    }
    $module=Get-Item -LiteralPath "$dist\DiskTidy-$v.dtu"
    if($info.product -cne 'DiskTidy.Windows.x64' -or $info.version -cne $v -or $info.asset -cne $module.Name -or
       $info.bytes -ne $module.Length -or $info.sha256 -ne $hashes[$module.Name] -or
       $info.sha256 -ne (Get-FileHash -LiteralPath "$base\Build\release-$v\Updates\DiskTidy.dtu").Hash){throw '清单与增量包不对应。'}
    return $hashes
}

$commit=Invoke-RepoGit rev-parse HEAD
Assert-CleanSource
if(!$Publish){
    if((Test-Path -LiteralPath $published) -or (Invoke-RepoGit tag --list $tag)){throw '当前版本已有发布记录，请使用新的版本号。'}
    if(!(Test-Path -LiteralPath "$base\Releases\$previous\DiskTidy-$previous.dtu")){throw '请准备上一版的签名增量组件用于升级测试。'}
    [IO.Directory]::CreateDirectory($dist) | Out-Null
    Invoke-RepoGit archive --format=zip "--prefix=DiskTidy-$v/" "--output=$dist\$source" $commit
    $sourceDigest=(Get-FileHash -LiteralPath "$dist\$source").Hash.ToLowerInvariant()
    & "$PSScriptRoot\Build.ps1" -Version $v -SourceCommit $commit -SourceSha256 $sourceDigest
    & "$PSScriptRoot\RunTests.ps1" -Version $v
    & "$PSScriptRoot\Verify.ps1" -Previous $previous -Current $v
    Assert-CleanSource
    $assets | ForEach-Object {(Get-FileHash -LiteralPath "$dist\$_").Hash+'  '+$_} |
        Set-Content -LiteralPath "$dist\SHA256SUMS.txt" -Encoding ascii
    $hashes=Test-Distribution
    [ordered]@{commit=$commit;version=$v;hashes=$hashes} | ConvertTo-Json -Depth 4 |
        Set-Content -LiteralPath $receipt -Encoding utf8NoBOM
    Write-Output "已准备 $tag  $commit  $dist"
    Get-Content -LiteralPath "$dist\SHA256SUMS.txt"
    return
}
$prepared=Get-Content -LiteralPath $receipt -Raw | ConvertFrom-Json -AsHashtable
if($prepared.commit -cne $commit -or $prepared.version -cne $v){throw '请重新运行 Publish.ps1 准备当前提交。'}
$hashes=Test-Distribution
foreach($n in $all){if($hashes[$n] -cne $prepared.hashes[$n]){throw "附件在审核后发生变化 $n"}}

# All uploads use fixed GitHub hosts, no automatic redirects or interactive prompts.
if(!$Token -and $env:GH_TOKEN){$Token=ConvertTo-SecureString $env:GH_TOKEN -AsPlainText -Force}
if(!$Token){throw '请提供本次发布的 GitHub 令牌或 GH_TOKEN 环境变量。'}
$auth=@{Authentication='Bearer';Token=$Token;Headers=@{'Accept'='application/vnd.github+json'};
        UserAgent='DiskTidy-Publish';MaximumRedirection=0;TimeoutSec=60}
function Invoke-GitHub([string]$suffix,[string]$method='Get',[object]$data=$null){
    $url=$api+$suffix
    if($null -ne $data){
        $body=$data | ConvertTo-Json -Depth 6 -Compress
        return Invoke-RestMethod -Uri $url -Method $method -Body $body -ContentType 'application/json; charset=utf-8' @auth
    }
    return Invoke-RestMethod -Uri $url -Method $method @auth
}
function Assert-RemoteSource {
    $heads=@(Invoke-RepoGit ls-remote origin refs/heads/main "refs/tags/$tag")
    $expected=@(($commit+[char]9+'refs/heads/main'),($commit+[char]9+"refs/tags/$tag"))
    if($heads.Count -ne 2 -or (Compare-Object $expected $heads -CaseSensitive)){throw '远端 main 与版本标签没有指向同一个源代码提交。'}
}
$identity=Invoke-RestMethod -Uri 'https://api.github.com/user' @auth
if($identity.login -cne 'shanggyx'){throw 'GitHub 发布账号不匹配。'}
$latest=Invoke-GitHub '/releases/latest'
if($latest.tag_name -notin @("v$previous",$tag)){throw '最新发布版本已经变化，请复核。'}
Invoke-RepoGit fetch --no-tags origin main
Invoke-RepoGit merge-base --is-ancestor origin/main HEAD
$oldTag=Invoke-RepoGit ls-remote origin "refs/tags/$tag"
if($oldTag -and ($oldTag -split '\s+')[0] -cne $commit){throw '同名远端标签已指向其他提交。'}
$localTag=Invoke-RepoGit tag --list $tag
if($localTag -and (Invoke-RepoGit rev-parse "refs/tags/$tag") -cne $commit){throw '同名本地标签已指向其他提交。'}
Assert-CleanSource
# Push only the reviewed main history and this tag. Do not push legacy local branches.
Invoke-RepoGit push --atomic --no-follow-tags origin "$($commit):refs/heads/main" "$($commit):refs/tags/$tag"
Assert-RemoteSource
if(!$localTag){Invoke-RepoGit -c tag.gpgsign=false tag $tag $commit}
$entries=Invoke-GitHub '/releases?per_page=40'
$entry=$entries | Where-Object tag_name -CEQ $tag | Select-Object -First 1
$title="拾空 DiskTidy $tag  ·  $($release.title)"
$notes=@(
    "## $($release.title)"
    ''
    foreach($line in $release.changes){"- $line"}
    ''
    '## 下载与安装'
    ''
    "- 首次安装请选择 **DiskTidy-$v-Setup.exe**。需要 Windows x64、.NET Framework 4.8 系列和有空间的 F 盘。"
    "- 升级请在「更新日志」或「设置 → 关于与更新」检查更新，确认后自动下载签名组件 **DiskTidy-$v.dtu**。保留用户配置、报告与操作记录。"
    "- 完整程序压缩包为 DiskTidy-$v-full.zip，独立源码包为 DiskTidy-$v-source.zip。校验值见 SHA256SUMS.txt。"
    "- [本版源码](https://github.com/$repo/tree/$tag) · [对应提交](https://github.com/$repo/commit/$commit) · [使用说明](https://github.com/$repo/blob/$tag/GUIDE.md)"
) -join [char]10
if(!$entry){
    $entry=Invoke-GitHub '/releases' Post @{tag_name=$tag;target_commitish=$commit;name=$title;body=$notes;draft=$true;prerelease=$false}
}
$id=[long]$entry.id
if($entry.prerelease -or $entry.tag_name -cne $tag -or $entry.target_commitish -cne $commit){throw '已有发布记录与准备的提交不匹配。'}
$uploadEndpoint=$entry.upload_url.Split('{')[0]
if($uploadEndpoint -cne "https://uploads.github.com/repos/$repo/releases/$id/assets"){
    throw 'GitHub 没有返回本仓库的发布附件上传地址。'
}
foreach($name in $all){
    $file=Get-Item -LiteralPath "$dist\$name"
    $asset=$entry.assets | Where-Object name -CEQ $name | Select-Object -First 1
    if(!$asset){
        if(!$entry.draft){throw '正式版缺少附件，禁止修改已发布版本。'}
        $url=$uploadEndpoint+'?name='+[uri]::EscapeDataString($name)
        $mime=switch($file.Extension){'.json'{'application/json'} '.zip'{'application/zip'} '.txt'{'text/plain'} default{'application/octet-stream'}}
        $asset=Invoke-RestMethod -Uri $url -Method Post -ContentType $mime -InFile $file.FullName @auth
    }
    $sha='sha256:'+$hashes[$name].ToLowerInvariant()
    if($asset.state -ne 'uploaded' -or $asset.size -ne $file.Length -or $asset.digest -cne $sha){throw "远端附件校验失败 $name"}
    Write-Output "$name  $($asset.size)  $sha"
}
$check=Invoke-GitHub "/releases/$id"
if($check.assets.Count -ne $all.Count -or (Compare-Object $all $check.assets.name -CaseSensitive)){throw '远端附件清单不一致。'}
foreach($asset in $check.assets){
    if($asset.state -ne 'uploaded' -or $asset.digest -ne ('sha256:'+$hashes[$asset.name])){throw "远端摘要异常 $($asset.name)"}
}
Assert-RemoteSource
if($check.draft){
    $check=Invoke-GitHub "/releases/$id" Patch @{name=$title;body=$notes;draft=$false;prerelease=$false;make_latest='true'}
}
if($check.draft -or $check.prerelease -or $check.tag_name -cne $tag){throw '正式发布未完成。'}
Copy-Item -LiteralPath $receipt -Destination $published -Force
Write-Output "已发布 $($check.html_url)"
for($n=0;$n -lt 5;$n++){
    $latest=Invoke-GitHub '/releases/latest'
    if($latest.id -eq $id){break}
    Start-Sleep -Seconds 2
}
if($latest.id -ne $id){throw 'GitHub 最新版尚未刷新，请重试发布验证。'}
& "$PSScriptRoot\Verify-GitHub.ps1" -Previous $previous -Current $v
Assert-RemoteSource
Write-Output "PASS $tag  $commit  已核对公开源码、六个附件、应用内更新和重启。"
