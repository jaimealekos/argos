param(
    # Carpeta donde se deja el zip y la carpeta de trabajo (ignorada por git).
    [string]$OutDir = (Join-Path $PSScriptRoot 'dist'),
    # Nombre de la carpeta raíz dentro del zip.
    [string]$Name = 'Argos',
    # Documentación que acompaña al paquete: acerca_de.md y capturas\.
    [string]$DocsDir = (Join-Path (Split-Path $PSScriptRoot) 'docs\export'),
    # Carpeta con exiftool.exe y exiftool_files\; vacío: la de digiKam.
    [string]$ExifToolDir = ''
)

# Exporta Argos como aplicación independiente para Windows 11 x64: .NET incluido,
# runtime de Visual C++ junto al exe (lo pide onnxruntime), modelos, ExifTool y acerca_de.md.

$ErrorActionPreference = 'Stop'
$RobocopyFailureCode = 8
$VcRuntimeDlls = 'msvcp140.dll', 'msvcp140_1.dll', 'vcruntime140.dll', 'vcruntime140_1.dll'

# Copia un árbol con robocopy; si falla, el error incluye las líneas de error de robocopy.
function Copy-Tree([string]$Source, [string]$Destination, [string[]]$Extra = @()) {
    $output = robocopy $Source $Destination /MIR /NFL /NDL /NJH /NJS /R:3 /W:2 @Extra
    if ($LASTEXITCODE -ge $RobocopyFailureCode) {
        $detail = ($output | Where-Object { $_ -match 'ERROR' }) -join ' '
        throw "falló la copia de $Source (robocopy $LASTEXITCODE): $detail"
    }
}

try {
    $repo = $PSScriptRoot
    $stage = Join-Path $OutDir $Name
    if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $stage | Out-Null

    foreach ($project in 'Argos.App', 'Argos.Engine', 'Argos.Transcriber') {
        dotnet publish "$repo\src\$project" -c Release -r win-x64 --self-contained true -o $stage -nologo -v q
        if ($LASTEXITCODE -ne 0) { throw "falló la publicación de $project" }
    }

    foreach ($dll in $VcRuntimeDlls) {
        $source = Join-Path $env:WINDIR "System32\$dll"
        if (-not (Test-Path $source)) { throw "falta ${source}: instala el Visual C++ Redistributable x64 en esta máquina" }
        Copy-Item $source $stage -Force
    }

    $models = Join-Path $repo 'models'
    # reference*: imagen y vectores de las pruebas de modelos; no se distribuyen.
    # El modelo grande de Whisper no se distribuye: Argos lo descarga desde Ajustes.
    Copy-Tree $models (Join-Path $stage 'models') '/XD', (Join-Path $models 'dl'), '/XF', 'ggml-large-v3*.bin', '*.part', '*.sha256', 'reference*'

    # ExifTool: el de -ExifToolDir o, si no, el de digiKam.
    $exifSource = @($ExifToolDir, 'C:\Program Files\digiKam') |
        Where-Object { $_ -and (Test-Path (Join-Path $_ 'exiftool.exe')) } | Select-Object -First 1
    if (-not $exifSource) { throw 'no se encuentra exiftool.exe: pásalo con -ExifToolDir (carpeta con exiftool.exe y exiftool_files); hace falta para escribir metadatos' }
    $exifTarget = Join-Path $stage 'exiftool'
    New-Item -ItemType Directory -Force -Path $exifTarget | Out-Null
    Copy-Item (Join-Path $exifSource 'exiftool.exe') $exifTarget -Force
    Copy-Tree (Join-Path $exifSource 'exiftool_files') (Join-Path $exifTarget 'exiftool_files')

    # Espacio XMP propio de Argos para los datos de película de los carretes.
    Copy-Item (Join-Path $repo 'tools\exiftool\argos.config') (Join-Path $exifTarget 'argos.config') -Force

    if (Test-Path $DocsDir) {
        Copy-Item "$DocsDir\*" $stage -Recurse -Force
    }

    # Sin símbolos de depuración: no hacen falta para usar la aplicación.
    Get-ChildItem $stage -Filter *.pdb -Recurse | Remove-Item -Force
    Get-ChildItem $stage -Filter 'DirectML.Debug.dll' | Remove-Item -Force

    $zip = Join-Path $OutDir "$Name-win11-x64.zip"
    if (Test-Path $zip) { Remove-Item $zip -Force }
    Compress-Archive -Path $stage -DestinationPath $zip -CompressionLevel Optimal

    $sizeMb = [math]::Round((Get-Item $zip).Length / 1MB)
    Write-Host "EXPORT OK $zip ($sizeMb MB)"
    exit 0
}
catch {
    Write-Host "EXPORT FAILED $($_.Exception.Message)"
    exit 1
}
