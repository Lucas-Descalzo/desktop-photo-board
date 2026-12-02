using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace DesktopPhotoBoard
{
    // ------------------------------------------------------------------ modelo guardado en board.json

    internal sealed class BoardData
    {
        public int Version { get; set; }
        public BoardMonitor Monitor { get; set; }
        public List<BoardItem> Items { get; set; }      // de abajo hacia arriba (orden de superposición)
    }

    internal sealed class BoardMonitor
    {
        public string DevicePath { get; set; }          // monitor + puerto
        public string EdidId { get; set; }              // modelo (respaldo si cambia de puerto)
        public string Name { get; set; }
    }

    internal sealed class BoardItem
    {
        public string File { get; set; }                // nombre dentro de images\
        public int NaturalWidth { get; set; }
        public int NaturalHeight { get; set; }
        public double X { get; set; }                   // fracciones del monitor (0..1): independientes de la resolución
        public double Y { get; set; }
        public double Width { get; set; }
        public bool Locked { get; set; }
    }

    /// <summary>
    /// Persistencia local: %LOCALAPPDATA%\DesktopPhotoBoard\board.json + images\ (copias de las fotos).
    /// Escritura atómica: se escribe un temporal y se reemplaza de una vez, dejando board.json.bak.
    /// </summary>
    internal sealed class BoardStore
    {
        private readonly string boardPath;
        private readonly string imagesDir;

        public BoardStore(string dataDirectory)
        {
            boardPath = Path.Combine(dataDirectory, "board.json");
            imagesDir = Path.Combine(dataDirectory, "images");
            Directory.CreateDirectory(imagesDir);
        }

        public BoardData Load()
        {
            var empty = new BoardData { Version = 1, Items = new List<BoardItem>() };
            if (!File.Exists(boardPath)) return empty;
            try
            {
                var data = new JavaScriptSerializer().Deserialize<BoardData>(File.ReadAllText(boardPath, Encoding.UTF8));
                if (data == null) return empty;
                if (data.Items == null) data.Items = new List<BoardItem>();
                return data;
            }
            catch (Exception ex)
            {
                // Archivo dañado: se aparta (no se pisa) y se intenta con la copia de respaldo.
                string aside = boardPath + ".damaged-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                Log.Write("board.json ilegible ({0}); se movió a {1}", ex.Message, Path.GetFileName(aside));
                File.Move(boardPath, aside);
                string backup = boardPath + ".bak";
                if (File.Exists(backup))
                {
                    File.Copy(backup, boardPath);
                    return Load();
                }
                return empty;
            }
        }

        public void Save(BoardData data)
        {
            string json = new JavaScriptSerializer().Serialize(data);
            string temp = boardPath + ".tmp";
            File.WriteAllText(temp, json, new UTF8Encoding(false));
            if (File.Exists(boardPath)) File.Replace(temp, boardPath, boardPath + ".bak");
            else File.Move(temp, boardPath);
        }

        /// <summary>Guarda una copia de la imagen (nombre = huella del contenido, así no se duplica) y devuelve su ruta.</summary>
        public string ImportImage(byte[] data)
        {
            string name;
            using (var sha = SHA256.Create())
                name = BitConverter.ToString(sha.ComputeHash(data), 0, 10).Replace("-", "").ToLowerInvariant() + SniffExtension(data);
            string path = Path.Combine(imagesDir, name);
            if (!File.Exists(path))
            {
                File.WriteAllBytes(path + ".tmp", data);
                File.Move(path + ".tmp", path);
            }
            return path;
        }

        public string PathOf(string fileName)
        {
            return Path.Combine(imagesDir, Path.GetFileName(fileName));
        }

        /// <summary>Borra la copia si ninguna otra imagen del tablero la usa.</summary>
        public void DeleteIfUnused(string path, IEnumerable<string> pathsInUse)
        {
            if (pathsInUse.Any(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase))) return;
            try
            {
                File.Delete(path);
            }
            catch (IOException ex)
            {
                Log.Write("No se pudo borrar {0}: {1}", Path.GetFileName(path), ex.Message);
            }
        }

        private static string SniffExtension(byte[] d)
        {
            if (d.Length >= 4 && d[0] == 0x89 && d[1] == 0x50 && d[2] == 0x4E && d[3] == 0x47) return ".png";
            if (d.Length >= 3 && d[0] == 0xFF && d[1] == 0xD8 && d[2] == 0xFF) return ".jpg";
            if (d.Length >= 3 && d[0] == 0x47 && d[1] == 0x49 && d[2] == 0x46) return ".gif";
            if (d.Length >= 2 && d[0] == 0x42 && d[1] == 0x4D) return ".bmp";
            if (d.Length >= 12 && Encoding.ASCII.GetString(d, 0, 4) == "RIFF" && Encoding.ASCII.GetString(d, 8, 4) == "WEBP") return ".webp";
            if (d.Length >= 4 && ((d[0] == 0x49 && d[1] == 0x49) || (d[0] == 0x4D && d[1] == 0x4D))) return ".tif";
            return ".img";
        }
    }

    /// <summary>
    /// Inicio automático, para este usuario y sin permisos de administrador:
    ///  - HKCU\...\Run abre la app al iniciar sesión.
    ///  - Una tarea programada la vuelve a abrir cada 15 minutos por si se cerró. Si ya está abierta,
    ///    la segunda copia sale al instante (instancia única), así que el costo es despreciable.
    /// Las dos cosas se activan y desactivan juntas desde "Iniciar con Windows".
    /// </summary>
    internal static class AutoStart
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "DesktopPhotoBoard";
        private const string TaskName = "DesktopPhotoBoard";

        private static string Command
        {
            get { return "\"" + System.Windows.Forms.Application.ExecutablePath + "\""; }
        }

        public static bool IsEnabled
        {
            get
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey))
                {
                    var value = key == null ? null : key.GetValue(ValueName) as string;
                    return value != null && string.Equals(value, Command, StringComparison.OrdinalIgnoreCase);
                }
            }
        }

        public static void Set(bool enabled)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (enabled) key.SetValue(ValueName, Command);
                else key.DeleteValue(ValueName, false);
            }
            Log.Write("Inicio con Windows: {0}", enabled ? "activado" : "desactivado");
            if (enabled) CreateWatchdog();
            else Log.Write("Tarea de reapertura eliminada: código {0}", Schtasks("/Delete /TN \"" + TaskName + "\" /F"));
        }

        /// <summary>Al arrancar: si el inicio automático está activo pero falta la tarea (versiones anteriores), se crea.</summary>
        public static void EnsureWatchdog()
        {
            if (IsEnabled && Schtasks("/Query /TN \"" + TaskName + "\"") != 0) CreateWatchdog();
        }

        private static void CreateWatchdog()
        {
            // Valores por defecto del Programador de tareas que acá NO sirven y se cambian:
            // límite de ejecución de 72 h (cerraría la app a los 3 días) y no arrancar a batería.
            string xml =
                "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
                "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
                "  <RegistrationInfo><Description>Reabre Desktop Photo Board si se cerró. Si ya está abierto, no hace nada.</Description></RegistrationInfo>\r\n" +
                "  <Triggers><TimeTrigger>\r\n" +
                "    <Repetition><Interval>PT15M</Interval><StopAtDurationEnd>false</StopAtDurationEnd></Repetition>\r\n" +
                "    <StartBoundary>" + DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss") + "</StartBoundary><Enabled>true</Enabled>\r\n" +
                "  </TimeTrigger></Triggers>\r\n" +
                "  <Principals><Principal id=\"Author\"><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>\r\n" +
                "  <Settings>\r\n" +
                "    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
                "    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +
                "    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +
                "    <AllowHardTerminate>false</AllowHardTerminate>\r\n" +
                "    <StartWhenAvailable>false</StartWhenAvailable>\r\n" +
                "    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>\r\n" +
                "    <IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>\r\n" +
                "    <AllowStartOnDemand>true</AllowStartOnDemand>\r\n" +
                "    <Enabled>true</Enabled>\r\n" +
                "    <Hidden>false</Hidden>\r\n" +
                "    <RunOnlyIfIdle>false</RunOnlyIfIdle>\r\n" +
                "    <WakeToRun>false</WakeToRun>\r\n" +
                "    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n" +
                "    <Priority>4</Priority>\r\n" +
                "  </Settings>\r\n" +
                "  <Actions Context=\"Author\"><Exec><Command>" +
                System.Security.SecurityElement.Escape(System.Windows.Forms.Application.ExecutablePath) +
                "</Command></Exec></Actions>\r\n" +
                "</Task>\r\n";

            string file = Path.Combine(Path.GetTempPath(), "DesktopPhotoBoard-task.xml");
            try
            {
                File.WriteAllText(file, xml, Encoding.Unicode);
                int code = Schtasks("/Create /TN \"" + TaskName + "\" /XML \"" + file + "\" /F");
                Log.Write("Tarea de reapertura (cada 15 min): {0}", code == 0 ? "creada" : "error " + code);
            }
            catch (Exception ex)
            {
                Log.Write("No se pudo crear la tarea de reapertura: {0}", ex.Message);
            }
            finally
            {
                try { File.Delete(file); } catch (IOException) { }
            }
        }

        private static int Schtasks(string arguments)
        {
            var info = new System.Diagnostics.ProcessStartInfo("schtasks.exe", arguments)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using (var p = System.Diagnostics.Process.Start(info))
            {
                p.StandardOutput.ReadToEnd();
                p.StandardError.ReadToEnd();
                p.WaitForExit(15000);
                return p.ExitCode;
            }
        }
    }
}
