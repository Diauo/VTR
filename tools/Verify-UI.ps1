# Run on Windows with .NET 10 SDK. All images come from the actual WinForms renderer.
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
Push-Location $repo
try {
    $output = Join-Path $repo 'docs/ui-rebuild-renders'
    New-Item -ItemType Directory -Force $output | Out-Null
    dotnet build src/VTR -c Release -r win-x64
    if ($LASTEXITCODE -ne 0) { throw 'Release build failed' }
    $cases = @(
        @('1120x760', '1.0'), @('1400x950', '1.25'),
        @('1680x1140', '1.5'), @('960x700', '1.0')
    )
    foreach ($case in $cases) {
        $path = Join-Path $output ("demo-{0}-{1}.png" -f $case[0], $case[1])
        dotnet run --project src/VTR -c Release --no-build -- --render $path $case[0] $case[1] demo
        if ($LASTEXITCODE -ne 0 -or !(Test-Path $path)) { throw "Render failed: $path" }
    }
    foreach ($fixture in @('demo-vr', 'demo-long', 'demo-many', 'demo-drawer', 'dialog', 'input', 'channels', 'connect', 'playlist')) {
        $path = Join-Path $output "$fixture-150.png"
        dotnet run --project src/VTR -c Release --no-build -- --render $path 1680x1140 1.5 $fixture
        if ($LASTEXITCODE -ne 0 -or !(Test-Path $path)) { throw "Render failed: $fixture" }
    }
    dotnet run --project tools/ClientStateCheck
    if ($LASTEXITCODE -ne 0) { throw 'Client state checks failed' }
    dotnet run --project tools/UiLayoutCheck
    if ($LASTEXITCODE -ne 0) { throw 'Geometry checks failed' }
} finally { Pop-Location }
