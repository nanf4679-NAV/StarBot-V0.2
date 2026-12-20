using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("StarBot 星穹小伴 安装程序")]
[assembly: AssemblyDescription("StarBot (星穹小伴) v" + StarBotSetup.Program.AppVersion + " Windows 安装向导")]
[assembly: AssemblyProduct("StarBot 星穹小伴")]
[assembly: AssemblyVersion(StarBotSetup.Program.NumericVersion)]
[assembly: AssemblyFileVersion(StarBotSetup.Program.NumericVersion)]
[assembly: AssemblyInformationalVersion(StarBotSetup.Program.AppVersion)]

namespace StarBotSetup
{
    // build-installer.ps1 supplies both version constants from the verified standalone.
    internal static partial class Program
    {
        internal const string AppDisplayName = "StarBot 星穹小伴";
        internal const string MainExeName = "星穹小伴.exe";
        internal const string UninstallKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\StarBot";
        internal const string PayloadResourceName = "StarBotPayload.zip";

        [STAThread]
        private static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

#if UNINSTALL_ONLY
            return InstallerCore.RunUninstall(Array.Exists(args, x =>
                string.Equals(x, "--silent", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(x, "/S", StringComparison.OrdinalIgnoreCase)), AppDomain.CurrentDomain.BaseDirectory);
#else
            bool silent = false;
            bool uninstall = false;
            bool launchAfter = true;
            bool createDesktop = true;
            bool createStartMenu = true;
            string customDir = "";

            for (int i = 0; i < args.Length; i++)
            {
                string a = (args[i] ?? "").Trim();
                if (string.Equals(a, "/S", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(a, "--silent", StringComparison.OrdinalIgnoreCase))
                {
                    silent = true;
                    launchAfter = false;
                }
                else if (string.Equals(a, "--uninstall", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(a, "/U", StringComparison.OrdinalIgnoreCase))
                {
                    uninstall = true;
                }
                else if (string.Equals(a, "--no-shortcuts", StringComparison.OrdinalIgnoreCase))
                {
                    createDesktop = false;
                    createStartMenu = false;
                }
                else if (string.Equals(a, "--dir", StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1])) return 2;
                    customDir = args[++i];
                }
            }

            if (uninstall)
            {
                return InstallerCore.RunUninstall(silent, customDir);
            }

            string targetDir = string.IsNullOrWhiteSpace(customDir)
                ? InstallerCore.DefaultInstallDir
                : customDir;

            if (silent)
            {
                try
                {
                    InstallerCore.PerformInstall(
                        targetDir,
                        createDesktop: createDesktop,
                        createStartMenu: createStartMenu,
                        registerUninstall: !silent,
                        onProgress: null);
                    if (launchAfter)
                    {
                        InstallerCore.LaunchInstalledApp(targetDir);
                    }
                    return 0;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("INSTALL_ERROR: " + ex.Message);
                    return 1;
                }
            }

            using (var form = new SetupForm(targetDir))
            {
                Application.Run(form);
            }
            return 0;
#endif
        }
    }

    internal static class InstallerCore
    {
        internal static string DefaultInstallDir
        {
            get
            {
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                return Path.Combine(local, "Programs", "StarBot");
            }
        }

        private const string HelperName = "卸载星穹小伴.exe";
        private const string InventoryName = ".starbot-installed.sha256";
        private static readonly string[] PayloadNames = {
            Program.MainExeName, HelperName, "Dockerfile.sandbox", "快速上手指南.txt",
            "docs/P2P_CHAT.md", "docs/sandbox.env.example"
        };

        // Never accept drive roots, drive-relative paths, network paths or device paths.
        internal static string NormalizeTarget(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || path.Length < 4 || path[1] != ':' ||
                char.ToUpperInvariant(path[0]) < 'A' || char.ToUpperInvariant(path[0]) > 'Z' ||
                (path[2] != '\\' && path[2] != '/') ||
                path.IndexOf(':', 2) != -1)
                throw new ArgumentException("请选择本机上的独立安装目录。");
            foreach (string part in path.Substring(3).Split('\\', '/'))
                if (part.EndsWith(".") || part.EndsWith(" ") ||
                    part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                    System.Text.RegularExpressions.Regex.IsMatch(part, @"^(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|$)",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                    throw new ArgumentException("安装目录名称无效。");
            var full = Path.GetFullPath(path);
            if (full.Length <= Path.GetPathRoot(full).Length)
                throw new ArgumentException("不能直接安装到磁盘根目录。");
            return full.TrimEnd('\\');
        }

        private static void CheckPath(string path)
        {
            var parents = new Stack<string>();
            for (string parent = path; !string.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent))
                parents.Push(parent);
            foreach (string part in parents)
            {
                try
                {
                    if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidOperationException("请勿使用链接或目录联接作为安装位置。");
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
            }
        }

        private static string HashFile(string file)
        {
            using (var sha = SHA256.Create())
            using (var input = File.OpenRead(file))
                return BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "");
        }

        internal static string PayloadPath(string root, string name)
        {
            if (Array.IndexOf(PayloadNames, name) < 0)
                throw new InvalidDataException("安装包中出现了未列出的文件。");
            return Path.Combine(root, name.Replace('/', '\\'));
        }

        internal static Dictionary<string, string> ParseInventory(string root, string[] rows,
            HashSet<string> allowed)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (rows.Length < 2 || !string.Equals(rows[0], "StarBot-v1|" + root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("安装清单与目录不符，未做更改。");
            for (int i = 1; i < rows.Length; i++)
            {
                string[] parts = rows[i].Split('|');
                if (parts.Length != 2 || parts[0].Length != 64 || !allowed.Contains(parts[1]) ||
                    !Array.TrueForAll(parts[0].ToCharArray(), Uri.IsHexDigit))
                    throw new InvalidDataException("安装清单无效，未做更改。");
                result.Add(parts[1], parts[0]);
            }
            return result;
        }

        private static string DesktopLink { get { return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "星穹小伴.lnk"); } }
        private static string MenuLink(string name)
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                "StarBot 星穹小伴", name + ".lnk");
        }

        private static Dictionary<string, string> Inventory(string root, bool installing)
        {
            var marker = Path.Combine(root, InventoryName);
            if (new DriveInfo(Path.GetPathRoot(root)).DriveType == DriveType.Network)
                throw new InvalidOperationException("请选择本机磁盘。");
            CheckPath(marker);
            if (!File.Exists(marker))
            {
                if (!installing) throw new InvalidOperationException("没有找到此安装的文件清单，未删除任何文件。");
                if (Directory.Exists(root) && Directory.GetFileSystemEntries(root).Length != 0)
                    throw new InvalidOperationException("目录已有其他文件，请选择空目录或新建 StarBot 子目录。");
                return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }
            var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string link in new[] { DesktopLink, MenuLink("星穹小伴"), MenuLink("卸载星穹小伴") })
                if (Path.IsPathRooted(link)) allowed.Add(link);
            foreach (string name in PayloadNames) allowed.Add(PayloadPath(root, name));
            var files = ParseInventory(root, File.ReadAllLines(marker), allowed);
            string app = Path.Combine(root, Program.MainExeName);
            if (!files.ContainsKey(app) || !files.ContainsKey(Path.Combine(root, HelperName)))
                throw new InvalidDataException("安装清单不完整。");
            CheckPath(app);
            if (File.Exists(app))
            {
                try { using (File.Open(app, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { } }
                catch (IOException) { throw new InvalidOperationException("请先从托盘退出星穹小伴，再重试。"); }
                catch (UnauthorizedAccessException) { throw new InvalidOperationException("主程序不可写。请先退出星穹小伴并检查文件权限。"); }
            }
            return files;
        }

        internal static bool IsOwned(Dictionary<string, string> files, string path, string digest)
        {
            string expected;
            return files.TryGetValue(path, out expected) && expected == digest;
        }

        private static void SaveInventory(string root, Dictionary<string, string> files)
        {
            var lines = new List<string> { "StarBot-v1|" + root };
            foreach (var entry in files) lines.Add(entry.Value + "|" + entry.Key);
            var marker = Path.Combine(root, InventoryName);
            var temp = marker + "." + Guid.NewGuid().ToString("N");
            File.WriteAllLines(temp, lines);
            if (File.Exists(marker)) File.Replace(temp, marker, null);
            else File.Move(temp, marker);
        }

        private static void AddLink(Dictionary<string, string> files, string link, string target,
            string root, string description)
        {
            // A pre-existing shortcut may belong to another installation or to the user.
            if (!Path.IsPathRooted(link) || File.Exists(link) || Directory.Exists(link)) return;
            CheckPath(link);
            Directory.CreateDirectory(Path.GetDirectoryName(link));
            CreateShortcut(link, target, root, description);
            if (File.Exists(link)) files[link] = HashFile(link);
        }

        internal static void PerformInstall(
            string targetDir,
            bool createDesktop,
            bool createStartMenu,
            bool registerUninstall,
            Action<int, string> onProgress)
        {
            Action<int, string> report = onProgress ?? ((_, __) => { });
            report(5, "正在检查安装目录…");
            targetDir = NormalizeTarget(targetDir);
            var files = Inventory(targetDir, true);
            string mainExe = PayloadPath(targetDir, Program.MainExeName);
            string helper = PayloadPath(targetDir, HelperName);
            if (registerUninstall)
            {
                using (var key = Registry.CurrentUser.OpenSubKey(Program.UninstallKeyPath))
                {
                    if (key != null && !string.Equals(key.GetValue("InstallLocation") as string, targetDir,
                        StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("已有其他安装位置。若需并存，请取消添加到开始菜单和应用列表。");
                }
            }

            long totalKb = 0;
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(Program.PayloadResourceName))
            {
                if (stream == null) throw new InvalidDataException("安装包缺少主程序。");
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
                {
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var entry in zip.Entries)
                    {
                        string file = PayloadPath(targetDir, entry.FullName);
                        CheckPath(file);
                        if (!seen.Add(file) || Directory.Exists(file) ||
                            (File.Exists(file) && !IsOwned(files, file, HashFile(file))))
                            throw new InvalidOperationException("为保留已有文件，请改用空目录。冲突文件为 " + entry.Name);
                        totalKb += entry.Length / 1024;
                    }
                    if (seen.Count != PayloadNames.Length) throw new InvalidDataException("安装包缺少文件。");

                    int done = 0;
                    foreach (var entry in zip.Entries)
                    {
                        string file = PayloadPath(targetDir, entry.FullName);
                        report(15 + done++ * 65 / seen.Count, "正在解压 " + entry.Name);
                        Directory.CreateDirectory(Path.GetDirectoryName(file));
                        string temp = file + "." + Guid.NewGuid().ToString("N");
                        using (var input = entry.Open())
                        using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                            input.CopyTo(output);
                        string digest = HashFile(temp);
                        CheckPath(file);
                        if (File.Exists(file))
                        {
                            if (!IsOwned(files, file, HashFile(file)))
                                throw new IOException("安装期间文件已更改，已停止覆盖。");
                            File.Replace(temp, file, null);
                        }
                        else File.Move(temp, file);
                        files[file] = digest;
                    }
                }
            }

            try
            {
                report(88, "正在检查快捷方式…");
                if (createDesktop) AddLink(files, DesktopLink, mainExe, targetDir, Program.AppDisplayName);
                if (createStartMenu)
                {
                    AddLink(files, MenuLink("星穹小伴"), mainExe, targetDir, Program.AppDisplayName);
                    AddLink(files, MenuLink("卸载星穹小伴"), helper, targetDir, "卸载 StarBot 星穹小伴");
                }
            }
            finally { SaveInventory(targetDir, files); }
            if (registerUninstall)
            {
                report(98, "正在写入 Windows 应用列表…");
                using (var key = Registry.CurrentUser.CreateSubKey(Program.UninstallKeyPath))
                {
                    if (key != null)
                    {
                        key.SetValue("DisplayName", Program.AppDisplayName);
                        key.SetValue("DisplayVersion", Program.AppVersion);
                        key.SetValue("Publisher", "StarBot Contributors");
                        key.SetValue("InstallLocation", targetDir);
                        key.SetValue("DisplayIcon", mainExe);
                        key.SetValue("UninstallString", "\"" + helper + "\"");
                        key.SetValue("EstimatedSize", (int)Math.Min(int.MaxValue, Math.Max(1, totalKb)), RegistryValueKind.DWord);
                        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                    }
                }
            }

            report(100, "安装完成！");
        }

        internal static void LaunchInstalledApp(string targetDir)
        {
            string mainExe = Path.Combine(targetDir, Program.MainExeName);
            if (!File.Exists(mainExe)) return;
            Process.Start(new ProcessStartInfo
            {
                FileName = mainExe,
                WorkingDirectory = targetDir,
                UseShellExecute = true,
            });
        }

        internal static int RunUninstall(bool silent, string customDir)
        {
            try
            {
                string dir = customDir;
                if (string.IsNullOrWhiteSpace(dir))
                {
                    using (var key = Registry.CurrentUser.OpenSubKey(Program.UninstallKeyPath))
                        dir = key == null ? DefaultInstallDir : key.GetValue("InstallLocation") as string;
                }
                dir = NormalizeTarget(dir);
                if (!silent && MessageBox.Show(
                    "卸载以下位置的星穹小伴吗？\n" + dir + "\n\n个人数据、修改过的文件和其他文件会保留。",
                    "卸载星穹小伴", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                    return 0;

                var files = Inventory(dir, false);
                var marker = Path.Combine(dir, InventoryName);
                var markerHash = HashFile(marker);
                var helper = Path.Combine(dir, HelperName);
                var current = Assembly.GetExecutingAssembly().Location;
                bool keepHelper = string.Equals(current, helper, StringComparison.OrdinalIgnoreCase);
                // Validate the entire path set before removing even the first file.
                foreach (var path in files.Keys) CheckPath(path);
                foreach (var entry in files)
                {
                    string path = entry.Key;
                    if (string.Equals(path, current, StringComparison.OrdinalIgnoreCase)) continue;
                    CheckPath(path);
                    if (File.Exists(path) && IsOwned(files, path, HashFile(path)))
                        File.Delete(path);
                }
                using (var key = Registry.CurrentUser.OpenSubKey(Program.UninstallKeyPath))
                {
                    if (key != null &&
                        string.Equals(key.GetValue("InstallLocation") as string, dir, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(key.GetValue("UninstallString") as string, "\"" + helper + "\"", StringComparison.OrdinalIgnoreCase))
                        Registry.CurrentUser.DeleteSubKey(Program.UninstallKeyPath, false);
                }
                if (!keepHelper && markerHash == HashFile(marker)) File.Delete(marker);
                if (!silent)
                    MessageBox.Show("卸载完成。个人数据和修改过的文件已保留。" +
                        (keepHelper ? "\n退出后可手动移除卸载程序和 .starbot-installed.sha256 清单。" : ""),
                        "星穹小伴", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 0;
            }
            catch (Exception ex)
            {
                if (!silent) MessageBox.Show(ex.Message, "卸载未完成", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
        }

        private static void CreateShortcut(string lnkPath, string targetPath, string workingDir, string description)
        {
            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return;
            object shell = Activator.CreateInstance(shellType);
            try
            {
                dynamic sc = shellType.InvokeMember(
                    "CreateShortcut",
                    BindingFlags.InvokeMethod,
                    null,
                    shell,
                    new object[] { lnkPath });
                sc.TargetPath = targetPath;
                sc.WorkingDirectory = workingDir;
                sc.Description = description;
                sc.IconLocation = targetPath + ",0";
                sc.Save();
                Marshal.FinalReleaseComObject(sc);
            }
            finally
            {
                Marshal.FinalReleaseComObject(shell);
            }
        }
    }

    internal sealed class SetupForm : Form
    {
        private readonly TextBox _dirBox;
        private readonly Button _browseBtn;
        private readonly CheckBox _chkDesktop;
        private readonly CheckBox _chkStartMenu;
        private readonly CheckBox _chkLaunch;
        private readonly ProgressBar _progressBar;
        private readonly Label _statusLabel;
        private readonly Button _installBtn;
        private readonly Button _cancelBtn;
        private bool _installing;
        private bool _finished;
        private string _installedDir = "";

        public SetupForm(string initialDir)
        {
            Text = "StarBot 星穹小伴 v" + Program.AppVersion + " · 安装向导";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(580, 402);
            AutoScaleMode = AutoScaleMode.Dpi;
            BackColor = Color.FromArgb(17, 17, 19);
            ForeColor = Color.FromArgb(245, 245, 247);
            Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Regular);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            // 顶部极简黑底品牌头
            var headerPanel = new Panel
            {
                Dock = DockStyle.Top,
                Height = 112,
                BackColor = Color.FromArgb(22, 22, 26),
            };
            headerPanel.Paint += (s, e) =>
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                // 绘制 StarBot 极简圆角小伴徽标
                using (var path = RoundedRect(new Rectangle(26, 26, 56, 56), 15))
                using (var bg = new SolidBrush(Color.FromArgb(245, 245, 247)))
                {
                    e.Graphics.FillPath(bg, path);
                }
                using (var eye = new SolidBrush(Color.FromArgb(17, 17, 19)))
                {
                    e.Graphics.FillRectangle(eye, 44, 46, 7, 15);
                    e.Graphics.FillRectangle(eye, 57, 46, 7, 15);
                }
                // 底部 1px 细分隔线
                using (var pen = new Pen(Color.FromArgb(42, 42, 48), 1))
                {
                    e.Graphics.DrawLine(pen, 0, headerPanel.Height - 1, headerPanel.Width, headerPanel.Height - 1);
                }
            };

            var titleLbl = new Label
            {
                Text = "StarBot · 星穹小伴",
                Font = new Font("Microsoft YaHei UI", 16f, FontStyle.Bold),
                ForeColor = Color.FromArgb(250, 250, 252),
                Location = new Point(98, 25),
                AutoSize = true,
            };
            var subLbl = new Label
            {
                Text = "v" + Program.AppVersion + "  ·  零账号 P2P 加密群聊 · 100MB 原图视频直传 · AI 工作台",
                Font = new Font("Microsoft YaHei UI", 8.8f),
                ForeColor = Color.FromArgb(156, 156, 166),
                Location = new Point(100, 58),
                AutoSize = true,
            };
            var cleanBadge = new Label
            {
                Text = "安装到当前用户目录，个人会话和配置单独保存",
                Font = new Font("Microsoft YaHei UI", 8.5f),
                ForeColor = Color.FromArgb(16, 185, 129),
                Location = new Point(100, 82),
                AutoSize = true,
            };
            headerPanel.Controls.Add(titleLbl);
            headerPanel.Controls.Add(subLbl);
            headerPanel.Controls.Add(cleanBadge);
            Controls.Add(headerPanel);

            // 安装目录选择区
            var dirLbl = new Label
            {
                Text = "安装位置（请选择空目录，或上次安装使用的目录）",
                ForeColor = Color.FromArgb(182, 182, 192),
                Location = new Point(28, 132),
                AutoSize = true,
            };
            Controls.Add(dirLbl);

            _dirBox = new TextBox
            {
                Text = initialDir,
                Location = new Point(28, 158),
                Size = new Size(436, 28),
                BackColor = Color.FromArgb(28, 28, 33),
                ForeColor = Color.FromArgb(245, 245, 247),
                BorderStyle = BorderStyle.FixedSingle,
            };
            Controls.Add(_dirBox);

            _browseBtn = new Button
            {
                Text = "浏览…",
                Location = new Point(472, 157),
                Size = new Size(80, 28),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(36, 36, 42),
                ForeColor = Color.FromArgb(240, 240, 245),
                Cursor = Cursors.Hand,
            };
            _browseBtn.FlatAppearance.BorderColor = Color.FromArgb(62, 62, 70);
            _browseBtn.Click += (s, e) =>
            {
                using (var fbd = new FolderBrowserDialog
                {
                    Description = "选择 StarBot 星穹小伴安装目录",
                    SelectedPath = _dirBox.Text,
                })
                {
                    if (fbd.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(fbd.SelectedPath))
                    {
                        _dirBox.Text = fbd.SelectedPath;
                    }
                }
            };
            Controls.Add(_browseBtn);

            // 快捷选项
            _chkDesktop = new CheckBox
            {
                Text = "创建桌面快捷方式（星穹小伴）",
                Checked = true,
                ForeColor = Color.FromArgb(228, 228, 234),
                Location = new Point(28, 202),
                AutoSize = true,
            };
            _chkStartMenu = new CheckBox
            {
                Text = "添加到开始菜单与系统应用卸载列表",
                Checked = true,
                ForeColor = Color.FromArgb(228, 228, 234),
                Location = new Point(28, 230),
                AutoSize = true,
            };
            _chkLaunch = new CheckBox
            {
                Text = "安装完成后立即启动星穹小伴",
                Checked = true,
                ForeColor = Color.FromArgb(228, 228, 234),
                Location = new Point(28, 258),
                AutoSize = true,
            };
            Controls.Add(_chkDesktop);
            Controls.Add(_chkStartMenu);
            Controls.Add(_chkLaunch);

            // 进度条与状态字
            _statusLabel = new Label
            {
                Text = "安装前请先从托盘退出正在运行的星穹小伴。",
                ForeColor = Color.FromArgb(156, 156, 166),
                Location = new Point(28, 296),
                Size = new Size(524, 22),
            };
            Controls.Add(_statusLabel);

            _progressBar = new ProgressBar
            {
                Location = new Point(28, 322),
                Size = new Size(524, 10),
                Minimum = 0,
                Maximum = 100,
                Style = ProgressBarStyle.Continuous,
            };
            Controls.Add(_progressBar);

            // 底部按钮
            _cancelBtn = new Button
            {
                Text = "取消",
                Location = new Point(352, 348),
                Size = new Size(90, 34),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(30, 30, 35),
                ForeColor = Color.FromArgb(200, 200, 210),
                Cursor = Cursors.Hand,
            };
            _cancelBtn.FlatAppearance.BorderColor = Color.FromArgb(55, 55, 62);
            _cancelBtn.Click += (s, e) => Close();
            Controls.Add(_cancelBtn);

            _installBtn = new Button
            {
                Text = "立即安装",
                Location = new Point(450, 348),
                Size = new Size(102, 34),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(245, 245, 247),
                ForeColor = Color.FromArgb(17, 17, 19),
                Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold),
                Cursor = Cursors.Hand,
            };
            _installBtn.FlatAppearance.BorderSize = 0;
            _installBtn.Click += async (s, e) => await OnInstallClickedAsync();
            Controls.Add(_installBtn);
            FormClosing += (_, e) => { if (_installing && !_finished) e.Cancel = true; };
        }

        private async Task OnInstallClickedAsync()
        {
            if (_finished)
            {
                if (_chkLaunch.Checked) InstallerCore.LaunchInstalledApp(_installedDir);
                Close();
                return;
            }
            if (_installing) return;

            string dir = _dirBox.Text.Trim();
            if (string.IsNullOrEmpty(dir))
            {
                MessageBox.Show(this, "请先选择有效的安装目录。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            _installing = true;
            _installBtn.Enabled = false;
            _browseBtn.Enabled = false;
            _dirBox.Enabled = false;
            _chkDesktop.Enabled = false;
            _chkStartMenu.Enabled = false;
            _cancelBtn.Enabled = false;

            bool desktop = _chkDesktop.Checked;
            bool startMenu = _chkStartMenu.Checked;

            try
            {
                await Task.Run(() =>
                {
                    InstallerCore.PerformInstall(
                        dir,
                        createDesktop: desktop,
                        createStartMenu: startMenu,
                        registerUninstall: startMenu,
                        onProgress: (pct, msg) =>
                        {
                            BeginInvoke((Action)(() =>
                            {
                                _progressBar.Value = Math.Max(0, Math.Min(100, pct));
                                _statusLabel.Text = msg;
                            }));
                        });
                });

                _finished = true;
                _installedDir = dir;
                _statusLabel.ForeColor = Color.FromArgb(16, 185, 129);
                _statusLabel.Text = "安装完成。已有同名快捷方式会保留。";
                _installBtn.Text = _chkLaunch.Checked ? "完成并启动" : "完成";
                _installBtn.Enabled = true;
                _cancelBtn.Text = "关闭";
                _cancelBtn.Enabled = true;
            }
            catch (Exception ex)
            {
                _installing = false;
                _installBtn.Enabled = true;
                _browseBtn.Enabled = true;
                _dirBox.Enabled = true;
                _chkDesktop.Enabled = true;
                _chkStartMenu.Enabled = true;
                _cancelBtn.Enabled = true;
                _statusLabel.ForeColor = Color.FromArgb(248, 113, 113);
                _statusLabel.Text = "安装失败：" + ex.Message;
                MessageBox.Show(this, "安装过程中发生错误：\n\n" + ex.Message, "安装失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private static GraphicsPath RoundedRect(Rectangle bounds, int radius)
        {
            int d = radius * 2;
            var path = new GraphicsPath();
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}
