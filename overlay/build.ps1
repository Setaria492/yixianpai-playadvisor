param(
    [string]$Manager="E:\下载\YxModManager",
    [string]$Game="D:\Steam\steamapps\common\YiXianPai",
    [string]$Dotnet="$HOME\Documents\deepseek-harness\default-workspace\tools\dotnet8\dotnet.exe",
    [string]$CscHost="C:\Program Files\dotnet\dotnet.exe",
    [string]$FxVersion="8.0.16",
    [string]$Unity="D:\Steam\steamapps\common\Esports Godfather\Esport Godfather_Data\Managed",
    [string]$Zig="$PSScriptRoot\..\overlay-compiler\ziglang\zig.exe",
    [string]$Python="python",
    [string]$ExistingDrawer="",
    [string]$Sdk="",
    [string]$WebViewSdk="",
    [string]$LicenseDir=""
)
$ErrorActionPreference="Stop"
$root=Split-Path $PSScriptRoot -Parent          # sdk_probe
$overlay=$PSScriptRoot
if(-not $Sdk){$Sdk=Join-Path $root "yixianpai-mod-sdk-main"}
if(-not $WebViewSdk){$WebViewSdk=Join-Path $root "webview-sdk"}
if(-not $LicenseDir){
    $licenseCandidate=Join-Path $root "ui-demo"
    if(-not (Test-Path -LiteralPath $licenseCandidate)){$licenseCandidate=Join-Path $root "licenses"}
    $LicenseDir=$licenseCandidate
}
$sdk=$Sdk
$refs=Join-Path $sdk "refs"
$rt=Join-Path $Manager "resources\runtime"
$net=Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319"
$manifest=Get-Content -LiteralPath (Join-Path $overlay "manifest.json") -Raw -Encoding UTF8 | ConvertFrom-Json
$modId=[string]$manifest.id
$modVersion=[string]$manifest.version
$stage=Join-Path $overlay "out\$modId"
$dist=Join-Path $root "dist"
$zip=Join-Path $dist "$modId-$modVersion.zip"
$assets=Join-Path $overlay "assets"
$webview=$WebViewSdk
$env:DOTNET_CLI_HOME=Join-Path $overlay ".cli"
$env:DOTNET_NOLOGO='1'

function Need([string]$p,[string]$what){ if(!(Test-Path -LiteralPath $p)){ throw "缺少 $what : $p" } }

Need $Dotnet "dotnet SDK"
Need (Join-Path $refs "DarkSun.HotUpdate.dll") "游戏逻辑引用"
Need (Join-Path $rt "Yx.ModSdk.dll") "Mod SDK 运行时"
Need (Join-Path $webview "lib\net462\Microsoft.Web.WebView2.Core.dll") "WebView2 SDK"
Need (Join-Path $assets "damage.html") "damage.html"
Need (Join-Path $assets "cards.json") "cards.json (先运行 generate_cards.py)"

$csc=(Get-ChildItem (Join-Path (Split-Path $Dotnet) "sdk\*\Roslyn\bincore\csc.dll") | Select-Object -Last 1).FullName
if(Test-Path -LiteralPath $CscHost){
    $cscPrefix=@("exec","--fx-version",$FxVersion,$csc)
}else{
    $CscHost=$Dotnet
    $cscPrefix=@($csc)
}
function Csc([string[]]$arguments){
    & $CscHost @($cscPrefix + $arguments)
    if($LASTEXITCODE){ throw "csc failed ($LASTEXITCODE)" }
}

if(Test-Path -LiteralPath $stage){ Remove-Item -LiteralPath $stage -Recurse -Force }
foreach($d in @("$stage\plugins","$stage\native","$stage\assets","$stage\licenses","$stage\bundled\native","$stage\bundled\data")){ New-Item -ItemType Directory -Force $d | Out-Null }
New-Item -ItemType Directory -Force $dist | Out-Null

# ---- 1. plugin (game thread): snapshot + drawer lifetime -------------------
$pluginRefs=@(
    "$Unity\netstandard.dll","$net\mscorlib.dll","$net\System.dll","$net\System.Core.dll",
    "$rt\Yx.ModSdk.Core.dll","$rt\Yx.ModSdk.dll","$refs\DarkSun.HotUpdate.dll")
foreach($n in 'UnityEngine.CoreModule','UnityEngine.UI','UnityEngine.UIModule','UnityEngine.TextRenderingModule','Unity.TextMeshPro'){
    if(Test-Path -LiteralPath "$refs\$n.dll"){ $pluginRefs+="$refs\$n.dll" } else { $pluginRefs+="$Unity\$n.dll" }
}
$pluginOpts=$pluginRefs | ForEach-Object { "/reference:$_" }
$pluginOut="$stage\plugins\DamageProbe.dll"
$pluginSrc=@("$overlay\Probe.cs","$overlay\Panel.cs","$overlay\PickRules.cs","$overlay\RuneHistory.cs",
    "$root\Race.cs","$root\Scenario.cs","$root\Prediction.cs","$root\EffectNames.cs")
Csc (@("/nologo","/noconfig","/nostdlib","/langversion:7.3","/target:library","/optimize+","/deterministic","/out:$pluginOut") + $pluginOpts + $pluginSrc)
Write-Output "plugin compiled -> $pluginOut"

$patch=Join-Path $sdk "tools\yx-patch.dll"
if(Test-Path -LiteralPath $patch){
    & $Dotnet $patch check --manifest "$overlay\manifest.json" $pluginOut
    if($LASTEXITCODE){ throw "SDK check failed" }
    Write-Output "SDK check passed"
}

# ---- 2. host exe (WebView2 + worker) ----------------------------------------
$hostRefs=@("$net\mscorlib.dll","$net\System.dll","$net\System.Core.dll","$net\System.Drawing.dll",
    "$net\System.Windows.Forms.dll","$net\System.Web.Extensions.dll",
    "$webview\lib\net462\Microsoft.Web.WebView2.Core.dll",
    "$webview\lib\net462\Microsoft.Web.WebView2.WinForms.dll")
$hostOpts=$hostRefs | ForEach-Object { "/reference:$_" }
$hostOut="$stage\native\DamageWindow.exe"
$hostSrc=@("$overlay\Window.cs","$overlay\Worker.cs","$overlay\EdgeDrawer.cs","$overlay\Hand93.cs","$overlay\Tags90.cs","$overlay\Bet87.cs","$overlay\Forecast85.cs","$overlay\History92.cs",
    "$root\Race.cs","$root\Scenario.cs","$root\Prediction.cs","$root\EffectNames.cs")
Csc (@("/nologo","/noconfig","/nostdlib","/langversion:latest","/platform:x64","/unsafe","/target:winexe","/optimize+","/out:$hostOut") + $hostOpts + $hostSrc)
Write-Output "host compiled -> $hostOut"

# ---- 3. native launcher (zig cc) --------------------------------------------
$drawerOut="$stage\native\DamageDrawer.dll"
if($ExistingDrawer){
    Copy-Item -LiteralPath $ExistingDrawer -Destination $drawerOut
}else{
Need $Zig "zig"
& $Zig cc -target x86_64-windows-gnu -shared -Os -s -o $drawerOut "$overlay\launch.c" -lole32 -lshell32 -ladvapi32 -luser32
if($LASTEXITCODE -or !(Test-Path -LiteralPath $drawerOut)){ throw "DamageDrawer build failed" }
}
foreach($side in "$stage\native\DamageDrawer.pdb","$stage\native\launch.lib"){
    if(Test-Path -LiteralPath $side){ Remove-Item -LiteralPath $side -Force }
}
Write-Output "drawer compiled -> $drawerOut"

# ---- 4. WebView2 runtime + assets ---------------------------
Copy-Item -LiteralPath "$webview\lib\net462\Microsoft.Web.WebView2.Core.dll" "$stage\native\" -Force
Copy-Item -LiteralPath "$webview\lib\net462\Microsoft.Web.WebView2.WinForms.dll" "$stage\native\" -Force
Copy-Item -LiteralPath "$webview\runtimes\win-x64\native\WebView2Loader.dll" "$stage\native\WebView2Loader.dll" -Force
Copy-Item -LiteralPath "$overlay\manifest.json" "$stage\manifest.json" -Force
Copy-Item -LiteralPath "$assets\damage.html" "$stage\assets\damage.html" -Force
Copy-Item -LiteralPath "$assets\cards.json" "$stage\assets\cards.json" -Force
$bundled=Join-Path $overlay "bundled"
Need (Join-Path $bundled "YxBattleSimBundled.dll") "bundled 求解核"
Need (Join-Path $bundled "playadvisor_battle_config.json") "bundled 战斗配置"
Need (Join-Path $bundled "playadvisor_card_effects.json") "bundled 卡牌效果"
Copy-Item -LiteralPath "$bundled\YxBattleSimBundled.dll" "$stage\bundled\native\YxBattleSimBundled.dll" -Force
Copy-Item -LiteralPath "$bundled\playadvisor_battle_config.json" "$stage\bundled\data\battle_config.json" -Force
Copy-Item -LiteralPath "$bundled\playadvisor_card_effects.json" "$stage\bundled\data\card_effects.json" -Force
$licenseStage=Join-Path $stage "assets\licenses"
New-Item -ItemType Directory -Force $licenseStage | Out-Null
foreach($f in 'WebView2-LICENSE.txt','WebView2-NOTICE.txt','drawpredict-LICENSE.txt'){
    if(Test-Path -LiteralPath "$LicenseDir\$f"){ Copy-Item -LiteralPath "$LicenseDir\$f" "$licenseStage\$f" -Force }
}

# ---- 5. checks + manifest of hashes -----------------------------------------
$required=@("manifest.json","plugins\DamageProbe.dll","native\DamageDrawer.dll","native\DamageWindow.exe",
    "native\Microsoft.Web.WebView2.Core.dll","native\Microsoft.Web.WebView2.WinForms.dll",
    "native\WebView2Loader.dll","bundled\native\YxBattleSimBundled.dll",
    "bundled\data\battle_config.json","bundled\data\card_effects.json",
    "assets\damage.html","assets\cards.json")
foreach($f in $required){ Need (Join-Path $stage $f) "发布文件" }
foreach($file in 'native\YxBattleSim.dll','data\battle_config.json','data\card_effects.json'){
    if(Test-Path -LiteralPath (Join-Path $stage $file)){throw "禁止打包与残局求解冲突的旧路径 $file"}
}
$hashes=[ordered]@{}
Get-ChildItem -LiteralPath $stage -Recurse -File | Sort-Object FullName | ForEach-Object {
    $rel=$_.FullName.Substring($stage.Length+1).Replace('\','/')
    $hashes[$rel]=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
}
$info=[ordered]@{version=$modVersion;built=(Get-Date).ToString('o');files=$hashes}
$info | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath "$stage\build-info.json" -Encoding UTF8

# Match yx-patch pack's archive layout: a single <id>/ top-level folder
# containing manifest, plugins, native and assets. Build-info stays outside
# the archive. Licenses are placed under assets/ so they travel with it.
$packRoot=Join-Path $env:TEMP ("yxpack-"+[Guid]::NewGuid().ToString("N"))
$packMod=Join-Path $packRoot $modId
New-Item -ItemType Directory -Force $packMod | Out-Null
foreach($n in @("manifest.json","plugins","native","assets","bundled")){
    Copy-Item -LiteralPath (Join-Path $stage $n) -Destination $packMod -Recurse
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
if(Test-Path -LiteralPath $zip){ Remove-Item -LiteralPath $zip -Force }
[IO.Compression.ZipFile]::CreateFromDirectory($packRoot,$zip,[IO.Compression.CompressionLevel]::Optimal,$false)
Remove-Item -LiteralPath $packRoot -Recurse -Force
Write-Output "zip -> $zip"
Get-Item -LiteralPath $zip | Select-Object FullName, Length, LastWriteTime
