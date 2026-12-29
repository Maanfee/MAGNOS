using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;

namespace M12.Bootstrapper
{
    /// <summary>Writes the Magnos boot image (UsbImage) to a USB disk the user selects.</summary>
    public partial class DialogWriteToUSB : Form
    {
        private bool writing;

        public DialogWriteToUSB()
        {
            InitializeComponent();
            progressBar1.Maximum = 1000;
            RefreshDisks();
        }

        private void RefreshDisks()
        {
            string? selected = (comboBox1.SelectedItem as UsbDisk)?.Identity;
            List<UsbDisk> disks = UsbImage.List(UsbImage.ImagePath);
            comboBox1.Items.Clear();
            comboBox1.Items.AddRange(disks.ToArray());
            // keep the user's choice; with several disks never choose for them
            comboBox1.SelectedIndex = disks.Count == 1 ? 0 : disks.FindIndex(d => d.Identity == selected);
            btnWrite.Enabled = disks.Count > 0;
            lblStatus.Text = disks.Count > 0 ? $"Image: {UsbImage.FileName}" : "No USB disk found. Plug one in.";
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            const int WM_DEVICECHANGE = 0x0219;
            if (m.Msg == WM_DEVICECHANGE && !writing && IsHandleCreated)
                RefreshDisks();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (writing && e.CloseReason == CloseReason.UserClosing)
                e.Cancel = true;            // the disk is half written: wait for the end
            base.OnFormClosing(e);
        }

        private async void btnWrite_Click(object sender, EventArgs e)
        {
            if (comboBox1.SelectedItem is not UsbDisk disk)
            {
                lblStatus.Text = "Select a disk first.";
                return;
            }
            if (MessageBox.Show(this,
                    $"ALL DATA on this disk will be erased:\n\n{disk}\n\nWrite {UsbImage.FileName} to it?",
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;

            writing = true;
            btnWrite.Enabled = comboBox1.Enabled = false;
            progressBar1.Value = 0;
            string? error;
            try
            {
                error = await WriteAsync(disk);
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)     // the UAC prompt was refused
            {
                error = "Cancelled: writing a disk needs administrator rights.";
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
            writing = false;
            comboBox1.Enabled = true;
            RefreshDisks();
            lblStatus.Text = error == null ? "Done: written and verified." : "Failed.";
            if (error == null)
                MessageBox.Show(this, "The image was written and verified.\n\nBoot the computer from this disk in UEFI mode, with Secure Boot off.",
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            else
                MessageBox.Show(this, error, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        /// <summary>Starts the elevated writer and follows it; null = written and verified.</summary>
        private async Task<string?> WriteAsync(UsbDisk disk)
        {
            string pipeName = "magnos-usb-" + Guid.NewGuid().ToString("N");
            using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            lblStatus.Text = "Waiting for administrator rights...";
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
            foreach (string a in new[] { UsbImage.WriteSwitch, pipeName, disk.Number.ToString(), disk.Identity, UsbImage.ImagePath })
                start.ArgumentList.Add(a);
            using Process writer = Process.Start(start)!;

            Task connected = pipe.WaitForConnectionAsync();
            if (await Task.WhenAny(connected, writer.WaitForExitAsync()) != connected && !pipe.IsConnected)
                return "The writer did not start.";
            using var lines = new StreamReader(pipe);
            while (await lines.ReadLineAsync() is string line)
            {
                string text = line.Length > 2 ? line[2..] : "";
                switch (line[0])
                {
                    case 'P': progressBar1.Value = int.Parse(text); break;
                    case 'S': lblStatus.Text = text; break;
                    case 'E': return text;
                    case 'D': return null;
                }
            }
            return "The writer stopped before the end. Write the disk again.";
        }
    }
}
