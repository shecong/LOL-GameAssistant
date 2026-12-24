namespace LOL_GameAssistant.BaseViewForm
{
    partial class AboutForm
    {
        private System.ComponentModel.IContainer components = new System.ComponentModel.Container();

        protected override void Dispose(bool disposing)
        {
            if (disposing) components?.Dispose();
            base.Dispose(disposing);
        }

        private void InitializeComponent()
        {
            _aboutPages = new Panel();
            aboutFooter = new FlowLayoutPanel();
            lblVersion = new AntdUI.Label();
            btn_opengithub = new AntdUI.Button();
            btn_github = new AntdUI.Button();
            btn_update = new AntdUI.Button();
            aboutFooter.SuspendLayout();
            SuspendLayout();
            //
            // _aboutPages
            //
            _aboutPages.Dock = DockStyle.Fill;
            _aboutPages.Name = "_aboutPages";
            //
            // aboutFooter
            //
            aboutFooter.AutoSize = true;
            aboutFooter.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            aboutFooter.Controls.Add(lblVersion);
            aboutFooter.Controls.Add(btn_opengithub);
            aboutFooter.Controls.Add(btn_github);
            aboutFooter.Controls.Add(btn_update);
            aboutFooter.Dock = DockStyle.Bottom;
            aboutFooter.MinimumSize = new Size(0, 66);
            aboutFooter.Name = "aboutFooter";
            aboutFooter.Padding = new Padding(18, 12, 18, 8);
            aboutFooter.WrapContents = true;
            //
            // lblVersion
            //
            lblVersion.AutoSize = true;
            lblVersion.Name = "lblVersion";
            lblVersion.Padding = new Padding(0, 8, 20, 0);
            lblVersion.Text = "版本";
            //
            // btn_opengithub
            //
            btn_opengithub.Name = "btn_opengithub";
            btn_opengithub.Text = "开源项目";
            btn_opengithub.AutoSize = true;
            btn_opengithub.Height = 36;
            btn_opengithub.Click += btn_opengithub_Click;
            //
            // btn_github
            //
            btn_github.Name = "btn_github";
            btn_github.Text = "给项目点个赞";
            btn_github.AutoSize = true;
            btn_github.Height = 36;
            btn_github.Type = AntdUI.TTypeMini.Primary;
            btn_github.Click += btn_github_Click;
            //
            // btn_update
            //
            btn_update.Name = "btn_update";
            btn_update.Text = "软件更新";
            btn_update.AutoSize = true;
            btn_update.Height = 36;
            btn_update.Click += btn_update_Click;
            //
            // AboutForm
            //
            AutoScaleMode = AutoScaleMode.Font;
            Controls.Add(_aboutPages);
            Controls.Add(aboutFooter);
            DoubleBuffered = true;
            Name = "AboutForm";
            Size = new Size(900, 640);
            aboutFooter.ResumeLayout(false);
            aboutFooter.PerformLayout();
            ResumeLayout(false);
            PerformLayout();
        }

        private Panel _aboutPages = null!;
        private FlowLayoutPanel aboutFooter = null!;
        private AntdUI.Label lblVersion = null!;
        private AntdUI.Button btn_opengithub = null!;
        private AntdUI.Button btn_github = null!;
        private AntdUI.Button btn_update = null!;
    }
}
