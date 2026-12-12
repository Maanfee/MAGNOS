namespace M12.Bootstrapper
{
    partial class Architecture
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
            rbX64 = new RadioButton();
            rbARM = new RadioButton();
            groupBox1.SuspendLayout();
            SuspendLayout();
            // 
            // groupBox1
            // 
            groupBox1.Controls.Add(rbX64);
            groupBox1.Controls.Add(rbARM);
            groupBox1.Dock = DockStyle.Fill;
            groupBox1.Location = new Point(0, 0);
            groupBox1.Name = "groupBox1";
            groupBox1.Size = new Size(502, 63);
            groupBox1.TabIndex = 7;
            groupBox1.TabStop = false;
            groupBox1.Text = "Architecture";
            // 
            // rbX64
            // 
            rbX64.AutoSize = true;
            rbX64.Checked = true;
            rbX64.Location = new Point(21, 26);
            rbX64.Name = "rbX64";
            rbX64.Size = new Size(44, 19);
            rbX64.TabIndex = 1;
            rbX64.TabStop = true;
            rbX64.Text = "X64";
            rbX64.UseVisualStyleBackColor = true;
            // 
            // rbARM
            // 
            rbARM.AutoSize = true;
            rbARM.Enabled = false;
            rbARM.Location = new Point(75, 26);
            rbARM.Name = "rbARM";
            rbARM.Size = new Size(51, 19);
            rbARM.TabIndex = 2;
            rbARM.Text = "ARM";
            rbARM.UseVisualStyleBackColor = true;
            // 
            // Architecture
            // 
            AutoScaleDimensions = new SizeF(7F, 15F);
            AutoScaleMode = AutoScaleMode.Font;
            Controls.Add(groupBox1);
            Name = "Architecture";
            Size = new Size(502, 63);
            groupBox1.ResumeLayout(false);
            groupBox1.PerformLayout();
            ResumeLayout(false);
        }

        #endregion

        private GroupBox groupBox1;
        private RadioButton rbX64;
        private RadioButton rbARM;
    }
}
