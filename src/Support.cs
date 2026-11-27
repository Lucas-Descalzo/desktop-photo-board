using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace DesktopPhotoBoard
{
    /// <summary>
    /// Registro en app.log dentro de la carpeta de datos. Se conserva la ejecución anterior (app.prev.log)
    /// y el archivo nunca supera ~1 MB, aunque la app quede abierta semanas.
    /// </summary>
    internal static class Log
    {
        private const long MaxBytes = 1024 * 1024;
        private static string path;
        private static int writes;

        public static string DataDirectory { get; private set; }

        public static void Init(string dataDirectory)
        {
            DataDirectory = dataDirectory;
            Directory.CreateDirectory(DataDirectory);
            path = Path.Combine(DataDirectory, "app.log");
            Rotate();
            string legacy = Path.Combine(DataDirectory, "poc.log");
            if (File.Exists(legacy)) File.Delete(legacy);
        }

        public static void Write(string format, params object[] args)
        {
            if (path == null) return;
            try
            {
                if (++writes % 200 == 0 && new FileInfo(path).Length > MaxBytes) Rotate();
                File.AppendAllText(path, DateTime.Now.ToString("dd/MM HH:mm:ss.fff") + "  " + string.Format(format, args) + Environment.NewLine);
            }
            catch (IOException)
            {
            }
        }

        private static void Rotate()
        {
            string previous = Path.Combine(DataDirectory, "app.prev.log");
            try
            {
                if (File.Exists(path))
                {
                    if (File.Exists(previous)) File.Delete(previous);
                    File.Move(path, previous);
                }
            }
            catch (IOException)
            {
            }
        }
    }

    /// <summary>Icono de bandeja dibujado en tiempo de ejecución (sin archivos .ico).</summary>
    internal static class TrayIcon
    {
        public static Icon Create()
        {
            int s = Math.Max(16, SystemInformation.SmallIconSize.Width);
            using (var bmp = new Bitmap(s, s, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Transparent);

                    var box = new RectangleF(s * 0.06f, s * 0.14f, s * 0.88f, s * 0.72f);
                    using (GraphicsPath frame = RoundedRect(box, s * 0.16f))
                    using (var blue = new SolidBrush(Color.FromArgb(255, 74, 140, 255)))
                    using (var white = new SolidBrush(Color.White))
                    {
                        g.FillPath(blue, frame);
                        g.SetClip(frame);
                        float d = s * 0.17f;
                        g.FillEllipse(white, box.Right - d - s * 0.13f, box.Top + s * 0.1f, d, d);
                        g.FillPolygon(white, new[]
                        {
                            new PointF(box.Left, box.Bottom),
                            new PointF(box.Left + box.Width * 0.34f, box.Top + box.Height * 0.36f),
                            new PointF(box.Left + box.Width * 0.58f, box.Top + box.Height * 0.70f),
                            new PointF(box.Left + box.Width * 0.72f, box.Top + box.Height * 0.52f),
                            new PointF(box.Right, box.Bottom)
                        });
                    }
                }
                IntPtr hIcon = bmp.GetHicon();
                try { return (Icon)Icon.FromHandle(hIcon).Clone(); }
                finally { Native.DestroyIcon(hIcon); }
            }
        }

        private static GraphicsPath RoundedRect(RectangleF r, float radius)
        {
            float d = radius * 2;
            var p = new GraphicsPath();
            p.AddArc(r.Left, r.Top, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Top, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }
}
