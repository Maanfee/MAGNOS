using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.Text;
using System.Windows.Forms;

namespace M12.Bootstrapper
{
    public partial class Enviroment : UserControl
    {
        public Enviroment()
        {
            InitializeComponent();
        }

        public event Action<EnviromentType>? EnvChanged;

        public EnviromentType Env { get; private set; }

        private void rb_Click(object sender, EventArgs e)
        {
            RadioButton b = (RadioButton)sender;
            
            if (!b.Checked)
                return;

            if (!Enum.TryParse(b.Text.Trim(), ignoreCase: true, out EnviromentType parsed))
            {
                MessageBox.Show("Enviroment is not valid: " + b.Text);
                return;
            }

            Env = parsed;
            EnvChanged?.Invoke(Env);
        }
    }
}
