# Run on Windows to check the published executable and native GDI demo renderer.
param(
    [string]$PublishDir = (Join-Path (Split-Path $PSScriptRoot -Parent) 'dist/batch8a-win-x64'),
    [switch]$SkipPublish
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
if (-not $IsWindows -and $PSVersionTable.PSEdition -eq 'Core') { throw 'Native verification requires Windows.' }
if (-not $SkipPublish) {
    dotnet publish (Join-Path $repo 'src/VTR/VTR.csproj') -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o $PublishDir
    if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
}
$exe = Join-Path $PublishDir 'VTR.exe'
$output = Join-Path $PublishDir 'verification'
New-Item -ItemType Directory -Force $output | Out-Null
$log = Join-Path $env:TEMP 'vtr-client.log'
$logOffset = if (Test-Path $log) { (Get-Item $log).Length } else { 0 }
$process = Start-Process $exe -PassThru -RedirectStandardOutput (Join-Path $output 'startup.stdout.txt') -RedirectStandardError (Join-Path $output 'startup.stderr.txt')
try {
    for ($i = 0; $i -lt 40; $i++) {
        Start-Sleep -Milliseconds 250
        $process.Refresh()
        if ($process.HasExited) { throw "VTR exited during startup: $($process.ExitCode)" }
    }
    if (-not $process.Responding -or $process.MainWindowHandle -eq 0) { throw 'No responsive VTR window.' }
    $privateWs = (Get-CimInstance Win32_PerfFormattedData_PerfProc_Process -Filter "IDProcess=$($process.Id)").WorkingSetPrivate
    if ($null -eq $privateWs) { throw 'Could not measure private working set.' }
    if ($privateWs -gt 120MB) { throw "Idle private working set exceeds 120 MB: $privateWs bytes" }
    if (Test-Path $log) {
        $stream = [IO.File]::Open($log, 'Open', 'Read', 'ReadWrite')
        try {
            $null = $stream.Seek($logOffset, 'Begin')
            $reader = [IO.StreamReader]::new($stream)
            $newLog = $reader.ReadToEnd()
            if ($newLog -match 'CRASH|关闭失败') { throw "Startup exception: $newLog" }
        } finally { $stream.Dispose() }
    }
    if ((Get-Item (Join-Path $output 'startup.stderr.txt')).Length -gt 0) { throw 'Startup wrote to stderr.' }
    "STARTUP_OK responsive=True privateWorkingSetMB=$([Math]::Round($privateWs / 1MB, 1))" | Tee-Object (Join-Path $output 'startup-result.txt')
} finally {
    if (-not $process.HasExited) {
        $null = $process.CloseMainWindow()
        if (-not $process.WaitForExit(15000)) { $process.Kill() }
    }
}
foreach ($screen in @('login', 'lobby', 'broadcast', 'vr', 'admin', 'roles', 'roles-delete', 'settings', 'confirm', 'upload', 'error', 'disconnect')) {
    $png = Join-Path $output "$screen.png"
    $render = Start-Process $exe -ArgumentList @('--render', "`"$png`"", '1120x760', '1', 'demo', '--screen', $screen) -PassThru -Wait
    if ($render.ExitCode -ne 0 -or -not (Test-Path $png)) { throw "Demo render failed: $screen" }
}
'NATIVE_DEMO_OK screens=12'
