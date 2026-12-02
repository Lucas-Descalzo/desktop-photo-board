using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace DesktopPhotoBoard
{
    /// <summary>
    /// Orquesta la app: monitor objetivo, colección de imágenes (con su orden de superposición),
    /// pegado/arrastre de imágenes, guardado automático y reacción a cambios del sistema.
    /// </summary>
    internal sealed class BoardController : ApplicationContext
    {
        private const double NewImageFraction = 0.40;   // una imagen nueva ocupa como máximo 40 % del área útil
        private const int CascadeStep = 32;              // separación al agregar varias de una vez

        private const int CmdFront = 1, CmdBack = 2, CmdReset = 3, CmdLock = 4, CmdDelete = 5;

        private readonly BoardStore store;
        private string targetDevicePath;   // identidad del monitor elegido (estable)
        private string targetEdidId;       // respaldo si se conecta en otro puerto
        private string targetName;
        private readonly string monitorQuery;
        private MonitorInfo monitor;       // null mientras está desconectado
        private IntPtr owner;

        private readonly List<StickerWindow> stickers = new List<StickerWindow>();   // de abajo hacia arriba
        private readonly Timer settleTimer;
        private readonly Timer saveTimer;
        private readonly MessageWindow messages;
        private readonly PasteHook pasteHook;
        private readonly NotifyIcon tray;
        private bool reattachPending;
        private bool dirty;

        public BoardController(BoardStore store, IList<string> initialFiles, string monitorQuery)
        {
            this.store = store;
            this.monitorQuery = monitorQuery;

            // Los cambios de pantalla llegan en ráfagas: se reacciona al instante y otra vez cuando se estabiliza.
            settleTimer = new Timer { Interval = 800 };
            settleTimer.Tick += OnSettled;
            // Guardado automático: medio segundo después del último cambio.
            saveTimer = new Timer { Interval = 500 };
            saveTimer.Tick += delegate { saveTimer.Stop(); Save(); };

            messages = new MessageWindow();
            messages.DisplayChanged += delegate { Reconcile(); RestartSettleTimer(); };
            messages.ShellRestarted += delegate { reattachPending = true; RestartSettleTimer(); };
            messages.PasteRequested += PasteFromClipboard;

            var menu = new ContextMenu();
            menu.Popup += delegate { BuildTrayMenu(menu); };
            BuildTrayMenu(menu);
            tray = new NotifyIcon { Icon = TrayIcon.Create(), Text = "Desktop Photo Board", ContextMenu = menu, Visible = true };

            LoadBoard();
            AttachToDesktop();
            Reconcile();
            pasteHook = new PasteHook(IsOnTarget, messages.PostPaste);

            if (initialFiles.Count > 0) AddFiles(initialFiles, MonitorCenter());
            AutoStart.EnsureWatchdog();
            TrimMemory();
        }

        // ------------------------------------------------------------------ guardar y cargar

        private void LoadBoard()
        {
            BoardData data = store.Load();
            if (monitorQuery == null && data.Monitor != null && data.Monitor.DevicePath != null)
            {
                targetDevicePath = data.Monitor.DevicePath;
                targetEdidId = data.Monitor.EdidId;
                targetName = data.Monitor.Name;
                Log.Write("Monitor guardado: {0} ({1})", targetName, targetEdidId);
            }

            foreach (BoardItem item in data.Items)
            {
                string path = store.PathOf(item.File);
                if (!File.Exists(path))
                {
                    Log.Write("Falta la imagen {0}: se omite", item.File);
                    continue;
                }
                var natural = new Size(item.NaturalWidth, item.NaturalHeight);
                if (natural.Width <= 0 || natural.Height <= 0) natural = ImageLoader.Probe(File.ReadAllBytes(path));
                StickerWindow s = CreateSticker(path, natural);
                s.SetLayout(item.X, item.Y, item.Width);
                s.Locked = item.Locked;
                stickers.Add(s);
            }
            Log.Write("Composición cargada: {0} imágenes", stickers.Count);
        }

        private void MarkDirty()
        {
            dirty = true;
            saveTimer.Stop();
            saveTimer.Start();
        }

        private void Save()
        {
            if (!dirty) return;
            var data = new BoardData
            {
                Version = 1,
                Monitor = targetDevicePath == null ? null : new BoardMonitor { DevicePath = targetDevicePath, EdidId = targetEdidId, Name = targetName },
                Items = stickers.Select(s => new BoardItem
                {
                    File = Path.GetFileName(s.ImagePath),
                    NaturalWidth = s.NaturalSize.Width,
                    NaturalHeight = s.NaturalSize.Height,
                    X = Math.Round(s.LayoutX, 6),
                    Y = Math.Round(s.LayoutY, 6),
                    Width = Math.Round(s.LayoutWidth, 6),
                    Locked = s.Locked
                }).ToList()
            };
            try
            {
                store.Save(data);
                dirty = false;
                Log.Write("Guardado: {0} imágenes", data.Items.Count);
            }
            catch (Exception ex)
            {
                Log.Write("ERROR al guardar: {0}", ex.Message);
            }
            TrimMemory();
        }

        /// <summary>
        /// Tras una ráfaga de trabajo (cargar, agregar, redimensionar) quedan buffers de decodificación sin recolectar.
        /// La app pasa casi todo el tiempo inactiva: conviene liberarlos ya en vez de esperar al recolector.
        /// </summary>
        private static void TrimMemory()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }

        // ------------------------------------------------------------------ agregar imágenes

        private void PasteFromClipboard(Point center)
        {
            List<byte[]> images;
            try
            {
                images = ClipboardImages.Read();
            }
            catch (Exception ex)
            {
                Log.Write("No se pudo leer el portapapeles: {0}", ex.Message);
                return;
            }
            if (images.Count == 0)
            {
                Notify("El portapapeles no tiene ninguna imagen.");
                return;
            }
            for (int i = 0; i < images.Count; i++)
                AddImage(images[i], Cascade(center, i), "portapapeles");
            StickerWindow.Restack(stickers);
        }

        private void AddFromDialog()
        {
            using (var dialog = new OpenFileDialog())
            {
                dialog.Title = "Agregar imágenes";
                dialog.Multiselect = true;
                dialog.Filter = "Imágenes|*.jpg;*.jpeg;*.jfif;*.png;*.bmp;*.gif;*.webp;*.tif;*.tiff;*.heic;*.avif|Todos los archivos|*.*";
                if (dialog.ShowDialog() == DialogResult.OK) AddFiles(dialog.FileNames, MonitorCenter());
            }
        }

        private void AddFiles(IList<string> files, Point center)
        {
            int n = 0;
            foreach (string file in files.Where(ImageLoader.IsImageFile))
            {
                byte[] data;
                try
                {
                    data = File.ReadAllBytes(file);
                }
                catch (Exception ex)
                {
                    Log.Write("No se pudo leer {0}: {1}", file, ex.Message);
                    continue;
                }
                if (AddImage(data, Cascade(center, n), Path.GetFileName(file))) n++;
            }
            if (n > 0) StickerWindow.Restack(stickers);
        }

        private bool AddImage(byte[] data, Point center, string origin)
        {
            if (monitor == null || owner == IntPtr.Zero)
            {
                Notify("El monitor externo no está conectado.");
                return false;
            }

            Size natural;
            string path;
            try
            {
                natural = ImageLoader.Probe(data);
                path = store.ImportImage(data);
            }
            catch (Exception ex)
            {
                Log.Write("Imagen inválida ({0}): {1}", origin, ex.Message);
                Notify("No se pudo abrir la imagen.");
                return false;
            }

            StickerWindow sticker = CreateSticker(path, natural);
            sticker.InitializeAt(monitor, center, NewImageFraction);
            sticker.EnsureCreated(owner);
            sticker.PlaceOn(monitor);
            stickers.Add(sticker);           // quien llama reordena una sola vez al final (Restack)
            MarkDirty();
            Log.Write("Agregada imagen #{0} ({1}, {2}x{3}, {4:N0} KB): {5}", stickers.Count, origin,
                natural.Width, natural.Height, data.Length / 1024.0, sticker.ScreenBounds);
            return true;
        }

        private StickerWindow CreateSticker(string path, Size natural)
        {
            var sticker = new StickerWindow(path, natural);
            sticker.MenuRequested += delegate { ShowStickerMenu(sticker); };
            sticker.FilesDropped += delegate(object s, FilesDroppedEventArgs e) { AddFiles(e.Files, e.Point); };
            sticker.Changed += delegate { MarkDirty(); };
            return sticker;
        }

        // ------------------------------------------------------------------ menú de cada imagen

        private void ShowStickerMenu(StickerWindow sticker)
        {
            IntPtr menu = Native.CreatePopupMenu();
            Native.AppendMenu(menu, Native.MF_STRING, (IntPtr)CmdFront, "Traer al frente");
            Native.AppendMenu(menu, Native.MF_STRING, (IntPtr)CmdBack, "Enviar al fondo");
            Native.AppendMenu(menu, Native.MF_STRING, (IntPtr)CmdReset, "Restablecer tamaño");
            Native.AppendMenu(menu, sticker.Locked ? Native.MF_CHECKED : Native.MF_STRING, (IntPtr)CmdLock, "Bloquear");
            Native.AppendMenu(menu, Native.MF_SEPARATOR, IntPtr.Zero, null);
            Native.AppendMenu(menu, Native.MF_STRING, (IntPtr)CmdDelete, "Eliminar");

            // Un menú emergente necesita una ventana en primer plano para cerrarse al hacer clic afuera.
            // Se usa la ventana invisible y después se devuelve el foco a quien lo tenía.
            IntPtr previous = Native.GetForegroundWindow();
            Native.SetForegroundWindow(messages.Handle);
            Native.POINT p;
            Native.GetCursorPos(out p);
            int command = Native.TrackPopupMenuEx(menu, Native.TPM_RETURNCMD | Native.TPM_RIGHTBUTTON | Native.TPM_NONOTIFY,
                p.X, p.Y, messages.Handle, IntPtr.Zero);
            Native.DestroyMenu(menu);
            if (previous != IntPtr.Zero) Native.SetForegroundWindow(previous);

            switch (command)
            {
                case CmdFront:
                    stickers.Remove(sticker);
                    stickers.Add(sticker);
                    StickerWindow.Restack(stickers);
                    break;
                case CmdBack:
                    stickers.Remove(sticker);
                    stickers.Insert(0, sticker);
                    StickerWindow.Restack(stickers);
                    break;
                case CmdReset:
                    sticker.ResetSize();
                    break;
                case CmdLock:
                    sticker.Locked = !sticker.Locked;
                    break;
                case CmdDelete:
                    stickers.Remove(sticker);
                    sticker.Dispose();
                    store.DeleteIfUnused(sticker.ImagePath, stickers.Select(s => s.ImagePath));
                    Log.Write("Imagen eliminada; quedan {0}", stickers.Count);
                    break;
                default:
                    return;
            }
            MarkDirty();
        }

        // ------------------------------------------------------------------ bandeja del sistema

        private void BuildTrayMenu(ContextMenu menu)
        {
            menu.MenuItems.Clear();
            menu.MenuItems.Add("Pegar imagen", delegate { PasteFromClipboard(MonitorCenter()); });
            menu.MenuItems.Add("Agregar imágenes…", delegate { AddFromDialog(); });
            menu.MenuItems.Add("-");

            var monitorMenu = new MenuItem("Monitor");
            bool targetListed = false;
            foreach (MonitorInfo m in MonitorService.GetMonitors().Where(x => !x.IsInternal && x.DevicePath != null))
            {
                MonitorInfo choice = m;
                bool isTarget = monitor != null && string.Equals(m.DevicePath, monitor.DevicePath, StringComparison.OrdinalIgnoreCase);
                targetListed |= isTarget;
                monitorMenu.MenuItems.Add(new MenuItem(m.Label + "  (" + m.Connection + ", " + m.Bounds.Width + "×" + m.Bounds.Height + ")",
                    delegate { ChooseMonitor(choice); }) { Checked = isTarget, RadioCheck = true });
            }
            if (!targetListed && targetName != null)
                monitorMenu.MenuItems.Add(new MenuItem(targetName + "  (desconectado)") { Checked = true, RadioCheck = true, Enabled = false });
            if (monitorMenu.MenuItems.Count == 0)
                monitorMenu.MenuItems.Add(new MenuItem("No hay monitores externos") { Enabled = false });
            menu.MenuItems.Add(monitorMenu);

            menu.MenuItems.Add(new MenuItem("Iniciar con Windows", delegate { AutoStart.Set(!AutoStart.IsEnabled); })
            {
                Checked = AutoStart.IsEnabled
            });
            menu.MenuItems.Add(new MenuItem("Abrir carpeta de datos", delegate
            {
                System.Diagnostics.Process.Start("explorer.exe", "\"" + Log.DataDirectory + "\"");
            }));
            menu.MenuItems.Add("-");
            menu.MenuItems.Add("Salir", delegate { ExitThread(); });
        }

        private void ChooseMonitor(MonitorInfo m)
        {
            targetDevicePath = m.DevicePath;
            targetEdidId = m.EdidId;
            targetName = m.Label;
            Log.Write("Monitor elegido desde la bandeja: {0}", m.Label);
            Reconcile();
            MarkDirty();
        }

        // ------------------------------------------------------------------ monitor y escritorio

        private void AttachToDesktop()
        {
            string how;
            owner = DesktopHost.FindIconLayerOwner(out how);
            Log.Write("Escritorio: {0} (owner 0x{1:X})", how, owner.ToInt64());
            if (owner == IntPtr.Zero)
            {
                reattachPending = true;   // Explorer todavía no está listo: reintentar
                RestartSettleTimer();
                return;
            }
            foreach (StickerWindow s in stickers) s.EnsureCreated(owner);
        }

        private MonitorInfo Resolve(List<MonitorInfo> monitors)
        {
            MonitorInfo m = targetDevicePath != null
                ? MonitorService.Match(monitors, targetDevicePath, targetEdidId)
                : MonitorService.Select(monitors, monitorQuery);

            if (m != null && targetDevicePath == null && m.DevicePath != null)
            {
                targetDevicePath = m.DevicePath;
                targetEdidId = m.EdidId;
                targetName = m.Label;
                Log.Write("Monitor objetivo: {0} ({1}, {2})", m.Label, m.EdidId, m.Connection);
                MarkDirty();
            }
            return m;
        }

        private void Reconcile()
        {
            MonitorInfo m = Resolve(MonitorService.GetMonitors());
            if (m == null)
            {
                if (monitor != null) Log.Write("Monitor objetivo desconectado: {0} imágenes ocultas", stickers.Count);
                monitor = null;
                foreach (StickerWindow s in stickers) s.Hide();
                SetTrayText("Desktop Photo Board — monitor desconectado");
                return;
            }

            if (monitor == null && stickers.Count > 0)
                Log.Write("Monitor {0} disponible ({1}x{2}): mostrando {3} imágenes", m.Label, m.Bounds.Width, m.Bounds.Height, stickers.Count);
            bool reappeared = monitor == null;
            monitor = m;
            foreach (StickerWindow s in stickers) s.PlaceOn(m);
            StickerWindow.Restack(stickers);
            if (reappeared) TrimMemory();
            SetTrayText("Desktop Photo Board — " + stickers.Count + " imágenes en " + m.Label);
        }

        private void SetTrayText(string text)
        {
            tray.Text = text.Length > 63 ? text.Substring(0, 63) : text;   // límite de Windows
        }

        private bool IsOnTarget(Point p)
        {
            return monitor != null && monitor.Bounds.Contains(p);
        }

        private Point MonitorCenter()
        {
            if (monitor == null) return Point.Empty;
            Rectangle w = monitor.WorkArea;
            return new Point(w.X + w.Width / 2, w.Y + w.Height / 2);
        }

        private static Point Cascade(Point center, int index)
        {
            return new Point(center.X + index * CascadeStep, center.Y + index * CascadeStep);
        }

        private void Notify(string text)
        {
            Log.Write(text);
            tray.ShowBalloonTip(3000, "Desktop Photo Board", text, ToolTipIcon.None);
        }

        private void RestartSettleTimer()
        {
            settleTimer.Stop();
            settleTimer.Start();
        }

        private void OnSettled(object sender, EventArgs e)
        {
            settleTimer.Stop();
            if (reattachPending)
            {
                reattachPending = false;
                Log.Write("El Explorador se reinició: re-anclando imágenes");
                AttachToDesktop();
            }
            Reconcile();
        }

        protected override void ExitThreadCore()
        {
            settleTimer.Stop();
            saveTimer.Stop();
            Save();
            if (pasteHook != null) pasteHook.Dispose();
            tray.Visible = false;
            tray.Dispose();
            foreach (StickerWindow s in stickers) s.Dispose();
            stickers.Clear();
            messages.DestroyHandle();
            Log.Write("Salida");
            base.ExitThreadCore();
        }
    }
}
