# Diseño técnico

Notas sobre cómo funciona Desktop Photo Board y por qué se tomó cada decisión.

## 1. Las capas del escritorio

```
Aplicaciones normales (Chrome, VS Code, ...)
──────────────────────────────────────────── ← las fotos van acá: encima del escritorio, debajo de todo
Progman  (la ventana del escritorio, siempre al fondo)
  ├─ SHELLDLL_DefView   → iconos del escritorio (recibe clics y Ctrl+V)
  └─ WorkerW            → dibujo del wallpaper
```

Desde Windows 11 24H2, el `WorkerW` es hijo de `Progman`; antes era una ventana de nivel superior aparte. `DesktopHost.cs` detecta las dos variantes.

## 2. Cómo quedar "detrás de las ventanas"

| Opción | Cómo | Problema |
|---|---|---|
| A. Incrustar en `WorkerW` (Wallpaper Engine, Lively) | mensaje no documentado `0x052C` + `SetParent` | Comportamiento no documentado que ya cambió en 24H2. La capa de iconos queda encima y se queda con el mouse: interactuar exige hooks globales de mouse. |
| B. Ventana normal con `HWND_BOTTOM` | mandarla al fondo del orden Z | Queda **debajo** de Progman (invisible), o sube al frente con el primer clic. |
| **C. Ventana poseída por el escritorio (elegida)** | owner = Progman, `WS_EX_NOACTIVATE`, orden Z bloqueado en `WM_WINDOWPOSCHANGING` | Solo APIs documentadas. Una ventana poseída siempre queda encima de su dueño. Recibe el mouse de forma nativa y sobrevive a Win+D. |

Concesión: las fotos quedan *encima* de los iconos, como un sticker. Cada foto es una ventana de su propio tamaño (no un lienzo a pantalla completa) y los píxeles transparentes de un PNG dejan pasar el clic.

El orden entre fotos lo maneja solo la app: un clic o el sistema no pueden reordenarlas. Para reordenar se encadenan todas las ventanas en **una sola operación** `DeferWindowPos`. Hacerlo de a una provocaba una recomposición de pantalla por foto y se volvía lento con muchas.

## 3. Tecnología

| Opción | RAM típica | Contra |
|---|---|---|
| WPF (.NET 8) | 60–100 MB | runtime de ~70 MB; transparencia renderizada por software |
| WinUI 3 | 100+ MB | pesado, sin buen soporte para este tipo de ventanas |
| C++ / Win32 puro | 3–8 MB | más lento de desarrollar y mantener |
| **C# + Win32 sobre .NET Framework 4.8** | **~35 MB** | C# 5 con el compilador incluido en Windows |

.NET Framework 4.8 viene con Windows 10/11: no hay nada que instalar y el ejecutable pesa unos 60 KB. Lo crítico (ventanas, capas, monitores) va directo contra Win32. Para decodificar se usa **WIC**, el mismo motor que el Explorador: JPEG, PNG, GIF, WebP, TIFF, HEIC/AVIF con extensiones, y respeta la rotación EXIF. Para escalar, GDI+ bicúbico.

## 4. Monitores

`\\.\DISPLAYn` lo asigna Windows y puede cambiar. La **Display Configuration API** da:

- **Ruta del dispositivo** (`\\?\DISPLAY#<EDID>#…`): este monitor en este puerto.
- **Id EDID** (fabricante + modelo, por ejemplo `SAM707D`): respaldo si se conecta en otro puerto.
- **Tecnología de salida** (HDMI, DisplayPort, *Interna*): sirve para reconocer automáticamente la pantalla de la notebook.

Todo se maneja en píxeles físicos (Per-Monitor DPI v2), así que pantallas con escalas distintas no generan problemas.

Al desconectar el monitor, Windows mueve las ventanas a la pantalla que queda. La app escucha `WM_DISPLAYCHANGE`, oculta las fotos al instante y las restaura al reconectar. Si el Explorador se reinicia, las ventanas pierden su dueño: la app escucha `TaskbarCreated` y las vuelve a anclar.

## 5. Ctrl+V en el escritorio

El escritorio es del Explorador, y ahí Ctrl+V pega archivos. Para interferir lo mínimo:

1. Un `SetWinEventHook(EVENT_SYSTEM_FOREGROUND)` detecta cuándo el escritorio pasa a primer plano. No lee teclas. Solo entonces se instala un `WH_KEYBOARD_LL`, y se retira al cambiar de ventana.
2. Se toma Ctrl+V únicamente si el puntero está en el monitor elegido, el foco no está en un cuadro de texto (renombrar un icono) y el portapapeles tiene una imagen o un archivo de imagen. El trabajo pesado se hace fuera del hook.

Orden de lectura del portapapeles: archivo original → formato `PNG` (conserva la transparencia) → DIB. El DIB se convierte a PNG; si trae el canal alfa en cero, cosa que pasa en muchas apps, se trata como opaco.

## 6. Persistencia

- `board.json` + `images\` en `%LOCALAPPDATA%\DesktopPhotoBoard\`. Guardado automático 500 ms después de cada cambio. La escritura es atómica (temporal + `File.Replace`) y deja un `.bak`; si el archivo está dañado, se aparta y se usa la copia.
- **Posiciones como fracción del monitor.** Lo que se ve se *calcula* a partir de ese valor y solo una acción del usuario lo modifica. Si Windows conecta el monitor un momento con otra resolución, la composición no se pisa.
- Las copias de las fotos se nombran con la huella SHA-256 de su contenido: no se duplican y se borran cuando ninguna foto las usa.

## 7. Memoria

- Cada foto guarda en el proceso solo su ruta. Se decodifica al dibujarla o mientras se redimensiona y después se libera. Mientras arrastrás se usa interpolación bilineal, que es rápida; al soltar, bicúbica.
- El costo real de cada foto está en el compositor de Windows (DWM): ancho × alto × 4 bytes del tamaño con que se ve, alrededor de 1 MB para una foto de 400×400.
- Después de cada ráfaga de trabajo se fuerza una recolección de basura: la app pasa casi todo el tiempo inactiva.

## 8. Código

```
src/
  Program.cs          arranque, argumentos, instancia única
  BoardController.cs  orquesta: monitor, colección de fotos, guardado, bandeja
  MonitorService.cs   detección e identidad física de monitores
  DesktopHost.cs      dueño de la capa de iconos + eventos globales (pantallas, reinicio del Explorador)
  StickerWindow.cs    una ventana por foto: render con alfa, orden Z, mover/esquinas/rueda/menú/drop
  PasteHook.cs        Ctrl+V condicionado
  ClipboardImages.cs  lectura del portapapeles
  BoardStore.cs       board.json + images\ e inicio con Windows
  ImageLoader.cs      decodificación WIC + rotación EXIF + DIB→PNG
  Support.cs          registro e icono de bandeja
  Native.cs           declaraciones Win32
```
