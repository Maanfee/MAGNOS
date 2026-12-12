namespace M12.Bootstrapper
{
    internal static class Program
    {
        // The Magnos icon (icon.ico, the exe's ApplicationIcon) for every
        // form's title bar - one copy read from the exe itself
        internal static readonly Icon? AppIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);

        [STAThread]
        static void Main()
        {
            ApplicationConfiguration.Initialize();
            Application.Run(new MainForm());
        }
    }
}
