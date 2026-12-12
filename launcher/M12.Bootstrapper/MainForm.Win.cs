using System.Text;

namespace M12.Bootstrapper
{
    public partial class MainForm
    {
        private async Task<string> DeleteWinBinFolderAsync()
        {
            var sb = new StringBuilder();

            try
            {
                sb.AppendLine("=== Deleting ASM Folders ===");
                sb.AppendLine(new string('-', 50));

                string baseDirectory = AppDomain.CurrentDomain.BaseDirectory;
                string rootDirectory = Directory.GetParent(baseDirectory)!.Parent!.FullName;

                string asmPath = Path.Combine(rootDirectory, "bin", "asm");
                if (Directory.Exists(asmPath))
                {
                    sb.AppendLine($"Deleting ASM folder: {asmPath}");
                    await Task.Run(() => Directory.Delete(asmPath, true));
                    sb.AppendLine("✓ ASM folder deleted successfully!");
                }
                else
                {
                    sb.AppendLine($"ASM folder not found: {asmPath}");
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine($"Error deleting WSL bin: {ex.Message}");
            }

            return sb.ToString();
        }
    }
}
