<h1 align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/assets/wordmark-dark.svg">
    <img alt="Argos" src="docs/assets/wordmark.svg" width="321">
  </picture>
</h1>

<p align="center">
  <a href="https://github.com/jaimealekos/argos/releases"><img alt="Versión" src="https://img.shields.io/github/v/release/jaimealekos/argos?label=versi%C3%B3n"></a>
  <a href="LICENSE"><img alt="Licencia: MIT" src="https://img.shields.io/badge/licencia-MIT-green"></a>
  <img alt="Plataforma: Windows 11" src="https://img.shields.io/badge/plataforma-Windows%2011-lightgrey">
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512bd4">
</p>

<p align="center"><strong><!-- SINOPSIS_PROGRAMA -->Organiza fotos familiares y negativos, reconoce caras y guarda sus relatos<!-- /SINOPSIS_PROGRAMA --></strong></p>

<p align="center"><!-- DESARROLLO_PROGRAMA -->Recorre las carpetas de una colección y la ordena por carpetas, fechas,<br>personas y&nbsp;lugares.<br><br>Busca por lo que sale en la foto, lleva el registro<br>de los carretes y graba y transcribe lo que se cuenta de&nbsp;cada&nbsp;imagen.<br><br>Los datos se escriben en la propia foto y todo se procesa en&nbsp;el&nbsp;equipo.<!-- /DESARROLLO_PROGRAMA --></p>

## Principios

- **Los originales no se tocan.** Argos nunca mueve, renombra, borra ni modifica los píxeles de una foto.
- **Los datos viven en la foto.** Fecha, valoración, color, etiquetas, personas y lugar se escriben en los metadatos del propio fichero (EXIF/XMP, mediante ExifTool), con copia de seguridad previa. En RAW, en un `.xmp` adjunto.
- **La colección es portable.** Todo lo que Argos genera (catálogo, miniaturas, caras, audio) se guarda en `_argos\` dentro de la carpeta de la colección, con rutas relativas.
- **Sin nube.** El reconocimiento facial, la búsqueda por contenido y la transcripción se ejecutan en el equipo. Solo el mapa y la descarga opcional del modelo de voz usan la red.

## Funciones

| | |
|---|---|
| **Carpetas y línea temporal** | Árbol de carpetas, rejilla de miniaturas y vista previa ajustables. Línea temporal por años y meses. Valoración, escoger y color con los atajos de digiKam. |
| **Personas y caras** | Detección (SCRFD) y reconocimiento (ArcFace) acelerados por GPU con DirectML. Agrupa caras parecidas para nombrarlas de una vez y sugiere quién es quién. Ficha de cada persona con sus años y con quién aparece. |
| **Búsqueda** | Por persona, lugar, fecha o contenido de la imagen en lenguaje natural (M-CLIP, multilingüe). Filtros combinables. |
| **Mapa** | Fotos con GPS agrupadas sobre cartografía con caché local para uso sin conexión. |
| **Notas de audio y modo entrevista** | Grabación de voz asociada a cada foto. El modo entrevista recorre fotos mientras graba una sesión continua, la trocea por foto y muestra en directo la forma de onda con sus cortes. Transcripción local con Whisper (opcional, ver abajo). |
| **Negativos** | Carretes con sus datos de película, cámara y revelado, hoja de contactos e impresión. |
| **Otros** | Importación desde digiKam, detección de duplicados, exportación a JPG, hoja de contactos o PDF, deshacer y rehacer, tema claro y oscuro. |

Formatos: JPEG, HEIC/HEIF, PNG, TIFF, WebP, GIF, BMP y RAW (DNG, ARW, CR2, CR3, NEF, RAF, ORF, RW2).

## Capturas

Son de la versión 0.1: en la 0.2 cambian los colores, la letra, los iconos y la barra superior.

![Colecciones](docs/capturas/1-colecciones.webp)
*Pantalla de inicio con las colecciones.*

![Línea temporal](docs/capturas/2-linea-temporal.webp)
*Línea temporal por años, rejilla, vista previa y notas de audio de la foto.*

![Notas de audio](docs/capturas/3-notas-de-audio.webp)
*Notas de audio agrupadas por sesión, con su forma de onda y la transcripción.*

![Modo entrevista](docs/capturas/4-entrevista.webp)
*Modo entrevista: la sesión continua se trocea por foto mientras se graba.*

## Instalación

Descarga `Argos-win11-x64.zip` desde [Releases](../../releases), descomprímelo y ejecuta `Argos.exe`. El paquete incluye .NET, los modelos de caras y de búsqueda, y ExifTool; no requiere instalación. Al no estar firmado, Windows SmartScreen puede pedir confirmación la primera vez.

Requisitos: Windows 11 x64. Una GPU compatible con DirectX 12 acelera el análisis; sin ella funciona en CPU.

### Transcripción de voz

El modelo de Whisper (large-v3, 3,1 GB) no se distribuye con Argos. Se descarga desde **Ajustes → Transcripción de voz**, o desde el aviso que aparece al tener notas pendientes de transcribir. La descarga se puede interrumpir y reanudar, se verifica con su huella SHA-256 y Argos comprueba si hay versiones nuevas. El modelo procede de [ggerganov/whisper.cpp](https://huggingface.co/ggerganov/whisper.cpp) en Hugging Face.

## Compilación

Requiere el SDK de .NET 10.

```
powershell -NoProfile -File build.ps1          # compila
powershell -NoProfile -File build.ps1 -Test    # compila y ejecuta las pruebas
powershell -NoProfile -File export.ps1         # genera el paquete portable en dist\
```

Los modelos ONNX de caras y búsqueda no están en el repositorio: se copian a `models\` desde el paquete publicado. `export.ps1` necesita ExifTool (`-ExifToolDir`, o el de una instalación de digiKam).

| Proyecto | Contenido |
|---|---|
| `src/Argos.Core` | Catálogo SQLite, escaneo, metadatos, caras, búsqueda, audio. Sin interfaz. |
| `src/Argos.Engine` | Proceso aparte que ejecuta los modelos ONNX (ONNX Runtime + DirectML). |
| `src/Argos.Transcriber` | Proceso aparte de transcripción (Whisper.net, Vulkan o CPU). |
| `src/Argos.App` | Interfaz WPF. |
| `tests/` | Pruebas unitarias, de integración y visuales. |

## Estado

Versión 0.2. La interfaz está en castellano.

## Licencia

El código de Argos se publica con licencia MIT (ver `LICENSE`). Los componentes de terceros conservan sus propias licencias.

## Licencias de terceros

Whisper (MIT), whisper.cpp (MIT), ONNX Runtime (MIT), ExifTool (Perl Artistic / GPL), modelos de InsightFace (SCRFD, ArcFace: uso no comercial), M-CLIP (MIT), tipografía Geist (SIL OFL 1.1), iconos de Lucide (ISC). Ver las licencias de cada proyecto.
