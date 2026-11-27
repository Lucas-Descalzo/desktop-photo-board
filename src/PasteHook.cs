using System;
using System.Drawing;
using System.Runtime.InteropServices;

namespace DesktopPhotoBoard
{
    /// <summary>
    /// Ctrl+V sobre el escritorio del monitor elegido.
    ///
    /// El escritorio es del Explorador (Ctrl+V ahí pega archivos), así que se intercepta lo mínimo:
    ///  - El hook de teclado SOLO existe mientras el escritorio tiene el foco (se sigue con un evento de foco,
    ///    que no lee teclas). Con cualquier otra app en primer plano no hay ningún hook de teclado instalado.
    ///  - Se toma Ctrl+V únicamente si: el puntero está en el monitor elegido, no se está renombrando un archivo
    ///    y el portapapeles tiene una imagen o un archivo de imagen. En cualquier otro caso pasa al Explorador.
    /// </summary>
    internal sealed class PasteHook : IDisposable
    {
        private readonly Func<Point, bool> isOnTarget;
        private readonly Action<Point> requestPaste;
        private readonly Native.WinEventProc foregroundProc;      // referencias vivas: el GC no debe recolectarlas
        private readonly Native.LowLevelKeyboardProc keyboardProc;
        private readonly IntPtr foregroundHook;
        private IntPtr keyboardHook;

        public PasteHook(Func<Point, bool> isOnTarget, Action<Point> requestPaste)
        {
            this.isOnTarget = isOnTarget;
            this.requestPaste = requestPaste;
            foregroundProc = OnForegroundChanged;
            keyboardProc = OnKey;
            foregroundHook = Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND,
                IntPtr.Zero, foregroundProc, 0, 0, Native.WINEVENT_OUTOFCONTEXT);
            Update(Native.GetForegroundWindow());
        }

        private void OnForegroundChanged(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            Update(hwnd);
        }

        private void Update(IntPtr foreground)
        {
            bool desktop = IsDesktop(foreground);
            if (desktop && keyboardHook == IntPtr.Zero)
            {
                keyboardHook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, keyboardProc, Native.GetModuleHandle(null), 0);
                Log.Write("Escritorio en primer plano ({0}): Ctrl+V atento", Native.ClassOf(foreground));
            }
            else if (!desktop && keyboardHook != IntPtr.Zero)
            {
                Native.UnhookWindowsHookEx(keyboardHook);
                keyboardHook = IntPtr.Zero;
                Log.Write("Escritorio sin foco: hook de teclado retirado");
            }
        }

        private IntPtr OnKey(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && wParam.ToInt32() == Native.WM_KEYDOWN && Marshal.ReadInt32(lParam) == Native.VK_V &&
                IsDown(Native.VK_CONTROL) && !IsDown(Native.VK_SHIFT) && !IsDown(Native.VK_MENU) &&
                !IsDown(Native.VK_LWIN) && !IsDown(Native.VK_RWIN))
            {
                try
                {
                    Point cursor;
                    if (ShouldIntercept(out cursor))
                    {
                        requestPaste(cursor);      // se procesa fuera del hook (un hook debe responder en milisegundos)
                        return (IntPtr)1;          // el Explorador no recibe esta pulsación
                    }
                }
                catch (Exception ex)
                {
                    Log.Write("Error evaluando Ctrl+V: {0}", ex.Message);
                }
            }
            return Native.CallNextHookEx(keyboardHook, nCode, wParam, lParam);
        }

        private bool ShouldIntercept(out Point cursor)
        {
            cursor = Point.Empty;
            IntPtr foreground = Native.GetForegroundWindow();
            if (!IsDesktop(foreground) || IsRenaming(foreground)) return false;

            Native.POINT p;
            Native.GetCursorPos(out p);
            cursor = new Point(p.X, p.Y);
            if (!isOnTarget(cursor)) return false;
            return ClipboardImages.HasImage();
        }

        private static bool IsDesktop(IntPtr hwnd)
        {
            string cls = Native.ClassOf(hwnd);
            return cls == "Progman" || cls == "WorkerW";
        }

        /// <summary>Renombrar un icono abre un cuadro de texto: ahí Ctrl+V tiene que pegar texto.</summary>
        private static bool IsRenaming(IntPtr desktop)
        {
            var info = new Native.GUITHREADINFO();
            info.cbSize = Marshal.SizeOf(typeof(Native.GUITHREADINFO));
            return Native.GetGUIThreadInfo(Native.GetWindowThreadProcessId(desktop, IntPtr.Zero), ref info)
                && Native.ClassOf(info.hwndFocus) == "Edit";
        }

        private static bool IsDown(int vk)
        {
            return (Native.GetAsyncKeyState(vk) & 0x8000) != 0;
        }

        public void Dispose()
        {
            if (keyboardHook != IntPtr.Zero) Native.UnhookWindowsHookEx(keyboardHook);
            keyboardHook = IntPtr.Zero;
            if (foregroundHook != IntPtr.Zero) Native.UnhookWinEvent(foregroundHook);
        }
    }
}
