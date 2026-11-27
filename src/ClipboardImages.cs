using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace DesktopPhotoBoard
{
    /// <summary>
    /// Lee imágenes del portapapeles en el orden que conserva más calidad:
    ///  1. archivos copiados en el Explorador (el archivo original),
    ///  2. formato "PNG" (navegadores, Recortes; conserva la transparencia),
    ///  3. DIB (cualquier otra app; se convierte a PNG).
    /// </summary>
    internal static class ClipboardImages
    {
        private static readonly uint CF_PNG = Native.RegisterClipboardFormat("PNG");

        /// <summary>Chequeo rápido, apto para el hook de teclado: no decodifica nada.</summary>
        public static bool HasImage()
        {
            if (Native.IsClipboardFormatAvailable(CF_PNG) || Native.IsClipboardFormatAvailable(Native.CF_DIB) ||
                Native.IsClipboardFormatAvailable(Native.CF_DIBV5) || Native.IsClipboardFormatAvailable(Native.CF_BITMAP))
                return true;
            if (!Native.IsClipboardFormatAvailable(Native.CF_HDROP) || !Native.OpenClipboard(IntPtr.Zero)) return false;
            try
            {
                IntPtr hDrop = Native.GetClipboardData(Native.CF_HDROP);
                return hDrop != IntPtr.Zero && Native.QueryDropFiles(hDrop).Any(ImageLoader.IsImageFile);
            }
            finally
            {
                Native.CloseClipboard();
            }
        }

        public static List<byte[]> Read()
        {
            var images = new List<byte[]>();
            IDataObject data = Clipboard.GetDataObject();
            if (data == null) return images;

            var files = data.GetData(DataFormats.FileDrop) as string[];
            if (files != null)
            {
                foreach (string file in files.Where(ImageLoader.IsImageFile))
                    images.Add(File.ReadAllBytes(file));
                if (images.Count > 0) return images;
            }

            var png = data.GetData("PNG") as MemoryStream;
            if (png != null)
            {
                images.Add(png.ToArray());
                return images;
            }

            var dib = data.GetData(DataFormats.Dib) as MemoryStream;
            if (dib != null) images.Add(ImageLoader.DibToPng(dib.ToArray()));
            return images;
        }
    }
}
