using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using Wic = System.Windows.Media.Imaging;
using WpfMedia = System.Windows.Media;

namespace DesktopPhotoBoard
{
    /// <summary>
    /// Decodifica con WIC (el mismo motor que usan el Explorador y la app Fotos): JPEG, PNG, GIF, BMP, TIFF,
    /// WebP y, si están instaladas las extensiones de Microsoft Store, HEIC/AVIF. Respeta la rotación EXIF.
    /// Cada imagen se guarda en memoria comprimida (bytes del archivo); solo se decodifica cuando hay que dibujarla.
    /// </summary>
    internal static class ImageLoader
    {
        private static readonly string[] Extensions =
            { ".jpg", ".jpeg", ".jfif", ".png", ".bmp", ".gif", ".webp", ".tif", ".tiff", ".heic", ".avif" };

        public static bool IsImageFile(string path)
        {
            string ext = Path.GetExtension(path);
            return ext != null && Extensions.Contains(ext.ToLowerInvariant());
        }

        /// <summary>Tamaño real de la imagen (ya rotada según EXIF), leyendo solo la cabecera. Lanza excepción si no es una imagen válida.</summary>
        public static Size Probe(byte[] data)
        {
            using (var stream = new MemoryStream(data, false))
            {
                var decoder = Wic.BitmapDecoder.Create(stream, Wic.BitmapCreateOptions.DelayCreation, Wic.BitmapCacheOption.None);
                Wic.BitmapFrame frame = decoder.Frames[0];
                int orientation = ReadOrientation(frame);
                return orientation >= 5
                    ? new Size(frame.PixelHeight, frame.PixelWidth)
                    : new Size(frame.PixelWidth, frame.PixelHeight);
            }
        }

        /// <summary>Decodifica a un Bitmap premultiplicado cuyo lado mayor no supera maxDimension.</summary>
        public static Bitmap Decode(byte[] data, int maxDimension)
        {
            using (var stream = new MemoryStream(data, false))
            {
                var decoder = Wic.BitmapDecoder.Create(stream, Wic.BitmapCreateOptions.None, Wic.BitmapCacheOption.OnLoad);
                Wic.BitmapSource frame = decoder.Frames[0];
                int orientation = ReadOrientation(frame);

                Wic.BitmapSource pixels = frame;
                int longest = Math.Max(frame.PixelWidth, frame.PixelHeight);
                if (maxDimension > 0 && longest > maxDimension)
                {
                    double s = (double)maxDimension / longest;
                    pixels = new Wic.TransformedBitmap(pixels, new WpfMedia.ScaleTransform(s, s));
                }
                pixels = new Wic.FormatConvertedBitmap(pixels, WpfMedia.PixelFormats.Pbgra32, null, 0);

                int w = pixels.PixelWidth, h = pixels.PixelHeight;
                var bitmap = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
                BitmapData bits = bitmap.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                try
                {
                    pixels.CopyPixels(System.Windows.Int32Rect.Empty, bits.Scan0, bits.Stride * h, bits.Stride);
                }
                finally
                {
                    bitmap.UnlockBits(bits);
                }

                ApplyOrientation(bitmap, orientation);
                return bitmap;
            }
        }

        /// <summary>
        /// Convierte un DIB del portapapeles (CF_DIB) a PNG. Muchas apps ponen DIB de 32 bits con el canal alfa en cero:
        /// en ese caso se trata como opaco, si no la imagen sería invisible.
        /// </summary>
        public static byte[] DibToPng(byte[] dib)
        {
            int headerSize = BitConverter.ToInt32(dib, 0);
            int bitCount = BitConverter.ToInt16(dib, 14);
            int compression = BitConverter.ToInt32(dib, 16);
            int colorsUsed = BitConverter.ToInt32(dib, 32);
            int masks = headerSize == 40 && compression == 3 ? 12 : headerSize == 40 && compression == 6 ? 16 : 0;
            int palette = colorsUsed != 0 ? colorsUsed : (bitCount <= 8 ? 1 << bitCount : 0);

            var file = new byte[14 + dib.Length];       // BITMAPFILEHEADER + DIB = archivo .bmp
            file[0] = (byte)'B';
            file[1] = (byte)'M';
            BitConverter.GetBytes(file.Length).CopyTo(file, 2);
            BitConverter.GetBytes(14 + headerSize + masks + palette * 4).CopyTo(file, 10);
            Buffer.BlockCopy(dib, 0, file, 14, dib.Length);

            using (var stream = new MemoryStream(file, false))
            {
                Wic.BitmapSource source = Wic.BitmapDecoder.Create(stream, Wic.BitmapCreateOptions.None, Wic.BitmapCacheOption.OnLoad).Frames[0];
                if (IsAlphaEmpty(source))
                    source = new Wic.FormatConvertedBitmap(source, WpfMedia.PixelFormats.Bgr32, null, 0);
                return EncodePng(source);
            }
        }

        private static byte[] EncodePng(Wic.BitmapSource source)
        {
            var encoder = new Wic.PngBitmapEncoder();
            encoder.Frames.Add(Wic.BitmapFrame.Create(source));
            using (var output = new MemoryStream())
            {
                encoder.Save(output);
                return output.ToArray();
            }
        }

        private static bool IsAlphaEmpty(Wic.BitmapSource source)
        {
            WpfMedia.PixelFormat f = source.Format;
            if (f != WpfMedia.PixelFormats.Bgra32 && f != WpfMedia.PixelFormats.Pbgra32) return false;
            int stride = source.PixelWidth * 4;
            var pixels = new byte[stride * source.PixelHeight];
            source.CopyPixels(pixels, stride, 0);
            for (int i = 3; i < pixels.Length; i += 4)
                if (pixels[i] != 0) return false;
            return true;
        }

        private static int ReadOrientation(Wic.BitmapSource frame)
        {
            try
            {
                var metadata = frame.Metadata as Wic.BitmapMetadata;
                if (metadata == null) return 1;
                object value = metadata.GetQuery("System.Photo.Orientation");
                if (value is ushort) return (ushort)value;
            }
            catch (Exception)
            {
                // Formato sin metadatos EXIF: se deja como está.
            }
            return 1;
        }

        private static void ApplyOrientation(Bitmap bitmap, int orientation)
        {
            switch (orientation)
            {
                case 2: bitmap.RotateFlip(RotateFlipType.RotateNoneFlipX); break;
                case 3: bitmap.RotateFlip(RotateFlipType.Rotate180FlipNone); break;
                case 4: bitmap.RotateFlip(RotateFlipType.Rotate180FlipX); break;
                case 5: bitmap.RotateFlip(RotateFlipType.Rotate90FlipX); break;
                case 6: bitmap.RotateFlip(RotateFlipType.Rotate90FlipNone); break;
                case 7: bitmap.RotateFlip(RotateFlipType.Rotate270FlipX); break;
                case 8: bitmap.RotateFlip(RotateFlipType.Rotate270FlipNone); break;
            }
        }
    }
}
