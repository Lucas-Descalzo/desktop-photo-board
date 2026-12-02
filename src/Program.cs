using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace DesktopPhotoBoard
{
    internal static class Program
    {
        // Uso:
        //   DesktopPhotoBoard.exe                      → arranca vacío; se agregan imágenes con Ctrl+V o desde la bandeja
        //   DesktopPhotoBoard.exe a.png b.jpg          → arranca con esas imágenes
        //   DesktopPhotoBoard.exe --monitor SAM707D    → forzar monitor (id EDID, nombre, DISPLAYn o parte de la ruta)
        //   DesktopPhotoBoard.exe --list               → solo listar monitores
        //   DesktopPhotoBoard.exe --data <carpeta>     → otra carpeta de datos (pruebas)
        [STAThread]
        private static int Main(string[] args)
        {
            bool listOnly = false;
            string monitorQuery = null;
            string dataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopPhotoBoard");
            var files = new List<string>();
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--list") listOnly = true;
                else if (args[i] == "--monitor" && i + 1 < args.Length) monitorQuery = args[++i];
                else if (args[i] == "--data" && i + 1 < args.Length) dataDirectory = Path.GetFullPath(args[++i]);
                else files.Add(Path.GetFullPath(args[i]));
            }

            if (listOnly)
            {
                if (Native.AttachConsole(-1))
                {
                    Console.WriteLine();
                    foreach (MonitorInfo m in MonitorService.GetMonitors()) Console.WriteLine(m);
                }
                return 0;
            }

            bool firstInstance;
            string mutexName = @"Local\DesktopPhotoBoard-" + dataDirectory.ToLowerInvariant().GetHashCode().ToString("X8");
            using (new Mutex(true, mutexName, out firstInstance))
            {
                // Una segunda copia (por ejemplo la que lanza la tarea cada 15 min) sale sin tocar nada,
                // ni siquiera el registro: rotarlo borraría el historial de la copia que está funcionando.
                if (!firstInstance) return 1;

                Log.Init(dataDirectory);
                Log.Write("Inicio (versión {0}, proceso {1})", Application.ProductVersion, System.Diagnostics.Process.GetCurrentProcess().Id);
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e) { Log.Write("ERROR: {0}", e.Exception); };
                AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
                {
                    Log.Write("ERROR FATAL: {0}", e.ExceptionObject);
                };

                var monitors = MonitorService.GetMonitors();
                Log.Write("Monitores detectados: {0}", monitors.Count);
                foreach (MonitorInfo m in monitors) Log.Write("  {0}", m);

                try
                {
                    Application.Run(new BoardController(new BoardStore(dataDirectory), files, monitorQuery));
                }
                catch (Exception ex)
                {
                    Log.Write("ERROR fatal: {0}", ex);
                    MessageBox.Show(ex.Message, "Desktop Photo Board");
                    return 3;
                }
            }
            return 0;
        }
    }
}
