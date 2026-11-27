using System;
using System.Drawing;
using System.Windows.Forms;

namespace DesktopPhotoBoard
{
    /// <summary>
    /// Localiza la ventana del Explorador que contiene la capa de iconos del escritorio (SHELLDLL_DefView).
    /// Las imágenes se crean como ventanas "poseídas" (owned) por ella: Windows garantiza que una ventana
    /// poseída siempre queda por encima de su dueño, y el dueño es la ventana más al fondo del sistema.
    /// Resultado: encima del fondo de pantalla, debajo de cualquier aplicación, y siguen visibles con Win+D.
    /// </summary>
    internal static class DesktopHost
    {
        public static IntPtr FindIconLayerOwner(out string description)
        {
            IntPtr progman = Native.FindWindow("Progman", null);
            if (progman == IntPtr.Zero)
            {
                description = "no se encontró Progman (¿Explorer no está corriendo?)";
                return IntPtr.Zero;
            }

            // Windows 11 24H2 en adelante: Progman contiene los iconos (SHELLDLL_DefView) y el fondo (WorkerW).
            if (Native.FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
            {
                bool workerChild = Native.FindWindowEx(progman, IntPtr.Zero, "WorkerW", null) != IntPtr.Zero;
                description = "arquitectura 24H2+: Progman > SHELLDLL_DefView" + (workerChild ? " + WorkerW" : "");
                return progman;
            }

            // Arquitectura clásica (Win10 / Win11 hasta 23H2): los iconos pueden estar en un WorkerW de nivel superior.
            IntPtr host = IntPtr.Zero;
            Native.EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                if (Native.FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null) == IntPtr.Zero) return true;
                host = h;
                return false;
            }, IntPtr.Zero);

            if (host != IntPtr.Zero)
            {
                description = "arquitectura clásica: WorkerW > SHELLDLL_DefView";
                return host;
            }

            description = "Progman sin SHELLDLL_DefView; se usa Progman";
            return progman;
        }
    }

    /// <summary>
    /// Ventana invisible de nivel superior que escucha avisos globales:
    /// cambios de pantallas (conexión, resolución, distribución) y reinicio del Explorador.
    /// </summary>
    internal sealed class MessageWindow : NativeWindow
    {
        private static readonly int WM_TASKBARCREATED = Native.RegisterWindowMessage("TaskbarCreated");
        private const int WM_APP_PASTE = Native.WM_APP + 1;

        public event EventHandler DisplayChanged;
        public event EventHandler ShellRestarted;
        public event Action<Point> PasteRequested;

        /// <summary>Encola un pegado en el punto dado; se procesa en el próximo ciclo de mensajes.</summary>
        public void PostPaste(Point screenPoint)
        {
            Native.PostMessage(Handle, WM_APP_PASTE, (IntPtr)screenPoint.X, (IntPtr)screenPoint.Y);
        }

        public MessageWindow()
        {
            var cp = new CreateParams();
            cp.Caption = "DesktopPhotoBoard.Messages";
            cp.Style = Native.WS_POPUP;               // nunca se muestra
            cp.ExStyle = Native.WS_EX_TOOLWINDOW;
            CreateHandle(cp);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_APP_PASTE)
            {
                if (PasteRequested != null) PasteRequested(new Point(m.WParam.ToInt32(), m.LParam.ToInt32()));
                return;
            }
            if (m.Msg == WM_TASKBARCREATED)
            {
                Raise(ShellRestarted);
            }
            else if (m.Msg == Native.WM_DISPLAYCHANGE ||
                     (m.Msg == Native.WM_SETTINGCHANGE && m.WParam.ToInt64() == Native.SPI_SETWORKAREA))
            {
                Raise(DisplayChanged);
            }
            base.WndProc(ref m);
        }

        private void Raise(EventHandler handler)
        {
            if (handler != null) handler(this, EventArgs.Empty);
        }
    }
}
