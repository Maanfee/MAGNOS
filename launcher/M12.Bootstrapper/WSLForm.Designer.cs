namespace M12.Bootstrapper
{
    partial class WSLForm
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

        #region Windows Form Designer generated code

        /// <summary>
        /// Required method for Designer support - do not modify
        /// the contents of this method with the code editor.
        /// </summary>
        private void InitializeComponent()
        {
            label1 = new Label();
            label2 = new Label();
            btnSave = new Button();
            txtWslDistro = new TextBox();
            txtWslBinDir = new TextBox();
            SuspendLayout();
            // 
            // label1
            // 
            label1.AutoSize = true;
            label1.Location = new Point(15, 11);
            label1.Name = "label1";
            label1.Size = new Size(57, 15);
            label1.TabIndex = 0;
            label1.Text = "WslDistro";
            // 
            // label2
            // 
            label2.AutoSize = true;
            label2.Location = new Point(15, 37);
            label2.Name = "label2";
            label2.Size = new Size(58, 15);
            label2.TabIndex = 1;
            label2.Text = "WslBinDir";
            // 
            // btnSave
            // 
            btnSave.Location = new Point(116, 79);
            btnSave.Name = "btnSave";
            btnSave.Size = new Size(75, 23);
            btnSave.TabIndex = 2;
            btnSave.Text = "Save";
            btnSave.UseVisualStyleBackColor = true;
            btnSave.Click += btnSave_Click;
            // 
            // txtWslDistro
            // 
            txtWslDistro.Location = new Point(78, 8);
            txtWslDistro.Name = "txtWslDistro";
            txtWslDistro.Size = new Size(225, 23);
            txtWslDistro.TabIndex = 3;
            // 
            // txtWslBinDir
            // 
            txtWslBinDir.Location = new Point(78, 34);
            txtWslBinDir.Name = "txtWslBinDir";
            txtWslBinDir.Size = new Size(225, 23);
            txtWslBinDir.TabIndex = 4;
            // 
            // WSLForm
            // 
            AutoScaleDimensions = new SizeF(7F, 15F);
            AutoScaleMode = AutoScaleMode.Font;
            ClientSize = new Size(315, 118);
            Controls.Add(txtWslBinDir);
            Controls.Add(txtWslDistro);
            Controls.Add(btnSave);
            Controls.Add(label2);
            Controls.Add(label1);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            Name = "WSLForm";
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterScreen;
            Text = "WSLForm";
            ResumeLayout(false);
            PerformLayout();
        }

        #endregion

        private Label label1;
        private Label label2;
        private Button btnSave;
        private TextBox txtWslDistro;
        private TextBox txtWslBinDir;
    }
}