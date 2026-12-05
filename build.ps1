param(
    [switch]$Test
)

$ErrorActionPreference = 'Stop'

dotnet build Argos.sln -c Release -nologo -v q
if ($LASTEXITCODE -ne 0) {
    Write-Host 'BUILD FAILED'
    exit $LASTEXITCODE
}

if ($Test) {
    # Proyecto a proyecto, en serie: en paralelo, los casos temporizados (escaneo, motor, debounce)
    # compiten por CPU y ficheros en unidad de red y se vuelven inestables.
    $projects = @(
        'tests/Argos.Core.Tests',
        'tests/Argos.Transcriber.Tests',
        'tests/Argos.Engine.Tests',
        'tests/Argos.App.Tests',
        'tests/Argos.App.VisualTests'
    )
    foreach ($project in $projects) {
        dotnet test $project -c Release -nologo
        if ($LASTEXITCODE -ne 0) {
            Write-Host 'BUILD FAILED'
            exit $LASTEXITCODE
        }
    }
}

Write-Host 'BUILD OK'
exit 0
