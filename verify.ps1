$ErrorActionPreference = 'Stop'

Push-Location -LiteralPath $PSScriptRoot
try {
    $sdkVersion = (Get-Content -LiteralPath 'global.json' -Raw | ConvertFrom-Json).sdk.version
    $dotnet = 'dotnet'
    if ($env:LOCALAPPDATA) {
        $localDotnet = Join-Path $env:LOCALAPPDATA "MAV/dotnet/$sdkVersion/dotnet.exe"
        if (Test-Path -LiteralPath $localDotnet -PathType Leaf) {
            $dotnet = $localDotnet
        }
    }

    $selectedSdk = & $dotnet --version
    if ($LASTEXITCODE -ne 0 -or $selectedSdk -ne $sdkVersion) {
        throw "The .NET SDK version required by global.json is $sdkVersion."
    }
    Write-Host ".NET SDK $selectedSdk"

    & $dotnet restore MML.slnx --locked-mode
    if ($LASTEXITCODE -ne 0) { throw 'NuGet restore failed.' }

    & $dotnet build MML.slnx --configuration Release --no-restore
    if ($LASTEXITCODE -ne 0) { throw 'Release build failed.' }

    & $dotnet test MML.slnx --configuration Release --no-build --no-restore
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed.' }

    $result = & $dotnet run --project src/MML.CLI --configuration Release --no-build -- environment --format json
    if ($LASTEXITCODE -ne 0) { throw 'Environment probe failed.' }

    $probe = $result | ConvertFrom-Json
    if ($null -eq $probe.code -or $probe.code -ne 0 -or $probe.details.processArchitecture -ne 'X64') {
        throw 'Unexpected environment response.'
    }
    $result
}
finally {
    Pop-Location
}
