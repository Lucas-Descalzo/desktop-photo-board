# Desktop Photo Board

**Pegá fotos sobre el escritorio de Windows, como un corcho, en el monitor que elijas.**

Copiás una imagen, hacés clic en el escritorio y apretás **Ctrl+V**: aparece ahí mismo, sin bordes y detrás de todas tus ventanas.
La movés, la agrandás y apilás todas las que quieras. La composición se guarda sola y vuelve cada vez que conectás el monitor.

- 🪶 **Liviana:** ejecutable de ~60 KB, ~35 MB de RAM y 0 % de CPU en reposo. No se instala nada (usa el .NET Framework 4.8 que ya trae Windows).
- 🔒 **100 % local:** sin cuentas, sin internet, sin telemetría.
- 🖼️ **No toca tu fondo de pantalla.**
- 🖥️ **Pensada para notebook + monitor externo:** las fotos viven solo en el monitor elegido, se ocultan al desenchufarlo y vuelven al conectarlo.

## Descarga

1. Bajá el último `DesktopPhotoBoard-vX.Y.Z.zip` desde [Releases](../../releases).
2. Descomprimilo en una carpeta fija y ejecutá `DesktopPhotoBoard.exe`. Aparece un icono en la bandeja del sistema.
3. Opcional: icono → **Iniciar con Windows**. Abre la app al iniciar sesión y crea una pequeña tarea programada que la reabre cada 15 minutos por si alguna vez se cerró (si ya está abierta, la copia extra sale al instante). Todo es solo para tu usuario y no pide permisos de administrador; al desmarcarlo se borran las dos cosas.

> **Aviso de SmartScreen:** el ejecutable no está firmado digitalmente. La primera vez Windows puede mostrar *"Windows protegió tu PC"*: **Más información → Ejecutar de todas formas**. El zip de cada versión lo compila [GitHub Actions](.github/workflows/build.yml) a partir del código de este repositorio.

## Uso

| Acción | Cómo |
|---|---|
| **Pegar** | Copiá una imagen (navegador, Recortes, captura) **o un archivo de imagen** → clic en el escritorio del monitor elegido → **Ctrl+V**. Aparece donde está el puntero. |
| **Agregar archivos** | Soltalos sobre una foto existente, o bandeja → **Agregar imágenes…** |
| **Mover** | Arrastrar |
| **Redimensionar** | Arrastrar una esquina (zona invisible, el cursor cambia) o **rueda del mouse** sobre la foto. Siempre mantiene la proporción. |
| **Menú de la foto** | Clic derecho: Traer al frente · Enviar al fondo · Restablecer tamaño · **Bloquear** · Eliminar |

Ctrl+V se toma solo si el escritorio está activo, el puntero está en el monitor elegido, no estás renombrando un icono y lo copiado es una imagen. En cualquier otro caso funciona como siempre.

Los datos se guardan en `%LOCALAPPDATA%\DesktopPhotoBoard\` (bandeja → **Abrir carpeta de datos**).

Detalles técnicos y decisiones de diseño: [docs/DISENO.md](docs/DISENO.md).

## Compilar

```powershell
.\build.ps1        # → bin\DesktopPhotoBoard.exe (no requiere instalar ningún SDK)
```

## Licencia

[MIT](LICENSE)
