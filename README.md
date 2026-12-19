# OpenPreview

Una réplica de **Vista Previa** de macOS (y de la vista rápida con la barra espaciadora), con una versión para **Windows**.

La hice porque estaba harto de abrir los PDF en Chrome y de que para editarlos en Windows hubiera que pagar Acrobat. Está desarrollada con ayuda de Claude: yo decido qué hacer, lo pruebo en mi PC y en mi Mac, y voy validando cada fase.

## Qué hace

- **Imágenes:** selección, anotaciones con deshacer, ajustar color y tamaño, inspector de metadatos, exportar a otros formatos.
- **PDF:** vista continua y a dos páginas, anotaciones, notas, formularios, búsqueda, tachado de información (redacción real, no solo un recuadro negro), cifrado, reordenar y borrar páginas, imprimir.
- **Barra espaciadora en el Explorador de archivos:** seleccionas un archivo, pulsas Espacio y se abre una vista rápida, como en el Finder.
- **Pestañas:** varios documentos en la misma ventana, con menú Ventana.
- **Instalador** por usuario, con icono propio, número de versión y opción "Abrir con OpenPreview".

## Cómo está hecho

| Parte | macOS | Windows |
| --- | --- | --- |
| Algoritmos comunes | `PreviewCore` en Swift | Port a C# con los mismos tests |
| Interfaz | AppKit | WinUI 3 (.NET) |
| Imágenes | ImageIO / Core Image | WIC + Win2D |
| PDF | PDFKit | MuPDF |
| Vista rápida | Quick Look | `OpenPreview.Peek` (sin hooks globales de teclado) |

La versión de macOS (`macos/`) es la referencia; la de Windows (`windows/`) se ha ido portando por fases (M0–M10 y después pestañas y versiones; ver `docs/PROGRESS.md`).

`reference/` guarda lo que observé del comportamiento de Vista Previa para copiar cómo funciona, no su código. Los volcados de binarios de Apple que usé para estudiarla no están en este repositorio.

## Estado

Funciona y lo uso, pero está en inglés y todavía tiene algún fallo. La versión más avanzada de la parte de Mac está en mi otro ordenador y la subiré más adelante.

## Licencia

Usa MuPDF, que tiene licencia AGPL-3.0, así que este proyecto también se distribuye bajo AGPL-3.0.
