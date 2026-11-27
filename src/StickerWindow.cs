using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace DesktopPhotoBoard
{
    internal sealed class FilesDroppedEventArgs : EventArgs
    {
        public FilesDroppedEventArgs(string[] files, Point point) { Files = files; Point = point; }
        public string[] Files { get; private set; }
        public Point Point { get; private set; }
    }

    /// <summary>
    /// Una imagen = una ventana sin marco, del tamaño exacto de la imagen.
    ///  - Ventana con capas (UpdateLayeredWindow): alfa por píxel; los píxeles transparentes dejan pasar el clic.
    ///  - Poseída por el escritorio y con el orden Z bloqueado: siempre detrás de las aplicaciones.
    ///  - No activable: tocarla no le quita el foco a la app que estás usando.
    /// Interacción: arrastrar = mover · esquinas = redimensionar · rueda = zoom · clic derecho = menú.
    ///
    /// La posición "de diseño" se guarda como fracción del monitor (Layout). Lo que se ve en pantalla se calcula a
    /// partir de ella; si el monitor cambia de resolución, la imagen se adapta sin perder la configuración original.
    /// Solo una acción del usuario modifica el Layout.
    /// </summary>
    internal sealed class StickerWindow : NativeWindow, IDisposable
    {
        private enum DragMode { None, Move, Resize }

        private const int MinSide = 48;           // lado mínimo, en píxeles a 100 % de escala
        private const int CornerZone = 18;        // zona sensible de las esquinas, en píxeles a 100 %
        private const double WheelStep = 1.12;    // 12 % por cada paso de la rueda

        private static bool restacking;           // solo el propio programa puede cambiar el orden Z

        private readonly string imagePath;        // copia en images\; se lee solo cuando hay que dibujar
        private readonly Size naturalSize;        // tamaño real (ya rotada)
        private readonly Timer settleTimer;       // repinta en alta calidad cuando termina la rueda
        private Bitmap working;                   // decodificada solo mientras se redimensiona

        private double layoutX, layoutY, layoutWidth;   // fracciones del monitor
        private Rectangle monitor;
        private uint dpi = 96;
        private Rectangle bounds;                 // lo que se ve ahora, en píxeles físicos
        private Size renderedSize;
        private bool visible;

        private DragMode mode;
        private int dragCorner;                   // 0 sup-izq, 1 sup-der, 2 inf-der, 3 inf-izq
        private Point dragStart;
        private Rectangle dragBounds;

        public StickerWindow(string imagePath, Size naturalSize)
        {
            this.imagePath = imagePath;
            this.naturalSize = naturalSize;
            settleTimer = new Timer { Interval = 250 };
            settleTimer.Tick += delegate { settleTimer.Stop(); FinishInteraction(); };
        }

        public event EventHandler MenuRequested;
        public event EventHandler<FilesDroppedEventArgs> FilesDropped;
        public event EventHandler Changed;

        public bool Locked { get; set; }
        public bool IsShown { get { return visible; } }
        public Rectangle ScreenBounds { get { return bounds; } }
        public string ImagePath { get { return imagePath; } }
        public Size NaturalSize { get { return naturalSize; } }
        public double LayoutX { get { return layoutX; } }
        public double LayoutY { get { return layoutY; } }
        public double LayoutWidth { get { return layoutWidth; } }

        /// <summary>Imagen nueva: centrada en un punto, sin agrandar imágenes chicas.</summary>
        public void InitializeAt(MonitorInfo m, Point center, double maxFraction)
        {
            monitor = m.Bounds;
            dpi = m.Dpi;
            double scale = Math.Min(1.0, Math.Min(
                m.WorkArea.Width * maxFraction / naturalSize.Width,
                m.WorkArea.Height * maxFraction / naturalSize.Height));
            Size s = FitAspect(naturalSize.Width * scale, monitor);
            StoreLayout(ClampInto(new Rectangle(center.X - s.Width / 2, center.Y - s.Height / 2, s.Width, s.Height), monitor));
        }

        /// <summary>Imagen restaurada desde board.json.</summary>
        public void SetLayout(double x, double y, double width)
        {
            layoutX = x;
            layoutY = y;
            layoutWidth = width;
        }

        public void EnsureCreated(IntPtr owner)
        {
            if (Handle != IntPtr.Zero)
            {
                Native.SetOwner(Handle, owner);
                return;
            }
            var cp = new CreateParams();
            cp.Caption = "DesktopPhotoBoard.Sticker";
            cp.Style = Native.WS_POPUP;
            cp.ExStyle = Native.WS_EX_LAYERED | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_ACCEPTFILES;
            cp.Parent = owner;              // en una ventana emergente, "Parent" es el dueño (owner)
            CreateHandle(cp);
            renderedSize = Size.Empty;
            visible = false;
        }

        /// <summary>Calcula la posición real a partir del Layout para el monitor actual y la muestra.</summary>
        public void PlaceOn(MonitorInfo m)
        {
            if (Handle == IntPtr.Zero) return;
            monitor = m.Bounds;
            dpi = m.Dpi;
            Size s = FitAspect(layoutWidth * monitor.Width, monitor);
            var target = ClampInto(new Rectangle(
                monitor.X + (int)Math.Round(layoutX * monitor.Width),
                monitor.Y + (int)Math.Round(layoutY * monitor.Height),
                s.Width, s.Height), monitor);

            try
            {
                if (renderedSize != target.Size) Render(target, true);
                else if (target.Location != bounds.Location) MoveTo(target.Location);
            }
            catch (Exception ex)
            {
                Log.Write("No se pudo dibujar {0}: {1}", Path.GetFileName(imagePath), ex.Message);
                return;
            }
            bounds = target;

            if (!visible)
            {
                restacking = true;
                Native.SetWindowPos(Handle, Native.HWND_BOTTOM, 0, 0, 0, 0,
                    Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | 0x0040 /* SWP_SHOWWINDOW */);
                restacking = false;
                visible = true;
            }
        }

        public void Hide()
        {
            if (Handle != IntPtr.Zero && visible) Native.ShowWindow(Handle, Native.SW_HIDE);
            visible = false;
        }

        /// <summary>Tamaño original de la imagen (100 %), limitado al monitor, manteniendo el centro.</summary>
        public void ResetSize()
        {
            if (Handle == IntPtr.Zero || !visible) return;
            Size s = FitAspect(Math.Min(naturalSize.Width, monitor.Width), monitor);
            Point c = new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
            Rectangle r = ClampInto(new Rectangle(c.X - s.Width / 2, c.Y - s.Height / 2, s.Width, s.Height), monitor);
            Render(r, true);
            StoreLayout(r);
            RaiseChanged();
        }

        /// <summary>
        /// Ordena las ventanas según la lista (de abajo hacia arriba), siempre por encima del escritorio.
        /// Todas las imágenes forman un bloque contiguo justo encima del escritorio. Se busca la ventana que está
        /// inmediatamente encima de ese bloque y se encadenan las imágenes debajo de ella en UNA sola operación
        /// (DeferWindowPos). Así Windows recompone la pantalla una vez, no una por imagen.
        /// </summary>
        public static void Restack(IList<StickerWindow> bottomToTop)
        {
            var windows = new List<IntPtr>();
            for (int i = bottomToTop.Count - 1; i >= 0; i--)
                if (bottomToTop[i].Handle != IntPtr.Zero) windows.Add(bottomToTop[i].Handle);
            if (windows.Count == 0) return;

            var ours = new HashSet<IntPtr>(windows);
            IntPtr desktop = Native.GetWindow(windows[0], Native.GW_OWNER);
            IntPtr anchor = desktop == IntPtr.Zero ? IntPtr.Zero : Native.GetWindow(desktop, Native.GW_HWNDPREV);
            while (anchor != IntPtr.Zero && ours.Contains(anchor)) anchor = Native.GetWindow(anchor, Native.GW_HWNDPREV);

            restacking = true;
            try
            {
                const uint flags = Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE;
                IntPtr batch = anchor == IntPtr.Zero ? IntPtr.Zero : Native.BeginDeferWindowPos(windows.Count);
                if (batch != IntPtr.Zero)
                {
                    IntPtr after = anchor;   // cada imagen va justo debajo de la anterior (de arriba hacia abajo)
                    foreach (IntPtr hwnd in windows)
                    {
                        batch = Native.DeferWindowPos(batch, hwnd, after, 0, 0, 0, 0, flags);
                        if (batch == IntPtr.Zero) break;
                        after = hwnd;
                    }
                    if (batch != IntPtr.Zero && Native.EndDeferWindowPos(batch)) return;
                }

                // Respaldo: de a una. HWND_BOTTOM deja cada ventana justo encima de su dueño (el escritorio).
                foreach (IntPtr hwnd in windows)
                    Native.SetWindowPos(hwnd, Native.HWND_BOTTOM, 0, 0, 0, 0, flags);
            }
            finally
            {
                restacking = false;
            }
        }

        // ------------------------------------------------------------------ interacción

        protected override void WndProc(ref Message m)
        {
            switch (m.Msg)
            {
                case Native.WM_MOUSEACTIVATE:
                    m.Result = (IntPtr)Native.MA_NOACTIVATE;
                    return;

                case Native.WM_WINDOWPOSCHANGING:
                    // Nadie más que nosotros puede cambiar el orden Z (ni un clic, ni el sistema).
                    var wp = (Native.WINDOWPOS)Marshal.PtrToStructure(m.LParam, typeof(Native.WINDOWPOS));
                    if (!restacking && (wp.flags & Native.SWP_NOZORDER) == 0)
                    {
                        wp.flags |= Native.SWP_NOZORDER;
                        Marshal.StructureToPtr(wp, m.LParam, false);
                    }
                    break;

                case Native.WM_SETCURSOR:
                    if ((m.LParam.ToInt64() & 0xFFFF) == Native.HTCLIENT)
                    {
                        Native.SetCursor(CursorAt(CursorPosition()).Handle);
                        m.Result = (IntPtr)1;
                        return;
                    }
                    break;

                case Native.WM_LBUTTONDOWN:
                    BeginDrag(CursorPosition());
                    return;

                case Native.WM_MOUSEMOVE:
                    if (mode != DragMode.None) DragTo(CursorPosition());
                    return;

                case Native.WM_LBUTTONUP:
                    EndDrag();
                    return;

                case Native.WM_CAPTURECHANGED:
                    EndDrag();
                    break;

                case Native.WM_RBUTTONUP:
                    if (MenuRequested != null) MenuRequested(this, EventArgs.Empty);
                    return;

                case Native.WM_MOUSEWHEEL:
                    if (!Locked) Zoom((short)((m.WParam.ToInt64() >> 16) & 0xFFFF), CursorPosition());
                    return;

                case Native.WM_DROPFILES:
                    string[] files = Native.QueryDropFiles(m.WParam);
                    Native.DragFinish(m.WParam);
                    if (FilesDropped != null) FilesDropped(this, new FilesDroppedEventArgs(files, CursorPosition()));
                    return;

                case Native.WM_DPICHANGED:
                    m.Result = IntPtr.Zero;   // trabajamos en píxeles físicos: se ignora el cambio sugerido
                    return;
            }
            base.WndProc(ref m);
        }

        private void BeginDrag(Point p)
        {
            if (Locked) return;
            dragCorner = CornerAt(p);
            mode = dragCorner >= 0 ? DragMode.Resize : DragMode.Move;
            dragStart = p;
            dragBounds = bounds;
            Native.SetCapture(Handle);
            Native.SetCursor(CursorAt(p).Handle);
        }

        private void DragTo(Point p)
        {
            int dx = p.X - dragStart.X, dy = p.Y - dragStart.Y;
            if (mode == DragMode.Move)
            {
                Rectangle r = ClampInto(new Rectangle(dragBounds.X + dx, dragBounds.Y + dy, dragBounds.Width, dragBounds.Height), monitor);
                MoveTo(r.Location);
                bounds = r;
                return;
            }

            // Redimensionar desde una esquina: la esquina opuesta queda fija y se respeta la proporción.
            bool right = dragCorner == 1 || dragCorner == 2, bottom = dragCorner >= 2;
            double sx = (dragBounds.Width + (right ? dx : -dx)) / (double)dragBounds.Width;
            double sy = (dragBounds.Height + (bottom ? dy : -dy)) / (double)dragBounds.Height;
            Size s = FitAspect(dragBounds.Width * Math.Max(sx, sy), monitor);
            int x = right ? dragBounds.Left : dragBounds.Right - s.Width;
            int y = bottom ? dragBounds.Top : dragBounds.Bottom - s.Height;
            Rectangle target = ClampInto(new Rectangle(x, y, s.Width, s.Height), monitor);
            Render(target, false);
            bounds = target;
        }

        private void EndDrag()
        {
            if (mode == DragMode.None) return;
            DragMode finished = mode;
            mode = DragMode.None;          // antes de soltar la captura: ReleaseCapture vuelve a entrar acá
            Native.ReleaseCapture();
            if (finished == DragMode.Resize) FinishInteraction();
            else if (bounds != dragBounds)
            {
                StoreLayout(bounds);
                RaiseChanged();
            }
        }

        private void Zoom(int wheelDelta, Point anchor)
        {
            Size s = FitAspect(bounds.Width * Math.Pow(WheelStep, wheelDelta / 120.0), monitor);
            double fx = (anchor.X - bounds.X) / (double)bounds.Width;   // el punto bajo el cursor queda fijo
            double fy = (anchor.Y - bounds.Y) / (double)bounds.Height;
            var target = new Rectangle((int)Math.Round(anchor.X - fx * s.Width), (int)Math.Round(anchor.Y - fy * s.Height), s.Width, s.Height);
            target = ClampInto(target, monitor);
            if (target == bounds) return;
            Render(target, false);
            bounds = target;
            settleTimer.Stop();
            settleTimer.Start();
        }

        /// <summary>Fin de un redimensionado: repintado en alta calidad, se libera la imagen decodificada y se guarda.</summary>
        private void FinishInteraction()
        {
            Render(bounds, true);
            StoreLayout(bounds);
            RaiseChanged();
        }

        // ------------------------------------------------------------------ dibujo

        /// <summary>
        /// Rápido (bilineal) mientras el usuario arrastra; bicúbico de alta calidad al terminar.
        /// En alta calidad se libera la imagen decodificada: en reposo el proceso no guarda píxeles.
        /// </summary>
        private void Render(Rectangle target, bool highQuality)
        {
            if (working == null) working = ImageLoader.Decode(File.ReadAllBytes(imagePath), Math.Max(monitor.Width, monitor.Height));
            try
            {
                using (var frame = new Bitmap(target.Width, target.Height, PixelFormat.Format32bppPArgb))
                {
                    using (var g = Graphics.FromImage(frame))
                    using (var attributes = new ImageAttributes())
                    {
                        g.CompositingMode = CompositingMode.SourceCopy;
                        g.InterpolationMode = highQuality ? InterpolationMode.HighQualityBicubic : InterpolationMode.Bilinear;
                        g.PixelOffsetMode = highQuality ? PixelOffsetMode.HighQuality : PixelOffsetMode.HighSpeed;
                        attributes.SetWrapMode(WrapMode.TileFlipXY);   // evita el halo en los bordes al escalar
                        g.DrawImage(working, new Rectangle(Point.Empty, target.Size), 0, 0, working.Width, working.Height,
                            GraphicsUnit.Pixel, attributes);
                    }
                    Present(frame, target);
                }
            }
            finally
            {
                if (highQuality)
                {
                    working.Dispose();
                    working = null;
                }
            }
        }

        private void Present(Bitmap frame, Rectangle target)
        {
            IntPtr screenDc = Native.GetDC(IntPtr.Zero);
            IntPtr memDc = Native.CreateCompatibleDC(screenDc);
            IntPtr hBitmap = frame.GetHbitmap(Color.FromArgb(0));
            IntPtr previous = Native.SelectObject(memDc, hBitmap);
            try
            {
                var dst = new Native.POINT(target.X, target.Y);
                var sz = new Native.SIZE(target.Width, target.Height);
                var src = new Native.POINT(0, 0);
                var blend = new Native.BLENDFUNCTION
                {
                    BlendOp = Native.AC_SRC_OVER,
                    SourceConstantAlpha = 255,
                    AlphaFormat = Native.AC_SRC_ALPHA
                };
                Native.UpdateLayeredWindow(Handle, screenDc, ref dst, ref sz, memDc, ref src, 0, ref blend, Native.ULW_ALPHA);
                renderedSize = target.Size;
            }
            finally
            {
                Native.SelectObject(memDc, previous);
                Native.DeleteObject(hBitmap);
                Native.DeleteDC(memDc);
                Native.ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        private void MoveTo(Point location)
        {
            Native.SetWindowPos(Handle, IntPtr.Zero, location.X, location.Y, 0, 0,
                Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        }

        // ------------------------------------------------------------------ geometría

        private void StoreLayout(Rectangle r)
        {
            bounds = r;
            layoutX = (r.X - monitor.X) / (double)monitor.Width;
            layoutY = (r.Y - monitor.Y) / (double)monitor.Height;
            layoutWidth = r.Width / (double)monitor.Width;
        }

        /// <summary>Tamaño con la proporción original, entre el mínimo y el tamaño del monitor.</summary>
        private Size FitAspect(double width, Rectangle area)
        {
            double ratio = naturalSize.Width / (double)naturalSize.Height;
            double minSide = MinSide * dpi / 96.0;
            double minWidth = ratio >= 1 ? minSide * ratio : minSide;
            double maxWidth = Math.Min(area.Width, area.Height * ratio);
            width = Math.Max(Math.Min(minWidth, maxWidth), Math.Min(width, maxWidth));
            return new Size(Math.Max(1, (int)Math.Round(width)), Math.Max(1, (int)Math.Round(width / ratio)));
        }

        private int CornerAt(Point p)
        {
            if (Locked) return -1;
            int zone = Math.Max(8, Math.Min((int)(CornerZone * dpi / 96), Math.Min(bounds.Width, bounds.Height) / 4));
            bool left = p.X < bounds.Left + zone, right = p.X >= bounds.Right - zone;
            bool top = p.Y < bounds.Top + zone, bottom = p.Y >= bounds.Bottom - zone;
            if (top && left) return 0;
            if (top && right) return 1;
            if (bottom && right) return 2;
            if (bottom && left) return 3;
            return -1;
        }

        private Cursor CursorAt(Point p)
        {
            if (Locked) return Cursors.Arrow;
            int corner = mode == DragMode.Resize ? dragCorner : mode == DragMode.Move ? -1 : CornerAt(p);
            if (corner == 0 || corner == 2) return Cursors.SizeNWSE;
            if (corner == 1 || corner == 3) return Cursors.SizeNESW;
            return Cursors.SizeAll;
        }

        private static Point CursorPosition()
        {
            Native.POINT p;
            Native.GetCursorPos(out p);
            return new Point(p.X, p.Y);
        }

        private static Rectangle ClampInto(Rectangle r, Rectangle area)
        {
            int x = Math.Max(area.Left, Math.Min(r.X, area.Right - r.Width));
            int y = Math.Max(area.Top, Math.Min(r.Y, area.Bottom - r.Height));
            return new Rectangle(x, y, r.Width, r.Height);
        }

        private void RaiseChanged()
        {
            if (Changed != null) Changed(this, EventArgs.Empty);
        }

        public void Dispose()
        {
            settleTimer.Dispose();
            if (Handle != IntPtr.Zero) DestroyHandle();
            if (working != null) working.Dispose();
            working = null;
        }
    }
}
