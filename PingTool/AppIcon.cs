namespace PingTool
{
    // The program's own icon (PingTool.ico, embedded): for the window and for the notification area, instead of the generic one
    // of Windows, which is the same for every program that has none and makes PingTool impossible to find in a crowd of icons.
    internal static class AppIcon
    {
        public const string ResourceName = "PingTool.ico";

        // size = what the place wants (the small icon of the notification area, say): the .ico holds 16 to 256 pixels and Windows
        // picks the closest frame. Falls back to the generic icon if the resource cannot be read: no icon is not a reason not to start.
        public static Icon Load(Size? size = null)
        {
            try
            {
                var assembly = typeof(AppIcon).Assembly;
                using var stream = assembly.GetManifestResourceStream(ResourceName);
                if (stream is not null) return size is Size s ? new Icon(stream, s) : new Icon(stream);

                // A resource that is not found: the generic icon, as before, but not in silence (see Report).
                Report(new FileNotFoundException(ResourceNote.Missing(ResourceName, assembly.GetManifestResourceNames())));
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or InvalidOperationException or NotSupportedException or System.Runtime.InteropServices.ExternalException)
            {
                // ExternalException: what the system answers (Win32Exception, COMException) when the picture is damaged inside - measured: an icon
                // whose pixels are altered raises a Win32Exception, where an empty, cut or mistaken one raises an ArgumentException.
                Report(ex);
            }

            return (Icon)SystemIcons.Application.Clone();
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr handle);

        // The icon of the notification area with the worst state of the targets in its corner: told by the shape as well as by the colour (a
        // green disc, an orange triangle, a red square). Null = nothing is monitored: the plain icon. The caller disposes of it.
        public static Icon LoadFor(HostState? worst, Size size)
        {
            var plain = Load(size);
            if (worst is not { } state) return plain;
            // The badge is a help, not the icon: when it cannot be drawn (GDI+ out of handles, for one) the plain icon is shown, as Load does.
            try
            {
                var badged = Badged(plain, state, size);
                plain.Dispose();
                return badged;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.Runtime.InteropServices.ExternalException)
            {
                Report(ex);
                return plain;
            }
        }

        private static Icon Badged(Icon plain, HostState state, Size size)
        {
            using (var picture = new Bitmap(size.Width, size.Height))
            {
                using (var g = Graphics.FromImage(picture))
                {
                    g.DrawIcon(plain, new Rectangle(Point.Empty, size));
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    float d = size.Width * 0.56f, x = size.Width - d - 0.5f, y = size.Height - d - 0.5f;
                    using var edge = new Pen(Color.Black, Math.Max(1f, size.Width / 16f));
                    using var shape = new System.Drawing.Drawing2D.GraphicsPath();
                    if (state == HostState.Up) shape.AddEllipse(x, y, d, d);
                    else if (state == HostState.Down) shape.AddRectangle(new RectangleF(x, y, d, d));
                    else shape.AddPolygon(new[] { new PointF(x + d / 2, y), new PointF(x + d, y + d), new PointF(x, y + d) });
                    using var fill = new SolidBrush(state switch { HostState.Up => Color.LimeGreen, HostState.Down => Color.Red, _ => Color.Orange });
                    g.FillPath(fill, shape);
                    g.DrawPath(edge, shape);
                }

                // An icon made from a handle does not own it: the copy does, and the handle is given back here.
                IntPtr handle = picture.GetHicon();
                try { using var borrowed = Icon.FromHandle(handle); return (Icon)borrowed.Clone(); }
                finally { DestroyIcon(handle); }
            }
        }

        // A Debug line does not exist in a Release build, so the reason an icon is missing was never anywhere. Said to the trace (a listener
        // or a debugger shows it, in Release too) and to the crash log, the file that is attached to a bug report, where a repeat of the
        // same text (the window and the notification area both ask for the icon) is counted and not written twice.
        private static void Report(Exception reason)
        {
            System.Diagnostics.Trace.TraceWarning("Icon not loaded: " + reason.Message);
            CrashLog.TryAppend(CrashLog.DefaultPath, CrashLog.Entry(reason, DateTimeOffset.Now, AppVersion.Display, fatal: false));
        }
    }
}
