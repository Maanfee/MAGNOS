using System.Diagnostics;

namespace M12.Bootstrapper
{
    public partial class MainForm : Form
    {
        public MainForm()
        {
            Initializer();
        }

        private void Initializer()
        {
            InitializeComponent();
            Icon = Program.AppIcon;         
            enviroment1.EnvChanged += OnEnvChanged;
            OnEnvChanged(enviroment1.Env);
        }

        private EnviromentType SelectedEnv = EnviromentType.WSL;

        private void OnEnvChanged(EnviromentType newEnv)
        {
            SelectedEnv = enviroment1.Env;
            this.Text = $"OS Bootstrapper - {SelectedEnv}";
            toolStrip1.Enabled = true;
            CopyToWSL.Enabled = newEnv == EnviromentType.WSL;
            optionsToolStripMenuItem.Enabled = newEnv == EnviromentType.WSL;
            menuShutdownWSL.Enabled = newEnv == EnviromentType.WSL;

            if (newEnv == EnviromentType.WSL)
            {
                WslInitializer();
            }
        }

        private async void btnDeleteTempFolders_Click(object sender, EventArgs e)
        {
            try
            {
                tabControl1.SelectedIndex = 1;
                tabControl1.Update();
                txtResult.Clear();
                txtResult.ForeColor = Color.Black;

                txtResult.AppendText("=== Deleting Temporary Folders ===\r\n");
                txtResult.AppendText(new string('-', 50) + "\r\n");

                // 1. delete the asm folder
                var tasks = new List<Task<string>> { DeleteWinBinFolderAsync() };

                // 2. delete the bin folder in WSL
                if (SelectedEnv == EnviromentType.WSL)
                {
                    tasks.Add(DeleteWslBinFolderAsync());
                }

                string[] results = await Task.WhenAll(tasks);

                foreach (var item in results)
                {
                    ColorStatus(item);
                    txtResult.AppendText(item);
                }

                txtResult.Invoke(new Action(() =>
                {
                    txtResult.AppendText(new string('-', 50));
                    txtResult.AppendText("\n✓ All operations completed successfully!\n");
                    txtResult.ForeColor = Color.Green;
                    txtResult.ScrollToCaret();
                }));
            }
            catch (Exception ex)
            {
                txtResult.Invoke(new Action(() =>
                {
                    txtResult.AppendText($"Error: {ex.Message}\n");
                    txtResult.AppendText($"Stack Trace: {ex.StackTrace}");
                    txtResult.ForeColor = Color.Red;
                    txtResult.ScrollToCaret();
                }));
            }
        }

        private void btnCompile_Click(object sender, EventArgs e)
        {
            try
            {
                tabControl1.SelectedIndex = 1;
                tabControl1.Update();
                txtResult.Clear();
                txtResult.ForeColor = Color.Black;

                string baseDirectory = AppDomain.CurrentDomain.BaseDirectory;
                string exePath = Path.Combine(baseDirectory, "M12AOT.exe");

                if (!File.Exists(exePath))
                {
                    txtResult.AppendText($"Error: File not found: {exePath}{Environment.NewLine}");
                    txtResult.AppendText($"Please make sure M12AOT.exe exists in the correct location.{Environment.NewLine}");
                    txtResult.ForeColor = Color.Red;
                    return;
                }

                string userDllPath = Path.Combine(baseDirectory, "M12.User.dll");
                string arguments = File.Exists(userDllPath)
                    ? "M12.Kernel.dll -o asm M12.User.dll -o asm/user" : "M12.Kernel.dll -o asm";

                txtResult.AppendText($"Starting compilation...{Environment.NewLine}");
                txtResult.AppendText($"Command: {exePath} {arguments}{Environment.NewLine}");
                txtResult.AppendText($"Working Directory: {baseDirectory}{Environment.NewLine}");
                txtResult.AppendText(new string('-', 50) + Environment.NewLine);

                Process process = new();
                process.StartInfo.FileName = exePath;
                process.StartInfo.Arguments = arguments;
                process.StartInfo.WorkingDirectory = baseDirectory;
                process.StartInfo.UseShellExecute = false;
                process.StartInfo.CreateNoWindow = true;
                process.StartInfo.RedirectStandardOutput = true;
                process.StartInfo.RedirectStandardError = true;
                process.StartInfo.StandardOutputEncoding = System.Text.Encoding.UTF8;
                process.StartInfo.StandardErrorEncoding = System.Text.Encoding.UTF8;

                process.Start();

                string output = process.StandardOutput.ReadToEnd();
                string error = process.StandardError.ReadToEnd();

                process.WaitForExit();

                if (!string.IsNullOrEmpty(output))
                {
                    txtResult.AppendText($"Output:{Environment.NewLine}{output}{Environment.NewLine}");
                }

                if (!string.IsNullOrEmpty(error))
                {
                    txtResult.AppendText($"Errors:{Environment.NewLine}{error}{Environment.NewLine}");
                    txtResult.ForeColor = Color.Red;
                }

                txtResult.AppendText(new string('-', 50) + Environment.NewLine);
                txtResult.AppendText($"Exit Code: {process.ExitCode}{Environment.NewLine}");

                if (process.ExitCode == 0)
                {
                    txtResult.AppendText("✓ Compilation completed successfully!");
                    txtResult.ForeColor = Color.Green;

                    // Optimizer ON/OFF equivalence: the user DLL once more
                    // with the optimizer OFF -> asm/user_o0; build.sh links
                    // BIN/CTEST0.ELF from it, and `test opt` in M12 compares
                    // its output with CTEST.ELF (-O1) byte for byte.
                    if (File.Exists(userDllPath))
                    {
                        Process p0 = new();
                        p0.StartInfo.FileName = exePath;
                        p0.StartInfo.Arguments = "-O0 M12.User.dll -o asm/user_o0";
                        p0.StartInfo.WorkingDirectory = baseDirectory;
                        p0.StartInfo.UseShellExecute = false;
                        p0.StartInfo.CreateNoWindow = true;
                        p0.StartInfo.RedirectStandardOutput = true;
                        p0.StartInfo.RedirectStandardError = true;
                        p0.Start();
                        string out0 = p0.StandardOutput.ReadToEnd();
                        p0.StandardError.ReadToEnd();
                        p0.WaitForExit();
                        string summary = "";
                        foreach (string line in out0.Split('\n'))
                            if (line.StartsWith("Result:"))
                                summary = line.Trim();
                        txtResult.AppendText($"{Environment.NewLine}-O0 pass (asm/user_o0, for CTEST0.ELF): exit {p0.ExitCode} {summary}");
                        if (p0.ExitCode != 0 || summary.Contains("hard failures: ") && !summary.Contains("hard failures: 0"))
                            txtResult.ForeColor = Color.Red;
                    }

                    // The EFI loader (os/M12.Boot -> \EFI\BOOT\BOOTX64.EFI):
                    // its own target (firmware calls, no system calls) ->
                    // asm/boot; build.sh links it to PE32+.
                    string bootDllPath = Path.Combine(baseDirectory, "M12.Boot.dll");
                    if (File.Exists(bootDllPath))
                    {
                        Process pb = new();
                        pb.StartInfo.FileName = exePath;
                        pb.StartInfo.Arguments = "--target magnos-efi M12.Boot.dll -o asm/boot";
                        pb.StartInfo.WorkingDirectory = baseDirectory;
                        pb.StartInfo.UseShellExecute = false;
                        pb.StartInfo.CreateNoWindow = true;
                        pb.StartInfo.RedirectStandardOutput = true;
                        pb.StartInfo.RedirectStandardError = true;
                        pb.Start();
                        string outb = pb.StandardOutput.ReadToEnd();
                        pb.StandardError.ReadToEnd();
                        pb.WaitForExit();
                        string summaryb = "";
                        foreach (string line in outb.Split('\n'))
                            if (line.StartsWith("Result:"))
                                summaryb = line.Trim();
                        txtResult.AppendText($"{Environment.NewLine}EFI loader (asm/boot, BOOTX64.EFI): exit {pb.ExitCode} {summaryb}");
                        if (pb.ExitCode != 0 || !summaryb.Contains("Skipped 0"))
                            txtResult.ForeColor = Color.Red;
                    }
                    else
                    {
                        txtResult.AppendText($"{Environment.NewLine}Error: M12.Boot.dll not found - no EFI loader (rebuild the solution)");
                        txtResult.ForeColor = Color.Red;
                    }
                }
                else
                {
                    txtResult.AppendText($"✗ Compilation failed with exit code: {process.ExitCode}");
                    txtResult.ForeColor = Color.Red;
                }

                txtResult.ScrollToCaret();
            }
            catch (Exception ex)
            {
                txtResult.AppendText($"Error: {ex.Message}{Environment.NewLine}");
                txtResult.AppendText($"Stack Trace: {ex.StackTrace}");
                txtResult.ForeColor = Color.Red;
            }
        }

        private async void btnBuildRun_Click(object sender, EventArgs e)
        {
            try
            {
                tabControl1.SelectedIndex = 1;
                tabControl1.Update();
                txtResult.Clear();
                txtResult.ForeColor = Color.Black;

                if (SelectedEnv == EnviromentType.WSL)
                {
                    bool buildOk = await WSLBuild();

                    if (!buildOk)
                    {
                        txtResult.AppendText("✗ Process cancelled: build failed." + Environment.NewLine);
                        txtResult.ForeColor = Color.Red;
                        txtResult.ScrollToCaret();
                        return;
                    }

                    await CopyUsbImage();       // before the run: the running system writes to disk.img
                    await WSLRun();
                }
                else
                {
                    txtResult.AppendText("✗ Not implemented." + Environment.NewLine);
                    txtResult.ForeColor = Color.Red;
                    txtResult.ScrollToCaret();
                }

                txtResult.ScrollToCaret();
            }
            catch (Exception ex)
            {
                txtResult.AppendText($"Error: {ex.Message}{Environment.NewLine}");
                txtResult.ForeColor = Color.Red;
                txtResult.ScrollToCaret();
            }
        }

        private void ImgeToUSB_Click(object sender, EventArgs e)
        {
            if (UsbImage.CheckImage(UsbImage.ImagePath) is string error)
            {
                MessageBox.Show(this, error, "Image to USB", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            using DialogWriteToUSB dialog = new();
            dialog.ShowDialog(this);
        }

        #region - Menu -

        private void optionsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            WSLForm wSLForm = new();
            wSLForm.ShowDialog();
        }

        private void exitToolStripMenuItem_Click(object sender, EventArgs e)
        {
            Application.Exit();
        }

        private async void menuShutdownWSL_Click(object sender, EventArgs e)
        {
            tabControl1.SelectedIndex = 1;
            tabControl1.Update();
            string str = await ShutdownWsl();
            txtResult.ForeColor = ColorStatus(str);
            txtResult.Text = str;
        }

        private void newToolStripMenuItem_Click(object sender, EventArgs e)
        {
            tabControl1.SelectedIndex = 0;
            tabControl1.Update();
            enviroment1.rbLinux.Checked = false;
            enviroment1.rbWSL.Checked = false;
            txtResult.Clear();
        }

        #endregion

        private static Color ColorStatus(string str)
        {
            return str switch
            {
                var s when s.Contains("successfully") => Color.Green,
                var s when s.Contains("error") => Color.Red,
                var s when s.Contains("warning") => Color.Orange,
                _ => Color.Black,
            };
        }

    }
}
