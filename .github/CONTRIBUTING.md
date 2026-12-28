# Compilar y probar Argos

Requiere Windows 11 y el SDK de .NET 10. Las órdenes se lanzan desde `app/`.

```
cd app
powershell -NoProfile -File build.ps1          # compila
powershell -NoProfile -File build.ps1 -Test    # compila y ejecuta las pruebas
powershell -NoProfile -File export.ps1         # genera el paquete portable en app\dist
```

- Los modelos ONNX de caras y de búsqueda no están en el repositorio: se copian a `app\models` desde el paquete publicado.
- `export.ps1` necesita ExifTool: la carpeta se indica con `-ExifToolDir`; sin ella, usa la de una instalación de digiKam.

| Carpeta de `app/` | Contenido |
|---|---|
| `src/Argos.Core` | Catálogo SQLite, escaneo, metadatos, caras, búsqueda y audio. Sin interfaz |
| `src/Argos.Engine` | Proceso aparte que ejecuta los modelos ONNX (ONNX Runtime y DirectML) |
| `src/Argos.Transcriber` | Proceso aparte de transcripción (Whisper.net, con Vulkan o CPU) |
| `src/Argos.App` | Interfaz WPF |
| `tests/` | Pruebas unitarias, de integración y visuales |
| `tools/exiftool` | Espacio XMP propio de Argos para ExifTool |
