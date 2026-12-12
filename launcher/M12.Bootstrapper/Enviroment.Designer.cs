namespace M12.Bootstrapper
{
    partial class Enviroment
    {
        /// <summary> 
        /// Required designer variable.
        /// </summary>
        private System.ComponentModel.IContainer components = null;

        /// <summary> 
        /// Clean up any resources being used.
        /// </summary>
        /// <param name="disposing">true if managed resources should be disposed; otherwise, false.</param>
        protected override void Dispose(bool disposing)
        {
            if (disposing && (components != null))
            {
                components.Dispose();
            }
            base.Dispose(disposing);
        }

        #region Component Designer generated code

        /// <summary> 
        /// Required method for Designer support - do not modify 
        /// the contents of this method with the code editor.
        /// </summary>
        private void InitializeComponent()
        {
            groupBox1 = new GroupBox();
            rbLinux = new RadioButton();
            rbWSL = new RadioButton();
            groupBox1.SuspendLayout();
            SuspendLayout();
            // 
            // groupBox1
            // 
            groupBox1.Controls.Add(rbLinux);
            groupBox1.Controls.Add(rbWSL);
            groupBox1.Dock = DockStyle.Fill;
            groupBox1.Location = new Point(0, 0);
            groupBox1.Name = "groupBox1";
            groupBox1.Size = new Size(685, 63);
            groupBox1.TabIndex = 6;
            groupBox1.TabStop = false;
            groupBox1.Text = "Build Enviroment";
            // 
            // rbLinux
            // 
            rbLinux.AutoSize = true;
            rbLinux.Enabled = false;
            rbLinux.Location = new Point(75, 26);
            rbLinux.Name = "rbLinux";
            rbLinux.Size = new Size(53, 19);
            rbLinux.TabIndex = 3;
            rbLinux.Text = "Linux";
            rbLinux.UseVisualStyleBackColor = true;
            rbLinux.Click += rb_Click;
            // 
            // rbWSL
            // 
            rbWSL.AutoSize = true;
            rbWSL.Checked = true;
            rbWSL.Location = new Point(21, 26);
            rbWSL.Name = "rbWSL";
            rbWSL.Size = new Size(48, 19);
            rbWSL.TabIndex = 1;
            rbWSL.TabStop = true;
            rbWSL.Text = "WSL";
            rbWSL.UseVisualStyleBackColor = true;
            rbWSL.Click += rb_Click;
            // 
            // Enviroment
            // 
            AutoScaleDimensions = new SizeF(7F, 15F);
            AutoScaleMode = AutoScaleMode.Font;
            Controls.Add(groupBox1);
            Name = "Enviroment";
            Size = new Size(685, 63);
            groupBox1.ResumeLayout(false);
            groupBox1.PerformLayout();
            ResumeLayout(false);
        }

        #endregion

        private GroupBox groupBox1;
        public RadioButton rbLinux;
        public RadioButton rbWSL;
    }
}
