using System.Configuration;
using System.Diagnostics;
using System.Text;

namespace M12.Bootstrapper
{
    public partial class MainForm
    {
        private string WslDistro = "Ubuntu";

        private string WslBinDir = "/home/osuser/";

        private void WslInitializer()
        {
            this.Load += async (s, e) => await ShutdownWsl();

            WslDistro = ConfigurationManager.AppSettings["WslDistro"]!;
            WslBinDir = ConfigurationManager.AppSettings["WslBinDir"]!;

            if (string.IsNullOrEmpty(WslDistro) || string.IsNullOrEmpty(WslBinDir))
            {
                WSLForm wSLForm = new WSLForm();
                wSLForm.ShowDialog();
            }
        }

        private async Task<string> DeleteWslBinFolderAsync()
        {
            var sb = new StringBuilder();

            try
            {
                sb.AppendLine("=== Deleting WSL BIN Folders ===");
                sb.AppendLine(new string('-', 50));

                // first method: through the network path
                string wslBinPath = @$"\\wsl.localhost\{WslDistro}\{WslBinDir}";

                if (Directory.Exists(wslBinPath))
                {
                    sb.AppendLine($"Deleting WSL bin folder: {wslBinPath}");

                    Directory.Delete(wslBinPath, true);

                    sb.AppendLine("✓ WSL bin folder deleted successfully!");
                    return sb.ToString();
                }

                // second method: through wsl.exe
                sb.AppendLine("WSL bin folder not found via network path, trying wsl.exe...");

                string wslExe = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Microsoft", "WindowsApps", "wsl.exe");

                if (!File.Exists(wslExe))
                {
                    sb.AppendLine("Warning: wsl.exe not found!");
                    return sb.ToString();
                }

                Process process = new Process();
                process.StartInfo.FileName = wslExe;
                process.StartInfo.Arguments = $"-d {WslDistro} -- rm -rf {WslBinDir}/bin";
                process.StartInfo.UseShellExecute = false;
                process.StartInfo.CreateNoWindow = true;
                process.StartInfo.RedirectStandardOutput = true;
                process.StartInfo.RedirectStandardError = true;

                process.Start();
                string output = process.StandardOutput.ReadToEnd();
                string error = process.StandardError.ReadToEnd();
                process.WaitForExit();

                txtResult.Invoke(new Action(() =>
                {
                    if (!string.IsNullOrEmpty(output))
                    {
                        sb.AppendLine(output);
                    }

                    if (!string.IsNullOrEmpty(error))
                    {
                        sb.AppendLine($"Error: {error}");
                    }

                    if (process.ExitCode == 0)
                    {
                        sb.AppendLine("✓ WSL bin folder deleted via wsl.exe successfully!");
                    }
                    else
                    {
                        sb.AppendLine($"Warning: Could not delete WSL bin (exit code: {process.ExitCode})");
                    }
                }));
            }
            catch (Exception ex)
            {
                sb.AppendLine($"Error deleting WSL bin: {ex.Message}");
            }

            return sb.ToString();
        }

        private async Task<string> ShutdownWsl()
        {
            try
            {
                string wslExe = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Microsoft", "WindowsApps", "wsl.exe");

                if (!File.Exists(wslExe))
                {
                    return "wsl.exe not found, continue without shutting down";
                }

                Process process = new Process();
                process.StartInfo.FileName = wslExe;
                process.StartInfo.Arguments = "--shutdown";
                process.StartInfo.UseShellExecute = false;
                process.StartInfo.CreateNoWindow = true;
                process.StartInfo.RedirectStandardOutput = true;
                process.StartInfo.RedirectStandardError = true;

                process.Start();
                process.WaitForExit(5000); // Wait up to 5 seconds

                if (process.ExitCode == 0)
                {
                    // WSL shutdown successful
                    return ("WSL shutdown completed successfully.\n");
                }
                return $"Error shutting down WSL";
            }
            catch (Exception ex)
            {
                // Log error but don't crash the application
                return ($"Error shutting down WSL: {ex.Message}\n");
            }
        }

        private async void btnCopyToWSL_Click(object sender, EventArgs e)
        {
            try
            {
                tabControl1.SelectedIndex = 1;
                tabControl1.Update();
                txtResult.Clear();
                txtResult.ForeColor = Color.Black;

                string baseDirectory = AppDomain.CurrentDomain.BaseDirectory;
                string rootDirectory = Directory.GetParent(baseDirectory)!.Parent!.FullName;
                string asmSourcePath = Path.Combine(rootDirectory, "bin", "asm");
                string userAsmPath = Path.Combine(asmSourcePath, "user"); // the user folder
                // build.sh writes the programs' linker scripts itself (make_ld)
                string buildDirectory = Path.Combine(rootDirectory, "build");
                string LinkPath = Path.Combine(buildDirectory, "linker.ld");
                string BuildPath = Path.Combine(buildDirectory, "build.sh");
                string RunPath = Path.Combine(buildDirectory, "run.sh");

                #region - Copy *.asm files to asmSourcePath in WSL -

                var asmFiles = Directory.GetFiles(rootDirectory, "*.asm", SearchOption.AllDirectories);

                if (!Directory.Exists(asmSourcePath))
                {
                    txtResult.AppendText($"Error: asm directory not found at: {asmSourcePath}{Environment.NewLine}");
                    txtResult.ForeColor = Color.Red;

                    txtResult.AppendText($"{Environment.NewLine}Current directory: {AppDomain.CurrentDomain.BaseDirectory}{Environment.NewLine}");
                    txtResult.AppendText($"Looking for: {asmSourcePath}{Environment.NewLine}");
                    return;
                }

                // ============================================================
                // create the user folder under asm
                // ============================================================
                if (!Directory.Exists(userAsmPath))
                {
                    Directory.CreateDirectory(userAsmPath);
                    txtResult.AppendText($"✓ Created user directory: {userAsmPath}{Environment.NewLine}");
                }

                // User programs live under os/M12.User (or .../user/).
                // Do NOT classify by filename alone: Kernel/init.asm must stay
                // at the asm root; only M12.User/init.asm goes into user/.
                foreach (string filePath in asmFiles)
                {
                    // Skip junk trees
                    if (filePath.IndexOf("\\.vs\\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        filePath.IndexOf("/.vs/", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        filePath.IndexOf("\\bin\\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        filePath.IndexOf("/bin/", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        filePath.IndexOf("\\obj\\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        filePath.IndexOf("/obj/", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        continue;
                    }

                    string fileName = Path.GetFileName(filePath);
                    string sep = Path.DirectorySeparatorChar.ToString();
                    // The garbage collector library (lib/M12.GC/X64): one object for
                    // the kernel and the programs, in gc/. ARM64 is not built.
                    if (filePath.IndexOf($"{sep}M12.GC{sep}", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        if (filePath.IndexOf($"{sep}M12.GC{sep}X64{sep}", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            string gcAsmPath = Path.Combine(asmSourcePath, "gc");
                            Directory.CreateDirectory(gcAsmPath);
                            File.Copy(filePath, Path.Combine(gcAsmPath, fileName), true);
                            txtResult.AppendText($"📁 gc/: {fileName}{Environment.NewLine}");
                        }
                        continue;
                    }
                    bool fromUserProject =
                        filePath.IndexOf("M12.User", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        filePath.IndexOf($"{Path.DirectorySeparatorChar}user{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        filePath.IndexOf("/user/", StringComparison.OrdinalIgnoreCase) >= 0;

                    if (fromUserProject)
                    {
                        string userDestinationPath = Path.Combine(userAsmPath, fileName);
                        if (File.Exists(userDestinationPath))
                        {
                            txtResult.AppendText($"⏭ Skipped (already in user/): {fileName}{Environment.NewLine}");
                            continue;
                        }
                        File.Copy(filePath, userDestinationPath, true);
                        txtResult.AppendText($"📁 user/: {fileName}{Environment.NewLine}");
                    }
                    else
                    {
                        string destinationPath = Path.Combine(asmSourcePath, fileName);
                        if (File.Exists(destinationPath))
                        {
                            continue;
                        }
                        File.Copy(filePath, destinationPath, true);
                        txtResult.AppendText($"📄 kernel/: {fileName}{Environment.NewLine}");
                    }
                }

                #endregion

                string WSLPath = @$"\\wsl.localhost\{WslDistro}\{WslBinDir}";

                txtResult.AppendText($"{Environment.NewLine}Asm Path: {asmSourcePath}{Environment.NewLine}");
                txtResult.AppendText($"User Asm Path: {userAsmPath}{Environment.NewLine}");
                txtResult.AppendText($"WSL Path: {WSLPath}{Environment.NewLine}");
                txtResult.AppendText($"linker.ld Path: {LinkPath}{Environment.NewLine}");
                txtResult.AppendText($"build.sh Path: {BuildPath}{Environment.NewLine}");
                txtResult.AppendText($"run.sh Path: {RunPath}{Environment.NewLine}");

                if (Directory.Exists(WSLPath))
                {
                    txtResult.AppendText($"bin on WSL exists, deleting...{Environment.NewLine}");
                    Directory.Delete(WSLPath, true);
                    txtResult.AppendText($"✓ bin deleted on WSL{Environment.NewLine}");
                    txtResult.ForeColor = Color.Green;
                }

                // copy the asm folder to WSL (keeping the user structure)
                CopyDirectoryUsingInfo(asmSourcePath, WSLPath, true);

                // copy linker.ld, build.sh, run.sh
                CopyFile(LinkPath, Path.Combine(WSLPath, "linker.ld"));
                CopyFile(BuildPath, Path.Combine(WSLPath, "build.sh"));
                CopyFile(RunPath, Path.Combine(WSLPath, "run.sh"));

                // The ABI contract (abi/*.inc): the asm %includes it and
                // build.sh reads the linker addresses from it.
                foreach (string inc in Directory.GetFiles(Path.Combine(rootDirectory, "abi"), "*.inc"))
                    CopyFile(inc, Path.Combine(WSLPath, Path.GetFileName(inc)));

                // C programs + the m12-cc wrapper (toolchain/): build.sh builds
                // them when the host has gcc + static glibc (docs/EN/Toolchain.md).
                string toolchainDir = Path.Combine(rootDirectory, "toolchain");
                if (Directory.Exists(toolchainDir))
                {
                    Directory.CreateDirectory(Path.Combine(WSLPath, "toolchain"));
                    foreach (string f in Directory.GetFiles(toolchainDir))
                        CopyFile(f, Path.Combine(WSLPath, "toolchain", Path.GetFileName(f)));
                    // the network service's sources (netd + its lwIP port), with
                    // their subfolders: build.sh builds SRV/NET.ELF from them
                    string netDir = Path.Combine(toolchainDir, "net");
                    if (Directory.Exists(netDir))
                    {
                        foreach (string f in Directory.GetFiles(netDir, "*", SearchOption.AllDirectories))
                        {
                            string dst = Path.Combine(WSLPath, "toolchain", "net", Path.GetRelativePath(netDir, f));
                            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                            CopyFile(f, dst);
                        }
                    }
                }

                txtResult.AppendText(new string('-', 50) + Environment.NewLine);
                txtResult.AppendText("✓ Copying completed successfully!");
                txtResult.ForeColor = Color.Green;

                txtResult.ScrollToCaret();
                await ShutdownWsl();
            }
            catch (Exception ex)
            {
                txtResult.AppendText($"Error: {ex.Message}{Environment.NewLine}");
                txtResult.AppendText($"Stack Trace: {ex.StackTrace}");
                txtResult.ForeColor = Color.Red;
            }
        }

        private void CopyDirectoryUsingInfo(string sourceDir, string destinationDir, bool overwrite = true)
        {
            DirectoryInfo source = new DirectoryInfo(sourceDir);
            DirectoryInfo dest = new DirectoryInfo(destinationDir);

            if (!dest.Exists)
            {
                dest.Create();
            }

            // copy the files
            foreach (FileInfo file in source.GetFiles())
            {
                if (file.Extension == ".asm")
                {
                    string destFile = Path.Combine(dest.FullName, file.Name);
                    file.CopyTo(destFile, overwrite);
                }
            }

            // copy subfolders recursively
            foreach (DirectoryInfo subDir in source.GetDirectories())
            {
                string destSubDir = Path.Combine(dest.FullName, subDir.Name);
                CopyDirectoryUsingInfo(subDir.FullName, destSubDir, overwrite);
            }
        }

        private void CopyFile(string sourceFile, string destFile)
        {
            File.Copy(sourceFile, destFile, true);
        }

        private async Task<bool> WSLBuild()
        {
            try
            {
                string wslExe = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Microsoft", "WindowsApps", "wsl.exe");

                if (!File.Exists(wslExe))
                {
                    txtResult.AppendText($"Error: wsl.exe not found!{Environment.NewLine}");
                    txtResult.ForeColor = Color.Red;
                    return false;
                }

                txtResult.AppendText($"=== Running Build and Run in WSL ==={Environment.NewLine}");
                txtResult.AppendText($"Start Time: {DateTime.Now:HH:mm:ss}{Environment.NewLine}");
                txtResult.AppendText(new string('-', 50) + Environment.NewLine);

                var stopwatch = Stopwatch.StartNew();

                // Run build.sh
                txtResult.AppendText($"Running build.sh...{Environment.NewLine}");
                txtResult.ForeColor = Color.Green;

                bool buildSuccess = await RunBashCommand(wslExe, "build.sh");

                if (!buildSuccess)
                {
                    txtResult.AppendText($"✗ Build failed! Stopping.{Environment.NewLine}");
                    txtResult.ForeColor = Color.Red;
                    return false;
                }
                stopwatch.Stop();

                txtResult.AppendText($"✓ Build completed!{Environment.NewLine}");
                txtResult.AppendText(new string('-', 50) + Environment.NewLine);
                return true;
            }
            catch (Exception ex)
            {
                txtResult.AppendText($"Error: {ex.Message}{Environment.NewLine}");
                txtResult.AppendText($"Stack Trace: {ex.StackTrace}");
                txtResult.ForeColor = Color.Red;
                txtResult.ScrollToCaret();
                return false;
            }
        }

        /// <summary>disk.img of the build just made -> bin\magnos-usb.img, the image
        /// "Image to USB" writes. A failure does not stop the run; the old copy is
        /// gone then, so an image of an earlier build is never written by mistake.</summary>
        private async Task CopyUsbImage()
        {
            string target = UsbImage.ImagePath, part = target + ".part";
            try
            {
                File.Delete(target);
                await Task.Run(() => File.Copy(@$"\\wsl.localhost\{WslDistro}\{WslBinDir}\disk.img", part, true));
                File.Move(part, target);
                txtResult.AppendText($"✓ USB image: {target}{Environment.NewLine}");
            }
            catch (Exception ex)
            {
                txtResult.AppendText($"✗ USB image not copied: {ex.Message}{Environment.NewLine}");
            }
        }

        private async Task<bool> WSLRun()
        {
            try
            {
                string wslExe = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Microsoft", "WindowsApps", "wsl.exe");

                if (!File.Exists(wslExe))
                {
                    txtResult.AppendText($"Error: wsl.exe not found!{Environment.NewLine}");
                    txtResult.ForeColor = Color.Red;
                    return false;
                }

                var stopwatch = Stopwatch.StartNew();

                // Run run.sh
                txtResult.AppendText($"Running run.sh...{Environment.NewLine}");
                bool runSuccess = await RunBashCommand(wslExe, "run.sh");
                stopwatch.Stop();

                txtResult.AppendText(new string('-', 50) + Environment.NewLine);
                txtResult.AppendText($"Total Time: {stopwatch.Elapsed.TotalSeconds:F2} seconds{Environment.NewLine}");

                if (runSuccess)
                {
                    txtResult.AppendText($"✓ All operations completed successfully!{Environment.NewLine}");
                    txtResult.ForeColor = Color.Green;
                    return true;
                }

                txtResult.AppendText($"✗ Run failed!{Environment.NewLine}");
                txtResult.ForeColor = Color.Red;
                return false;
            }
            catch (Exception ex)
            {
                txtResult.AppendText($"Error: {ex.Message}{Environment.NewLine}");
                txtResult.AppendText($"Stack Trace: {ex.StackTrace}");
                txtResult.ForeColor = Color.Red;
                txtResult.ScrollToCaret();
                return false;
            }
        }

        private async Task<bool> RunBashCommand(string wslExe, string scriptName)
        {
            return await Task.Run(() =>
            {
                try
                {
                    Process process = new Process();
                    process.StartInfo.FileName = wslExe;

                    process.StartInfo.ArgumentList.Add("-d");
                    process.StartInfo.ArgumentList.Add(WslDistro);
                    process.StartInfo.ArgumentList.Add("--");
                    process.StartInfo.ArgumentList.Add("bash");
                    process.StartInfo.ArgumentList.Add("-c");
                    process.StartInfo.ArgumentList.Add($"cd {WslBinDir} && bash {scriptName}");

                    process.StartInfo.UseShellExecute = false;
                    process.StartInfo.CreateNoWindow = true;
                    process.StartInfo.RedirectStandardOutput = true;
                    process.StartInfo.RedirectStandardError = true;
                    process.StartInfo.StandardOutputEncoding = System.Text.Encoding.UTF8;
                    process.StartInfo.StandardErrorEncoding = System.Text.Encoding.UTF8;
                    // wsl.exe writes its own messages in UTF-16 without this
                    process.StartInfo.Environment["WSL_UTF8"] = "1";

                    // The scripts' tools write notes and warnings to stderr too:
                    // shown as they come, and marked as errors only if the script fails.
                    var errors = new Queue<string>();

                    process.OutputDataReceived += (sender, args) =>
                    {
                        if (args.Data != null)
                        {
                            txtResult.Invoke(new Action(() =>
                            {
                                txtResult.AppendText($"{args.Data}{Environment.NewLine}");
                                txtResult.ForeColor = Color.Green;
                                txtResult.ScrollToCaret();
                            }));
                        }
                    };

                    process.ErrorDataReceived += (sender, args) =>
                    {
                        if (args.Data != null)
                        {
                            txtResult.Invoke(new Action(() =>
                            {
                                txtResult.AppendText($"{args.Data}{Environment.NewLine}");
                                txtResult.ScrollToCaret();
                                errors.Enqueue(args.Data);
                                if (errors.Count > 20)
                                    errors.Dequeue();
                            }));
                        }
                    };

                    process.Start();
                    process.BeginOutputReadLine();
                    process.BeginErrorReadLine();
                    process.WaitForExit();

                    if (process.ExitCode == 0)
                        return true;
                    txtResult.Invoke(new Action(() =>
                    {
                        txtResult.AppendText($"{scriptName} ended with exit code {process.ExitCode}. The last lines it wrote to stderr:{Environment.NewLine}");
                        foreach (string line in errors)
                            txtResult.AppendText($"[ERR] {line}{Environment.NewLine}");
                        txtResult.ForeColor = Color.Red;
                        txtResult.ScrollToCaret();
                    }));
                    return false;
                }
                catch (Exception ex)
                {
                    txtResult.Invoke(new Action(() => txtResult.AppendText($"[ERR] {scriptName}: {ex.Message}{Environment.NewLine}")));
                    return false;
                }
            });
        }

    }
}