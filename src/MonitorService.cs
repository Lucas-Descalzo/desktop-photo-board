using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;

namespace DesktopPhotoBoard
{
    internal sealed class MonitorInfo
    {
        public string GdiName;          // \\.\DISPLAY2 — lo asigna Windows y PUEDE cambiar; solo se usa para cruzar datos
        public string FriendlyName;     // nombre comercial del monitor (del EDID)
        public string EdidId;           // ej. "SAM707D" = fabricante + modelo (del EDID) — estable por modelo de monitor
        public string DevicePath;       // \\?\DISPLAY#SAM707D#...#{...} — estable por monitor + puerto
        public string Connection;       // HDMI, DisplayPort, Interna...
        public bool IsInternal;         // pantalla de la notebook
        public bool IsPrimary;
        public Rectangle Bounds;        // píxeles físicos, coordenadas del escritorio virtual
        public Rectangle WorkArea;      // sin la barra de tareas
        public uint Dpi;

        public string Label
        {
            get { return string.IsNullOrEmpty(FriendlyName) ? GdiName : FriendlyName; }
        }

        public override string ToString()
        {
            return string.Format("{0}  \"{1}\"  id={2}  conexión={3}{4}{5}  {6}x{7} en ({8},{9})  escala {10}%  ruta={11}",
                GdiName, FriendlyName, EdidId, Connection, IsInternal ? " [interna]" : "", IsPrimary ? " [principal]" : "",
                Bounds.Width, Bounds.Height, Bounds.X, Bounds.Y, Dpi * 100 / 96, DevicePath);
        }
    }

    /// <summary>
    /// Detecta monitores combinando dos APIs:
    ///  - EnumDisplayMonitors/GetMonitorInfo: geometría y DPI (lo que cambia).
    ///  - QueryDisplayConfig/DisplayConfigGetDeviceInfo: identidad física (EDID, ruta, tipo de conexión).
    /// </summary>
    internal static class MonitorService
    {
        public static List<MonitorInfo> GetMonitors()
        {
            var byGdiName = new Dictionary<string, MonitorInfo>(StringComparer.OrdinalIgnoreCase);

            Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, delegate(IntPtr hMon, IntPtr hdc, IntPtr rc, IntPtr data)
            {
                var mi = new Native.MONITORINFOEX();
                mi.cbSize = Marshal.SizeOf(typeof(Native.MONITORINFOEX));
                if (Native.GetMonitorInfo(hMon, ref mi))
                {
                    var m = new MonitorInfo();
                    m.GdiName = mi.szDevice;
                    m.Bounds = ToRectangle(mi.rcMonitor);
                    m.WorkArea = ToRectangle(mi.rcWork);
                    m.IsPrimary = (mi.dwFlags & 1) != 0;
                    uint dx, dy;
                    m.Dpi = Native.GetDpiForMonitor(hMon, 0, out dx, out dy) == 0 ? dx : 96;
                    m.Connection = "?";
                    byGdiName[m.GdiName] = m;
                }
                return true;
            }, IntPtr.Zero);

            FillPhysicalIdentity(byGdiName);

            var list = byGdiName.Values.ToList();
            list.Sort(delegate(MonitorInfo a, MonitorInfo b) { return a.Bounds.X.CompareTo(b.Bounds.X); });
            return list;
        }

        private static void FillPhysicalIdentity(Dictionary<string, MonitorInfo> byGdiName)
        {
            uint numPaths, numModes;
            if (Native.GetDisplayConfigBufferSizes(Native.QDC_ONLY_ACTIVE_PATHS, out numPaths, out numModes) != 0) return;
            var paths = new Native.DISPLAYCONFIG_PATH_INFO[numPaths];
            var modes = new Native.DISPLAYCONFIG_MODE_INFO[numModes];
            if (Native.QueryDisplayConfig(Native.QDC_ONLY_ACTIVE_PATHS, ref numPaths, paths, ref numModes, modes, IntPtr.Zero) != 0) return;

            for (int i = 0; i < numPaths; i++)
            {
                var path = paths[i];

                var source = new Native.DISPLAYCONFIG_SOURCE_DEVICE_NAME();
                source.header.type = Native.DEVICE_INFO_GET_SOURCE_NAME;
                source.header.size = (uint)Marshal.SizeOf(typeof(Native.DISPLAYCONFIG_SOURCE_DEVICE_NAME));
                source.header.adapterId = path.sourceInfo.adapterId;
                source.header.id = path.sourceInfo.id;
                if (Native.DisplayConfigGetDeviceInfo(ref source) != 0) continue;

                MonitorInfo m;
                if (!byGdiName.TryGetValue(source.viewGdiDeviceName, out m) || m.DevicePath != null) continue;

                var target = new Native.DISPLAYCONFIG_TARGET_DEVICE_NAME();
                target.header.type = Native.DEVICE_INFO_GET_TARGET_NAME;
                target.header.size = (uint)Marshal.SizeOf(typeof(Native.DISPLAYCONFIG_TARGET_DEVICE_NAME));
                target.header.adapterId = path.targetInfo.adapterId;
                target.header.id = path.targetInfo.id;
                if (Native.DisplayConfigGetDeviceInfo(ref target) != 0) continue;

                m.FriendlyName = target.monitorFriendlyDeviceName;
                m.DevicePath = target.monitorDevicePath;
                m.EdidId = DecodeEdidId(target.edidManufactureId, target.edidProductCodeId);
                m.IsInternal = IsInternalConnection(target.outputTechnology);
                m.Connection = ConnectionName(target.outputTechnology);
            }
        }

        /// <summary>
        /// Monitor elegido por el usuario (texto que coincida con id EDID, nombre, \\.\DISPLAYn o ruta),
        /// o, si no indicó nada, el primer monitor que no sea la pantalla interna. Nunca cae en la notebook por descarte.
        /// </summary>
        public static MonitorInfo Select(List<MonitorInfo> monitors, string query)
        {
            if (string.IsNullOrEmpty(query))
                return monitors.FirstOrDefault(m => !m.IsInternal && m.DevicePath != null);

            return monitors.FirstOrDefault(m =>
                Eq(m.EdidId, query) || Eq(m.FriendlyName, query) || Eq(m.GdiName, query) ||
                (m.GdiName != null && m.GdiName.EndsWith(query, StringComparison.OrdinalIgnoreCase)) ||
                (m.DevicePath != null && m.DevicePath.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0));
        }

        /// <summary>
        /// Vuelve a encontrar un monitor ya elegido: primero por ruta exacta (mismo monitor, mismo puerto);
        /// si cambió de puerto, por modelo EDID.
        /// </summary>
        public static MonitorInfo Match(List<MonitorInfo> monitors, string devicePath, string edidId)
        {
            MonitorInfo exact = monitors.FirstOrDefault(m => Eq(m.DevicePath, devicePath));
            if (exact != null) return exact;
            if (string.IsNullOrEmpty(edidId)) return null;
            return monitors.FirstOrDefault(m => !m.IsInternal && Eq(m.EdidId, edidId));
        }

        private static bool Eq(string a, string b)
        {
            return a != null && b != null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        private static string DecodeEdidId(ushort manufacturer, ushort product)
        {
            if (manufacturer == 0 && product == 0) return null;
            // El fabricante viene en big-endian: 3 letras de 5 bits ('A' = 1).
            int v = ((manufacturer & 0xFF) << 8) | (manufacturer >> 8);
            char a = (char)('A' - 1 + ((v >> 10) & 0x1F));
            char b = (char)('A' - 1 + ((v >> 5) & 0x1F));
            char c = (char)('A' - 1 + (v & 0x1F));
            return new string(new[] { a, b, c }) + product.ToString("X4");
        }

        private static bool IsInternalConnection(uint tech)
        {
            // INTERNAL (0x80000000), LVDS (6), DisplayPort embebido (11), UDI embebido (13)
            return tech == 0x80000000u || tech == 6 || tech == 11 || tech == 13;
        }

        private static string ConnectionName(uint tech)
        {
            switch (tech)
            {
                case 0: return "VGA";
                case 4: return "DVI";
                case 5: return "HDMI";
                case 6: return "LVDS";
                case 10: return "DisplayPort";
                case 11: return "DisplayPort embebido";
                case 12: return "UDI";
                case 13: return "UDI embebido";
                case 15: return "Miracast";
                case 16: return "Indirecto (cable)";
                case 17: return "Indirecto (virtual)";
                case 0x80000000u: return "Interna";
                default: return "Otro (" + tech + ")";
            }
        }

        private static Rectangle ToRectangle(Native.RECT r)
        {
            return Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
        }
    }
}
