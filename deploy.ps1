param(
    [string]$Target = (Join-Path $env:LOCALAPPDATA 'Programs\Argos'),
    # Espera máxima, en segundos, a que se cierren las instancias abiertas.
    [int]$CloseTimeoutSeconds = 5
)

$ErrorActionPreference = 'Stop'
# robocopy devuelve 8 o más cuando hubo fallos de copia.
$RobocopyFailureCode = 8

try {
    $repo = $PSScriptRoot

    # Cerrar las instancias de Argos, argos-engine y exiftool que corran desde el destino.
    $fromTarget = {
        Get-Process -Name Argos, argos-engine, argos-transcriber, exiftool -ErrorAction SilentlyContinue |
            Where-Object { $_.Path -like "$Target\*" }
    }
    $openProcesses = & $fromTarget
    if ($openProcesses) {
        $openProcesses | Stop-Process -Force
        $deadline = (Get-Date).AddSeconds($CloseTimeoutSeconds)
        while ((& $fromTarget) -and (Get-Date) -lt $deadline) {
            Start-Sleep -Milliseconds 200
        }
    }

    dotnet publish "$repo\src\Argos.App" -c Release -r win-x64 --self-contained false -o $Target
    if ($LASTEXITCODE -ne 0) {
        throw 'falló la publicación de Argos.App'
    }

    dotnet publish "$repo\src\Argos.Engine" -c Release -r win-x64 --self-contained false -o $Target
    if ($LASTEXITCODE -ne 0) {
        throw 'falló la publicación de Argos.Engine'
    }

    dotnet publish "$repo\src\Argos.Transcriber" -c Release -r win-x64 --self-contained false -o $Target
    if ($LASTEXITCODE -ne 0) {
        throw 'falló la publicación de Argos.Transcriber'
    }

    # Copiar models\ si existe, sin el subdirectorio dl.
    $models = Join-Path $repo 'models'
    if (Test-Path $models) {
        robocopy $models (Join-Path $Target 'models') /MIR /XD (Join-Path $models 'dl')
        if ($LASTEXITCODE -ge $RobocopyFailureCode) {
            throw "falló la copia de models (robocopy devolvió $LASTEXITCODE)"
        }
    }

    # ExifTool de digiKam, para escribir los metadatos en las fotos.
    $digikam = 'C:\Program Files\digiKam'
    $exiftool = Join-Path $digikam 'exiftool.exe'
    if (Test-Path $exiftool) {
        $exiftoolTarget = Join-Path $Target 'exiftool'
        New-Item -ItemType Directory -Force -Path $exiftoolTarget | Out-Null
        Copy-Item $exiftool (Join-Path $exiftoolTarget 'exiftool.exe') -Force
        $exiftoolFiles = Join-Path $digikam 'exiftool_files'
        if (Test-Path $exiftoolFiles) {
            robocopy $exiftoolFiles (Join-Path $exiftoolTarget 'exiftool_files') /MIR
            if ($LASTEXITCODE -ge $RobocopyFailureCode) {
                throw "falló la copia de exiftool_files (robocopy devolvió $LASTEXITCODE)"
            }
        }
    }

    # Espacio XMP propio de Argos (cámara, película, forzado y código de carrete).
    $argosConfig = Join-Path $repo 'tools\exiftool\argos.config'
    if (Test-Path $argosConfig) {
        $exiftoolTarget = Join-Path $Target 'exiftool'
        New-Item -ItemType Directory -Force -Path $exiftoolTarget | Out-Null
        Copy-Item $argosConfig (Join-Path $exiftoolTarget 'argos.config') -Force
    }

    # Acceso directo «Argos» en el menú Inicio.
    $startMenu = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs'
    $lnk = Join-Path $startMenu 'Argos.lnk'
    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $shell.CreateShortcut($lnk)
    $shortcut.TargetPath = Join-Path $Target 'Argos.exe'
    $shortcut.Save()

    Write-Host "DEPLOY OK $Target"
    exit 0
}
catch {
    Write-Host "DEPLOY FAILED $($_.Exception.Message)"
    exit 1
}
