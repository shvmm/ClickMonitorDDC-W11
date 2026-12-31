$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$distDir = Join-Path $root 'dist'
if (!(Test-Path $distDir)) { New-Item -ItemType Directory -Path $distDir | Out-Null }

$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path $csc)) {
    throw "Built-in C# compiler not found at $csc"
}

$wpfDir = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF'
$outExe = Join-Path $distDir 'ClickMonitorDDC-W11.exe'
$bakExe = Join-Path $distDir 'ClickMonitorDDC-W11.prev.exe'
$manifest = Join-Path $root 'app.manifest'

# Clean up any leftover backups from previous hot-rebuilds
Get-ChildItem -Path $distDir -Filter 'ClickMonitorDDC-W11.prev*.exe' -ErrorAction SilentlyContinue | ForEach-Object {
    Remove-Item $_.FullName -Force -ErrorAction SilentlyContinue
}

# If the user currently has ClickMonitorDDC-W11.exe running in the tray, rename it safely
# so the running process stays undisturbed while we write the new executable.
$renamedRunning = $false
if (Test-Path $outExe) {
    try {
        $fs = [System.IO.File]::Open($outExe, 'Open', 'ReadWrite', 'None')
        $fs.Close()
    } catch {
        $bakTarget = Join-Path $distDir ("ClickMonitorDDC-W11.prev.{0}.exe" -f [DateTime]::Now.ToString("HHmmss"))
        Move-Item -Path $outExe -Destination $bakTarget -Force
        $renamedRunning = $true
        Write-Host "Running instance detected; moved locked binary to $(Split-Path -Leaf $bakTarget) so the fresh build can proceed."
    }
}

$sources = Get-ChildItem -Path (Join-Path $root 'src') -Filter '*.cs' -Recurse | ForEach-Object { $_.FullName }

$argsList = @(
    '/nologo',
    '/target:winexe',
    '/platform:x64',
    '/optimize+',
    "/out:$outExe",
    "/win32manifest:$manifest",
    '/r:System.dll',
    '/r:System.Core.dll',
    '/r:System.Drawing.dll',
    '/r:System.Windows.Forms.dll',
    '/r:System.Management.dll',
    '/r:System.Runtime.Serialization.dll',
    '/r:System.Xaml.dll',
    "/r:$wpfDir\WindowsBase.dll",
    "/r:$wpfDir\PresentationCore.dll",
    "/r:$wpfDir\PresentationFramework.dll"
) + $sources

Write-Host "Compiling $($sources.Count) source files into $outExe ..."
& $csc @argsList
if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE"
}

$info = Get-Item $outExe
Write-Host ("Build succeeded: {0} ({1:N1} KB)" -f $info.FullName, ($info.Length / 1024.0))
