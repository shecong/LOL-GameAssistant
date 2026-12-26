using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: AssemblyTitle("SC 手机伴侣 HTTPS 部署")]
[assembly: AssemblyVersion("1.0.0.0")]
internal sealed class Setup : Form
{
    const string Edge = "SCCompanionHttps", Relay = "SCCompanionRelay", Address = "159.75.148.241";
    static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "SCCompanion");
    static readonly string Store = Path.Combine(Root, "https", "state");
    readonly TextBox status = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill };
    readonly Button install = new Button { Text = "安装并申请证书", Dock = DockStyle.Fill };
    readonly Timer timer = new Timer { Interval = 4000 };
    bool working;

    [STAThread]
    static void Main()
    {
        Application.EnableVisualStyles();
        Application.Run(new Setup());
    }

    Setup()
    {
        Text = "SC 手机伴侣  ·  HTTPS 部署与证书状态";
        Font = new Font("Microsoft YaHei UI", 10F);
        ClientSize = new Size(690, 480);
        MinimumSize = new Size(620, 455);
        StartPosition = FormStartPosition.CenterScreen;
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(18), ColumnCount = 1, RowCount = 3 };
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
        panel.Controls.Add(new Label { AutoSize = true, Dock = DockStyle.Fill, Padding = new Padding(0, 0, 0, 12),
            Text = "仅在 " + Address + " 对应的 Windows 服务器上安装。\r\n" +
            "新增 Caddy 及手机中转两项自动启动服务。保留原 HTTP 80、5000 和 IIS。\r\n" +
            "点击安装将向 Let's Encrypt 提交该公网 IP 并自动续期，IP 会出现在公开证书记录中。\r\n" +
            "请确保云防火墙及服务器允许入站 TCP 443。安装程序不会更改防火墙。\r\n" +
            "安装目录  " + Root }, 0, 0);
        panel.Controls.Add(status, 0, 1);
        panel.Controls.Add(install, 0, 2);
        Controls.Add(panel);
        FormClosing += (s, e) => e.Cancel = working;
        timer.Tick += (s, e) => RefreshStatus();
        Shown += (s, e) => {
            if (File.Exists(Path.Combine(Root, "installed.txt"))) Monitor();
            else status.Text = "等待安装。请先核实此服务器的公网 IP。开通后手机可访问\r\nhttps://" + Address + "/companion/";
        };
        install.Click += async (s, e) => {
            if (timer.Enabled) { Close(); return; }
            working = true;
            install.Enabled = false;
            status.Text = "正在检查端口并安装独立服务，请稍候…";
            try { await Task.Run((Action)Install); Monitor(); }
            catch (Exception ex) { status.Text = "安装未完成。\r\n" + ex.GetBaseException().Message + "\r\n请检查服务及上述目录。程序不会覆盖现有安装。"; }
            finally { working = false; install.Enabled = true; }
        };
    }

    static void PrivateStorage(string location, string serviceAccount)
    {
        var acl = new DirectorySecurity();
        acl.SetAccessRuleProtection(true, false);
        Action<IdentityReference, FileSystemRights> grant = (identity, access) =>
            acl.AddAccessRule(new FileSystemAccessRule(identity, access, InheritanceFlags.ContainerInherit |
                InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        grant(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), FileSystemRights.FullControl);
        grant(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl);
        grant(new NTAccount(serviceAccount), FileSystemRights.Modify);
        Directory.CreateDirectory(location, acl);
    }

    static void Install()
    {
        if (!Environment.Is64BitOperatingSystem) throw new InvalidOperationException("需要 64 位 Windows Server。");
        if (Directory.Exists(Root) || File.Exists(Root)) throw new IOException("已有安装目录，请先核对原文件。");
        foreach (var endpoint in IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners())
            if (endpoint.Port == 443 || endpoint.Port == 5088)
                throw new IOException("TCP " + endpoint.Port + " 已被占用，未改动现有服务。");
        foreach (var service in ServiceController.GetServices())
            using (service)
                if (new[] { Edge, Relay }.Contains(service.ServiceName, StringComparer.OrdinalIgnoreCase))
                    throw new IOException("已存在同名服务 " + service.ServiceName);

        string proxy = Path.Combine(Root, "https"), backend = Path.Combine(Root, "relay");
        string config = Path.Combine(proxy, "Caddyfile");
        var created = new List<NewService>();
        Directory.CreateDirectory(Root);
        try
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("bundle"))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
                zip.ExtractToDirectory(Root);
            var source = File.ReadAllText(config);
            if (!source.Contains("@STATE@") || !source.Contains("https://" + Address))
                throw new InvalidDataException("HTTPS 配置不匹配。");
            File.WriteAllText(config, source.Replace("@STATE@", Store.Replace('\\', '/')), new UTF8Encoding(false));
            if (!File.Exists(Path.Combine(backend, "wwwroot", "companion", "index.html")))
                throw new InvalidDataException("缺少 H5 发行文件。");
            var relay = new NewService(Relay, "SC Companion Relay", "\"" + Path.Combine(backend, Relay + ".exe") + "\"");
            created.Add(relay);
            var edge = new NewService(Edge, "SC Companion HTTPS", "\"" + Path.Combine(proxy, "caddy.exe") +
                "\" run --config \"" + config + "\" --adapter caddyfile");
            created.Add(edge);
            PrivateStorage(Path.Combine(backend, "state"), relay.Account);
            PrivateStorage(Store, edge.Account);
            relay.Start();
            edge.Start();
            File.WriteAllText(Path.Combine(Root, "installed.txt"), Address);
        }
        catch
        {
            var warnings = new List<string>();
            created.Reverse();
            foreach (var service in created)
                try { service.RollBack(); } catch (Exception error) { warnings.Add(error.Message); }
            if (warnings.Count == 0)
                Directory.Move(Root, Root + ".incomplete-" + Guid.NewGuid().ToString("N"));
            else throw new IOException("请手动检查新服务。回退未完成。" + string.Join(" ", warnings));
            throw;
        }
        finally { foreach (var item in created) item.Dispose(); }
    }

    void Monitor()
    {
        install.Text = "关闭窗口，保留后台自动续期";
        RefreshStatus();
        timer.Start();
    }

    static string ServiceState(string name)
    {
        using (var service = new ServiceController(name))
            return name + "    " + service.Status;
    }

    void RefreshStatus()
    {
        var text = new StringBuilder();
        try
        {
            text.AppendLine(ServiceState(Edge)).AppendLine(ServiceState(Relay));
            string directory = Path.Combine(Store, "acme", "certificates", "acme-v02.api.letsencrypt.org-directory", Address);
            string file = Path.Combine(directory, Address + ".crt");
            if (!File.Exists(file) && Directory.Exists(Path.Combine(Store, "acme", "certificates")))
                file = Directory.EnumerateFiles(Path.Combine(Store, "acme", "certificates"), Address + ".crt",
                    SearchOption.AllDirectories).Where(p => !p.Contains("staging")).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
            if (File.Exists(file))
            {
                using (var cert = new X509Certificate2(file))
                {
                    text.AppendLine("本机证书签发方    " + cert.Issuer)
                        .AppendLine("签发时间    " + cert.NotBefore.ToString("yyyy-MM-dd HH:mm:ss"))
                        .AppendLine("到期时间    " + cert.NotAfter.ToString("yyyy-MM-dd HH:mm:ss"));
                    if (cert.NotAfter <= DateTime.Now) text.AppendLine("证书已过期，请检查 443 和续期日志。");
                    else text.AppendLine("证书已写入。由 Caddy 自动续期。");
                }
            }
            else
            {
                text.AppendLine("尚未发现正式证书，等待签发。请保持公网 TCP 443 畅通。");
                string log = Path.Combine(Store, "caddy.log");
                if (File.Exists(log))
                {
                    using (var stream = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var reader = new StreamReader(stream))
                    {
                        stream.Position = Math.Max(0, stream.Length - 24000);
                        var lines = reader.ReadToEnd().Split('\n');
                        string last = lines.LastOrDefault(l => l.Contains("\"error\":"));
                        if (last != null)
                        {
                            int i = last.IndexOf("\"error\":", StringComparison.Ordinal);
                            text.AppendLine(last.Substring(i, Math.Min(540, last.Length - i)));
                        }
                    }
                }
            }
            text.AppendLine("手机入口    https://" + Address + "/companion/").AppendLine("运行日志    " + Path.Combine(Store, "caddy.log"));
        }
        catch (Exception ex) { text.AppendLine(ex.Message); }
        if (status.Text != text.ToString()) status.Text = text.ToString();
    }
}
