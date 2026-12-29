namespace M12.Bootstrapper
{
    internal static class Program
    {
        // The Magnos icon (icon.ico, the exe's ApplicationIcon) for every
        // form's title bar - one copy read from the exe itself
        internal static readonly Icon? AppIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);

        [STAThread]
        static int Main(string[] args)
        {
            // the elevated half of "Image to USB" (UsbImage.cs): no window
            if (args.Length > 0 && args[0] == UsbImage.WriteSwitch)
                return UsbImage.RunWriter(args);

            ApplicationConfiguration.Initialize();
            Application.Run(new MainForm());
            return 0;
        }
    }
}
