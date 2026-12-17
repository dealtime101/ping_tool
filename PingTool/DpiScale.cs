namespace PingTool
{
    // Window sizes are written for 96 DPI (100 %). WinForms scales the controls to the screen but not a
    // size assigned in code, which at 150 % or 200 % then no longer holds the controls it was drawn for.
    internal static class DpiScale
    {
        public const int BaseDpi = 96;

        // A window written in code for 96 DPI, brought to the scaling of the screen. To be called once its controls are in it: WinForms
        // scales at once, what is there at that moment, and never what is added later (the text grew, not the boxes that hold it).
        public static void ScaleWindow(Form window)
        {
            window.AutoScaleDimensions = new SizeF(BaseDpi, BaseDpi);
            window.AutoScaleMode = AutoScaleMode.Dpi;
        }

        public static Size Scale(Size size, int dpi)
        {
            if (dpi <= 0) dpi = BaseDpi;   // an unknown DPI is "no scaling", never a zero-size window
            return new Size(
                (int)Math.Round(size.Width * (double)dpi / BaseDpi, MidpointRounding.AwayFromZero),
                (int)Math.Round(size.Height * (double)dpi / BaseDpi, MidpointRounding.AwayFromZero));
        }
    }
}
