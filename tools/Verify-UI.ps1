# Native Windows acceptance. Uses the published application and the production GDI renderer.
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
Push-Location $repo
try {
    $output = Join-Path $repo 'docs/batch6-round2-native-renders'
    $publish = Join-Path $repo 'dist/batch6-round2-win-x64'
    New-Item -ItemType Directory -Force $output | Out-Null
    dotnet publish src/VTR/VTR.csproj -c Release -r win-x64 --self-contained true -o $publish
    if ($LASTEXITCODE -ne 0) { throw 'Publish failed' }
    $exe = Join-Path $publish 'VTR.exe'
    $screens = @('login', 'lobby', 'broadcast', 'vr', 'members', 'bgm', 'settings', 'admin')
    foreach ($screen in $screens) {
        $cases = @(@('1120x760', '1.0'))
        if ($screen -in @('login', 'lobby', 'vr')) { $cases += ,@('1680x1140', '1.5') }
        foreach ($case in $cases) {
            $path = Join-Path $output ("{0}-{1}@{2}.png" -f $screen, $case[0], $case[1])
            $process = Start-Process -FilePath $exe -ArgumentList @('--render', "`"$path`"", $case[0], $case[1], '--screen', $screen) -Wait -PassThru
            if ($process.ExitCode -ne 0 -or !(Test-Path $path)) { throw "Render failed: $path" }
        }
    }
    dotnet run --project tools/ClientStateCheck
    if ($LASTEXITCODE -ne 0) { throw 'Client state checks failed' }
    dotnet run --project tools/UiLayoutCheck
    if ($LASTEXITCODE -ne 0) { throw 'Layout checks failed' }
} finally { Pop-Location }
