using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Configuration;
using System.Data;
using System.Drawing;
using System.Text;
using System.Windows.Forms;

namespace M12.Bootstrapper
{
    public partial class WSLForm : Form
    {
        public WSLForm()
        {
            InitializeComponent();
            Icon = Program.AppIcon;             // the Magnos icon (the exe's: icon.ico) in the title bar
        }

        protected override void OnLoad(EventArgs e)
        {
            ConfigManager();
        }

        private void btnSave_Click(object sender, EventArgs e)
        {
            var config = ConfigurationManager.OpenExeConfiguration(ConfigurationUserLevel.None);
            config.AppSettings.Settings["WslDistro"].Value = txtWslDistro.Text;
            config.AppSettings.Settings["WslBinDir"].Value = txtWslBinDir.Text;

            config.Save(ConfigurationSaveMode.Modified);
            ConfigurationManager.RefreshSection("appSettings");
            ConfigManager();

            this.Close();   
        }

        private void ConfigManager()
        {
            txtWslDistro.Text = ConfigurationManager.AppSettings["WslDistro"]!;
            txtWslBinDir.Text = ConfigurationManager.AppSettings["WslBinDir"]!;
        }

    }
}
