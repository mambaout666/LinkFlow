param([switch]$TestUI, [switch]$TestCore, [switch]$Smoke)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$framework = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$compiler = "$framework\csc.exe"
foreach($dir in @('app','work')){if(-not (Test-Path -LiteralPath $dir)){New-Item -ItemType Directory -Path $dir | Out-Null}}
$common = @('/nologo','/utf8output','/optimize+','/platform:x64','/codepage:65001','/r:System.Web.Extensions.dll','/r:System.Web.dll','/r:System.Security.dll')
$core = @('src\Internet.cs','src\Pages.cs','src\Engine.cs')
if ($TestCore) {
    & $compiler @common '/out:work\EngineTests.exe' @core 'tests\EngineTests.cs'
} else {
    $desktop = @("/r:$framework\WPF\PresentationCore.dll","/r:$framework\WPF\WindowsBase.dll","/r:$framework\WPF\PresentationFramework.dll",'/r:System.Xaml.dll','/resource:src\Main.xaml,Main.xaml','/resource:src\Pick.xaml,Pick.xaml','/resource:src\Theme.xaml,Theme.xaml','src\Desktop.cs','src\Main.cs')
    if (Test-Path -LiteralPath 'src\LinkFlow.ico') {$desktop+='/win32icon:src\LinkFlow.ico'}
    if($Smoke){
        & $compiler @common '/define:TESTUI' '/out:work\Smoke.exe' "/r:$framework\WPF\UIAutomationProvider.dll" "/r:$framework\WPF\UIAutomationTypes.dll" @desktop @core 'tests\Smoke.cs'
    } elseif($TestUI){
        & $compiler @common '/define:TESTUI' '/out:work\Preview.exe' @desktop @core 'tests\Preview.cs'
    } else {
        & $compiler @common '/target:winexe' '/out:app\LinkFlow.exe' @desktop @core
    }
}
if($LASTEXITCODE -ne 0){throw "Compilation failed ($LASTEXITCODE)"}
