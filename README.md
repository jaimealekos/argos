<h1 align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/assets/wordmark-dark.svg">
    <img alt="Argos" src="docs/assets/wordmark.svg" width="321">
  </picture>
</h1>

<p align="center">
  <a href="docs/CHANGELOG.md"><img alt="Versión" src="https://img.shields.io/github/v/release/jaimealekos/argos?label=versi%C3%B3n"></a>
  <a href="LICENSE"><img alt="Licencia: MIT" src="https://img.shields.io/badge/licencia-MIT-green"></a>
  <img alt="Plataforma: Windows 11" src="https://img.shields.io/badge/plataforma-Windows%2011-lightgrey">
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512bd4">
</p>

<p align="center"><strong><!-- SINOPSIS_PROGRAMA -->Organiza fotos familiares y negativos, reconoce caras y guarda sus relatos<!-- /SINOPSIS_PROGRAMA --></strong></p>

<p align="center"><!-- DESARROLLO_PROGRAMA -->Recorre las carpetas de una colección y la ordena por carpetas, fechas, personas y&nbsp;lugares<br><br>Busca por lo que sale en la foto, lleva el registro de los carretes<br/>y graba y transcribe lo que se cuenta de&nbsp;cada&nbsp;imagen<br><br>Los datos se escriben en la propia foto y todo se procesa en&nbsp;el&nbsp;equipo<!-- /DESARROLLO_PROGRAMA --></p>

<p align="center"><a href="https://github.com/jaimealekos/argos/releases/latest"><strong>Descargar para Windows 11</strong></a>: descomprimir y abrir <code>Argos.exe</code>. No&nbsp;requiere&nbsp;instalación.</p>

![Línea temporal](docs/screenshots/01-linea-temporal.webp)

*Capturas de la versión 0.1. En la 0.2 cambian los colores, la letra, los iconos y la barra superior.*

## Funciones

- **Carpetas y línea temporal.** Árbol de carpetas, rejilla de miniaturas y vista previa de anchos ajustables. La línea temporal ordena por años y meses.
- **Valoración.** Estrellas, color y escoger, con los atajos de digiKam. Deshacer y rehacer.
- **Personas y caras.** Detección con SCRFD y reconocimiento con ArcFace, acelerados por DirectML. Agrupa las caras parecidas y sugiere a quién corresponden. Cada persona tiene ficha con sus años y con quién aparece.
- **Búsqueda.** Por persona, lugar, fecha o contenido de la imagen, en lenguaje natural (M-CLIP). Los filtros se combinan.
- **Mapa.** Agrupa las fotos con GPS. Guarda la cartografía descargada para usarla sin conexión.
- **Notas de audio.** Graba voz asociada a cada foto. La transcripción, con Whisper large-v3, es opcional y descarga aparte.
- **Modo entrevista.** Graba una sesión continua mientras se recorren las fotos y la trocea por foto.
- **Negativos.** Registro de carretes con película, cámara y revelado, hoja de contactos e impresión.
- **Importación y exportación.** Importa la base de datos de digiKam. Exporta a JPG, hoja de contactos y PDF. Detecta duplicados.

| Notas de audio | Modo entrevista |
|---|---|
| ![Notas de audio](docs/screenshots/02-notas-de-audio.webp) | ![Modo entrevista](docs/screenshots/03-entrevista.webp) |

## Requisitos

- Windows 11 de 64 bits.
- 2,5 GB libres para el programa y 3,1 GB más para el modelo de transcripción.
- Una GPU con DirectX 12 acelera el análisis. Sin ella se usa la CPU.
- Imagen: JPEG, HEIC, HEIF, PNG, TIFF, WebP, GIF, BMP y JPEG XR.
- RAW: ARW, CR2, CR3, NEF, DNG, ORF, RW2, RAF, PEF y SRW.
- La interfaz está solo en castellano.

## Uso

1. En la pantalla de inicio, pulsar «Añadir colección» y elegir la carpeta de las fotos. Se incluyen las subcarpetas.
2. Esperar al primer recorrido. Los siguientes solo leen lo nuevo.
3. En «Caras», pulsar «Analizar…» para buscar las caras y el contenido de las fotos.
4. Nombrar cada grupo de caras. El nombre se aplica a todas las fotos del grupo.
5. Confirmar o descartar las «Sugerencias».
6. Buscar desde la caja de la barra superior o filtrar la rejilla por estrellas, color y escoger.

La casilla «Solo lectura» de cada colección la abre sin escribir nada en ella.

### Transcripción

El modelo se descarga desde «Ajustes», en «Transcripción de voz». La descarga se puede interrumpir y reanudar, y se verifica con su huella SHA-256.

### Atajos

| Atajo | Efecto |
|---|---|
| `Ctrl+F` | Buscar |
| `Ctrl+R` | Empezar o parar la entrevista |
| `Ctrl+P` | Preparar e imprimir |
| `Ctrl+0` a `Ctrl+5` | Estrellas |
| `Alt+0` a `Alt+3` | Sin escoger, rechazada, pendiente, aceptada |
| `Ctrl+Alt+0` a `Ctrl+Alt+9` | Color; 0, ninguno |
| `Ctrl+Z`, `Ctrl+Y` | Deshacer, rehacer |
| `Ctrl+[`, `Ctrl+]` | Girar a la izquierda, a la derecha |
| `Intro` | Abrir el visor |
| `F` | En el visor, mostrar las caras |
| `F11` | Pantalla completa |
| `?` | Lista completa de atajos |

### Dónde se guarda cada dato

| Dato | Sitio |
|---|---|
| Fecha, estrellas, color, etiquetas, personas y lugar | Metadatos de la propia foto (EXIF y XMP); en RAW, un `.xmp` al lado |
| Copia previa de los metadatos | `_argos\respaldo-metadatos`, dentro de la colección |
| Catálogo, miniaturas, caras y audio | `_argos`, dentro de la colección, con rutas relativas |
| Ajustes | `%APPDATA%\Argos` |
| Mapas, cachés y registros | `%LOCALAPPDATA%\Argos` |

Argos no mueve, renombra ni borra las fotos, ni modifica sus píxeles.

## Privacidad

Las fotos, las caras y el audio no salen del equipo. Solo hay dos conexiones:

- El mapa pide su cartografía a `server.arcgisonline.com`. El servidor recibe la zona consultada.
- La descarga del modelo de voz y la comprobación de versión nueva van a `huggingface.co`, solo al pulsarlas.

## Licencia

MIT ([LICENSE](LICENSE)). Terceros: Whisper, whisper.cpp, ONNX Runtime y M-CLIP (MIT), ExifTool (Perl Artistic o GPL), Geist (SIL OFL 1.1) y Lucide (ISC). Los modelos SCRFD y ArcFace de InsightFace solo admiten uso no comercial.
