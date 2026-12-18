param([switch]$Test,[switch]$CheckDesktop,[switch]$WindowsOnly)
$ErrorActionPreference = "Stop"
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$csc = Join-Path $framework 'csc.exe'
$references = @('System.dll','System.Core.dll','System.Management.dll','Microsoft.CSharp.dll','System.Xml.dll','System.Drawing.dll','System.Windows.Forms.dll','System.Web.Extensions.dll',
                "$framework\WPF\UIAutomationClient.dll","$framework\WPF\UIAutomationTypes.dll","$framework\WPF\WindowsBase.dll")
$items = @('QuotaReader.cs','PetWindow.cs','MeterArt.cs','Layer.cs','PetMeter.cs','CodexStart.cs','Accounts.cs','AccountQuotas.cs',
           'DesktopLifecycle.cs','ThreadRoute.cs','SharedLogins.cs','Switching.cs','SingleDesktop.cs','DesktopWork.cs')
$target = 'winexe'
$main = 'App'
$name = 'CodexPetMeter.exe'
if ($Test -or $CheckDesktop -or $WindowsOnly) {
    $items += 'Checks.cs','DialogChecks.cs','LifecycleChecks.cs','RouteChecks.cs','LoginChecks.cs','SingleDesktopChecks.cs','WorkChecks.cs'
    $target = 'exe'
    $main = 'Checks'
    $name = 'Checks.exe'
}
Push-Location -LiteralPath $PSScriptRoot
try {
    $flags = $references | ForEach-Object { "/r:$_" }
    $extra = @()
    if (!$Test) { $extra += '/win32icon:PetMeter.ico' }
    & $csc /nologo /platform:x64 /optimize+ /codepage:65001 /warnaserror+ "/target:$target" "/main:$main" "/out:$name" @flags @extra @items
    if ($LASTEXITCODE -ne 0) { throw 'Compilation failed' }
    if ($WindowsOnly) {
        & .\Checks.exe --windows-only
        if ($LASTEXITCODE -ne 0) { throw 'Window check failed' }
    }
    if ($CheckDesktop) {
        & .\Checks.exe --check-desktop
        if ($LASTEXITCODE -ne 0) { throw 'Desktop check failed' }
    }
    if ($Test) {
        & .\Checks.exe
        if ($LASTEXITCODE -ne 0) { throw 'Tests failed' }
    }
}
finally { Pop-Location }
