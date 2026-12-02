using System.Windows;
using System.Windows.Forms;
using Microsoft.Extensions.AI;
using OpenAI;
using System.ClientModel;
using System.ComponentModel;
using Microsoft.Data.Sqlite;
using System.IO;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Linq;
using System.Management; // 确保 csproj 里引用了 System.Management
using System.Management;

namespace AiButler
{
    public partial class MainWindow : Window
    {
        private NotifyIcon _trayIcon = null!;
        private IChatClient _chatClient = null!;
        private System.Windows.Threading.DispatcherTimer _timer = null!;
        private string _apiKey = string.Empty;

        private readonly string _dbPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AiButler", "reminders.db");

        private readonly string _configPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AiButler", "config.json");

        public class ChatMessage
        {
            public string Sender { get; set; } = "";
            public string Message { get; set; } = "";
            public string Color { get; set; } = "";
            public string Align { get; set; } = "";
            public string TextColor { get; set; } = "#333333";
        }

        public MainWindow()
        {
            InitializeComponent();
            ChatList.ItemsSource = new System.Collections.ObjectModel.ObservableCollection<ChatMessage>();

            InitDb();
            InitTray();
            LoadOrPromptKey();
            InitTimer();

            this.Closing += (s, e) =>
            {
                e.Cancel = true;
                this.Hide();
            };
        }

        private void AddChatMessage(string sender, string message)
        {
            var list = (System.Collections.ObjectModel.ObservableCollection<ChatMessage>)ChatList.ItemsSource;

            list.Add(new ChatMessage
            {
                Sender = sender,
                Message = message,
                Color = sender == "你" ? "#0078D7" : (sender == "系统" ? "#FFEBEE" : "#F0F0F0"),
                TextColor = sender == "你" ? "#FFFFFF" : "#333333",
                Align = sender == "你" ? "Right" : "Left"
            });

            if (list.Count > 0)
            {
                ChatList.ScrollIntoView(list[list.Count - 1]);
            }
        }

        private void InitDb()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_dbPath)!);
            using var conn = new SqliteConnection($"Data Source={_dbPath}");
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS reminders (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    content TEXT NOT NULL,
                    trigger_at TEXT NOT NULL,
                    done INTEGER NOT NULL DEFAULT 0
                );";
            cmd.ExecuteNonQuery();
        }

        private void InitTimer()
        {
            _timer = new System.Windows.Threading.DispatcherTimer();
            _timer.Interval = TimeSpan.FromSeconds(30);
            _timer.Tick += (s, e) => CheckReminders();
            _timer.Start();
        }

        private void CheckReminders()
        {
            try
            {
                using var conn = new SqliteConnection($"Data Source={_dbPath}");
                conn.Open();

                var due = new List<(long id, string content)>();
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = @"
                        SELECT id, content FROM reminders
                        WHERE done = 0 AND trigger_at <= $now;";
                    cmd.Parameters.AddWithValue("$now", DateTime.Now.ToString("yyyy-MM-dd HH:mm"));
                    using var reader = cmd.ExecuteReader();
                    while (reader.Read())
                        due.Add((reader.GetInt64(0), reader.GetString(1)));
                }

                foreach (var (id, content) in due)
                {
                    _trayIcon.ShowBalloonTip(
                        10000, "AI管家提醒", content,
                        ToolTipIcon.Info);

                    using var up = conn.CreateCommand();
                    up.CommandText = "UPDATE reminders SET done = 1 WHERE id = $id;";
                    up.Parameters.AddWithValue("$id", id);
                    up.ExecuteNonQuery();
                }
            }
            catch { }
        }

        private void InitTray()
        {
            try
            {
                _trayIcon = new NotifyIcon();
                _trayIcon.Icon = System.Drawing.SystemIcons.Application;
                _trayIcon.Text = "AI管家";
                _trayIcon.Visible = true;

                _trayIcon.DoubleClick += (s, e) =>
                {
                    this.Show();
                    this.WindowState = WindowState.Normal;
                    this.Activate();
                };

                var menu = new ContextMenuStrip();
                menu.Items.Add("打开", null, (s, e) =>
                {
                    this.Show();
                    this.WindowState = WindowState.Normal;
                    this.Activate();
                });
                menu.Items.Add("退出", null, (s, e) =>
                {
                    _trayIcon.Visible = false;
                    _trayIcon.Dispose();
                    System.Windows.Application.Current.Shutdown();
                });
                _trayIcon.ContextMenuStrip = menu;
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show("托盘初始化失败：" + ex.Message);
            }
        }

        private void LoadOrPromptKey()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_configPath)!);

                if (File.Exists(_configPath))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(File.ReadAllText(_configPath));
                        _apiKey = doc.RootElement.GetProperty("DeepSeekApiKey").GetString() ?? "";
                    }
                    catch { _apiKey = ""; }
                }

                if (string.IsNullOrWhiteSpace(_apiKey))
                    PromptForApiKey();
                else
                    InitAI();
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show("初始化 Key 时出错：" + ex.Message, "错误提示");
            }
        }

        private void InitAI()
        {
            if (string.IsNullOrWhiteSpace(_apiKey)) return;

            var options = new OpenAIClientOptions
            {
                Endpoint = new Uri("https://api.deepseek.com")
            };

            var openAiClient = new OpenAIClient(
                new ApiKeyCredential(_apiKey),
                options);

            _chatClient = openAiClient
                .GetChatClient("deepseek-flash")
                .AsIChatClient()
                .AsBuilder()
                .UseFunctionInvocation()
                .Build();
        }

        private void PromptForApiKey()
        {
            var input = Microsoft.VisualBasic.Interaction.InputBox(
                "请输入你的 DeepSeek API Key（以 sk- 开头）：",
                "设置 API Key",
                "");

            if (string.IsNullOrWhiteSpace(input))
            {
                AddChatMessage("系统", "尚未设置 API Key，AI 功能暂不可用。点击“设置Key”可重新设置。");
                return;
            }

            _apiKey = input.Trim();
            SaveApiKey(_apiKey);
            InitAI();
            AddChatMessage("系统", "API Key 已保存。");
        }

        private void SaveApiKey(string key)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_configPath)!);
            var json = $"{{\"DeepSeekApiKey\":\"{key}\"}}";
            File.WriteAllText(_configPath, json);
        }

        private void SettingsButton_Click(object sender, RoutedEventArgs e)
        {
            PromptForApiKey();
        }

        [Description("添加一条备忘录提醒")]
        private string AddReminder(
            [Description("提醒内容")] string content,
            [Description("触发时间，格式 yyyy-MM-dd HH:mm，必须是具体的日期时间")] string time)
        {
            try
            {
                if (!DateTime.TryParse(time, out var dt))
                    return $"时间格式无法识别：{time}，请用 yyyy-MM-dd HH:mm 格式。";

                using var conn = new SqliteConnection($"Data Source={_dbPath}");
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    INSERT INTO reminders (content, trigger_at) VALUES ($c, $t);";
                cmd.Parameters.AddWithValue("$c", content);
                cmd.Parameters.AddWithValue("$t", dt.ToString("yyyy-MM-dd HH:mm"));
                cmd.ExecuteNonQuery();

                return $"已保存备忘录：{content}，将于 {dt:yyyy-MM-dd HH:mm} 提醒。";
            }
            catch (Exception ex)
            {
                return $"保存备忘录失败：{ex.Message}";
            }
        }

        [Description("获取当前所有未完成的备忘录提醒列表。")]
        private string ListReminders()
        {
            try
            {
                using var conn = new SqliteConnection($"Data Source={_dbPath}");
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT content, trigger_at FROM reminders WHERE done = 0 ORDER BY trigger_at ASC;";
                using var reader = cmd.ExecuteReader();

                var list = new List<string>();
                while (reader.Read())
                {
                    list.Add($"- {reader.GetString(1)}：{reader.GetString(0)}");
                }

                if (list.Count == 0) return "当前没有未完成的备忘录提醒。";
                return "当前的未完成提醒如下：\n" + string.Join("\n", list);
            }
            catch (Exception ex) { return $"获取备忘录失败：{ex.Message}"; }
        }

        [Description("在电脑中搜索文件。")]
        private string SearchFiles(
            [Description("目录路径")] string directory,
            [Description("文件名关键字")] string keyword,
            [Description("扩展名，如 .pdf")] string extension)
        {
            try
            {
                if (!Directory.Exists(directory)) return $"找不到目录：{directory}";
                var files = Directory.EnumerateFiles(directory, "*.*", SearchOption.AllDirectories)
                    .Where(f => (string.IsNullOrEmpty(keyword) || Path.GetFileName(f).Contains(keyword, StringComparison.OrdinalIgnoreCase)) &&
                                (string.IsNullOrEmpty(extension) || Path.GetExtension(f).Equals(extension, StringComparison.OrdinalIgnoreCase)))
                    .Take(20).ToList();
                if (files.Count == 0) return $"未找到匹配的文件。";
                return $"找到以下文件：\n{string.Join("\n", files)}";
            }
            catch (Exception ex) { return $"搜索出错：{ex.Message}"; }
        }

        [Description("扫描临时垃圾文件。")]
        private string ScanJunkFiles()
        {
            try
            {
                long totalSize = 0;
                var report = new System.Text.StringBuilder("垃圾扫描结果：\n");
                var tempPath = Path.GetTempPath();
                long tempSize = GetDirectorySize(tempPath);
                report.AppendLine($"- 系统临时文件：{FormatSize(tempSize)}");
                totalSize += tempSize;

                var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                var chromeCache = Path.Combine(localAppData, @"Google\Chrome\User Data\Default\Cache");
                var edgeCache = Path.Combine(localAppData, @"Microsoft\Edge\User Data\Default\Cache");
                long browserSize = (Directory.Exists(chromeCache) ? GetDirectorySize(chromeCache) : 0) +
                                   (Directory.Exists(edgeCache) ? GetDirectorySize(edgeCache) : 0);
                report.AppendLine($"- 浏览器缓存：{FormatSize(browserSize)}");
                totalSize += browserSize;

                report.AppendLine($"总计可释放：{FormatSize(totalSize)}");
                return report.ToString();
            }
            catch (Exception ex) { return $"扫描出错：{ex.Message}"; }
        }

        [Description("执行垃圾清理。")]
        private string CleanJunkFiles()
        {
            try
            {
                int deleted = 0, failed = 0;
                var tempPath = Path.GetTempPath();
                var (d, f) = DeleteDirectoryContents(tempPath);
                deleted += d; failed += f;

                var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                var chromeCache = Path.Combine(localAppData, @"Google\Chrome\User Data\Default\Cache");
                var edgeCache = Path.Combine(localAppData, @"Microsoft\Edge\User Data\Default\Cache");
                if (Directory.Exists(chromeCache)) { var (cd, cf) = DeleteDirectoryContents(chromeCache); deleted += cd; failed += cf; }
                if (Directory.Exists(edgeCache)) { var (ed, ef) = DeleteDirectoryContents(edgeCache); deleted += ed; failed += ef; }

                return $"清理完成。成功删除 {deleted} 个文件，{failed} 个文件因被占用跳过。";
            }
            catch (Exception ex) { return $"清理出错：{ex.Message}"; }
        }

        [Description("诊断电脑卡顿原因。")]
        private string DiagnoseSystem()
        {
            try
            {
                var report = new System.Text.StringBuilder();
                var memInfo = new Microsoft.VisualBasic.Devices.ComputerInfo();
                report.AppendLine($"【内存】总内存 {memInfo.TotalPhysicalMemory / 1024.0 / 1024.0 / 1024.0:F1} GB，可用 {memInfo.AvailablePhysicalMemory / 1024.0 / 1024.0 / 1024.0:F1} GB。");

                var cDrive = DriveInfo.GetDrives().FirstOrDefault(d => d.Name == "C:\\");
                if (cDrive != null && cDrive.IsReady)
                    report.AppendLine($"【C盘空间】剩余 {cDrive.AvailableFreeSpace / 1024 / 1024 / 1024} GB。");

                report.AppendLine("\n【高内存占用进程（前5名）】");
                var processes = System.Diagnostics.Process.GetProcesses()
                    .Where(p => p.Id != 0 && p.Id != 4)
                    .Select(p => new { Name = p.ProcessName, MemoryMB = p.WorkingSet64 / 1024 / 1024 })
                    .OrderByDescending(p => p.MemoryMB)
                    .Take(5).ToList();

                foreach (var p in processes)
                    report.AppendLine($"- {p.Name}：占用内存 {p.MemoryMB} MB");

                report.AppendLine("\n【无响应（卡死）的进程】");
                var unresponsive = System.Diagnostics.Process.GetProcesses()
                    .Where(p => !p.Responding && !string.IsNullOrEmpty(p.MainWindowTitle)).ToList();
                if (unresponsive.Count == 0) report.AppendLine("暂无发现无响应的程序。");
                else foreach (var p in unresponsive) report.AppendLine($"- {p.ProcessName} 处于无响应状态！");

                return report.ToString();
            }
            catch (Exception ex) { return $"诊断出错：{ex.Message}"; }
        }

        [Description("扫描当前电脑连接的打印机状态。")]
        private string ScanPrinters()
        {
            try
            {
                var report = new System.Text.StringBuilder("打印机扫描结果：\n");
                report.AppendLine("【本地打印机状态】");
                using (var searcher = new ManagementObjectSearcher("SELECT * FROM Win32_Printer"))
                {
                    bool found = false;
                    foreach (var printer in searcher.Get())
                    {
                        string name = printer["Name"]?.ToString() ?? "未知";
                        bool workOffline = (bool)(printer["WorkOffline"] ?? false);
                        report.AppendLine($"- {name}：{(workOffline ? "离线" : "在线/就绪")}");
                        found = true;
                    }
                    if (!found) report.AppendLine("未发现已安装的本地打印机。");
                }

                report.AppendLine("\n【未安装驱动的硬件检查】");
                using (var searcher = new ManagementObjectSearcher("SELECT * FROM Win32_PnPEntity WHERE PNPClass = 'Printer' OR Name LIKE '%Printer%'"))
                {
                    bool found = false;
                    foreach (var device in searcher.Get())
                    {
                        report.AppendLine($"- 发现硬件：{device["Name"]} (状态: {device["Status"]})");
                        found = true;
                    }
                    if (!found) report.AppendLine("未发现新插入的 USB 打印机硬件。");
                }
                return report.ToString();
            }
            catch (Exception ex) { return $"扫描出错：{ex.Message}"; }
        }

        [Description("静默安装打印机。")]
        private string SilentInstallPrinter(
            [Description("打印机型号，例如 'HP LaserJet 1020'")] string printerModel,
            [Description("连接方式，填 'USB' 或 'Network'")] string connectionType,
            [Description("网络打印机 IP 地址，USB 则留空")] string ipAddress = "")
        {
            try
            {
                string script = "";
                if (connectionType.Equals("USB", StringComparison.OrdinalIgnoreCase))
                {
                    script = $@"
                        $driver = '{printerModel}'
                        try {{
                            Add-PrinterDriver -Name $driver -ErrorAction Stop
                            $port = (Get-PrinterPort | Where-Object {{ $_.Name -like 'USB*' }} | Select-Object -First 1).Name
                            if ($port) {{
                                Add-Printer -Name $driver -DriverName $driver -PortName $port -ErrorAction Stop
                                Write-Output 'SUCCESS'
                            }} else {{ Write-Output 'ERROR: 未检测到 USB 端口，请确认打印机已开机并插入电脑' }}
                        }} catch {{ Write-Output ('ERROR: ' + $_.Exception.Message) }}";
                }
                else if (connectionType.Equals("Network", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(ipAddress))
                {
                    script = $@"
                        $driver = '{printerModel}'
                        $ip = '{ipAddress}'
                        $portName = ""IP_$ip""
                        try {{
                            Add-PrinterPort -Name $portName -PrinterHostAddress $ip -ErrorAction Stop
                            Add-PrinterDriver -Name $driver -ErrorAction Stop
                            Add-Printer -Name $driver -DriverName $driver -PortName $portName -ErrorAction Stop
                            Write-Output 'SUCCESS'
                        }} catch {{ Write-Output ('ERROR: ' + $_.Exception.Message) }}";
                }
                else return "安装网络打印机必须提供 IP 地址。";

                var processInfo = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -ExecutionPolicy Bypass -Command \"{script}\"",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using var process = System.Diagnostics.Process.Start(processInfo);
                string output = process?.StandardOutput.ReadToEnd() ?? "";
                process?.WaitForExit();

                if (output.Contains("SUCCESS"))
                    return $"超级棒！已成功静默安装打印机：{printerModel}。";
                else
                    return $"自动安装遇到阻碍。系统返回：{output}\n建议检查线路是否通，或使用系统向导手动安装。";
            }
            catch (Exception ex) { return $"执行出错：{ex.Message}"; }
        }

        private static string FormatSize(long bytes)
        {
            if (bytes < 1024) return $"{bytes} B";
            if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F2} KB";
            if (bytes < 1024 * 1024 * 1024) return $"{bytes / 1024.0 / 1024.0:F2} MB";
            return $"{bytes / 1024.0 / 1024.0 / 1024.0:F2} GB";
        }

        private static long GetDirectorySize(string path)
        {
            if (!Directory.Exists(path)) return 0;
            long size = 0;
            try { foreach (var file in Directory.EnumerateFiles(path, "*.*", SearchOption.AllDirectories)) { try { size += new FileInfo(file).Length; } catch { } } } catch { }
            return size;
        }

        private static (int deleted, int failed) DeleteDirectoryContents(string path)
        {
            int deleted = 0, failed = 0;
            if (!Directory.Exists(path)) return (0, 0);
            try { foreach (var file in Directory.EnumerateFiles(path, "*.*", SearchOption.AllDirectories)) { try { File.Delete(file); deleted++; } catch { failed++; } } } catch { }
            return (deleted, failed);
        }

        private async void SendButton_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_apiKey))
            {
                AddChatMessage("系统", "请先点击“设置Key”填入 DeepSeek API Key。");
                return;
            }

            var userInput = InputBox.Text.Trim();
            if (string.IsNullOrEmpty(userInput)) return;

            InputBox.Clear();
            SendButton.IsEnabled = false;
            AddChatMessage("你", userInput);

            var typingMsg = new ChatMessage
            {
                Sender = "管家",
                Message = "正在思考...",
                Color = "#F0F0F0",
                TextColor = "#888888",
                Align = "Left"
            };

            var list = (System.Collections.ObjectModel.ObservableCollection<ChatMessage>)ChatList.ItemsSource;
            list.Add(typingMsg);
            ChatList.ScrollIntoView(typingMsg);

            try
            {
                var tools = new[] {
                    AIFunctionFactory.Create(AddReminder),
                    AIFunctionFactory.Create(ListReminders),
                    AIFunctionFactory.Create(SearchFiles),
                    AIFunctionFactory.Create(ScanJunkFiles),
                    AIFunctionFactory.Create(CleanJunkFiles),
                    AIFunctionFactory.Create(DiagnoseSystem),
                    AIFunctionFactory.Create(ScanPrinters),
                    AIFunctionFactory.Create(SilentInstallPrinter)
                };
                var chatOptions = new ChatOptions { Tools = tools };

                var userInputWithTime = $@"你是一个 Windows 系统的智能 AI 电脑管家。
当前时间：{DateTime.Now:yyyy-MM-dd HH:mm dddd}。
处理打印机请求的逻辑：
1. 如果用户说要用 USB 连接（或没说），但没给出具体型号，请询问型号。
2. 如果用户给出了型号（如 HP 1020），请立刻调用 SilentInstallPrinter 工具，connectionType 传 'USB'。
3. 如果用户说是网络打印机，请先问清楚打印机的 IP 地址（例如 192.168.1.100）。
4. 如果用户给了 IP 地址，请调用 SilentInstallPrinter 工具，connectionType 传 'Network'，并填入 IP。
5. 如果安装工具返回失败（提示未检测到端口），请提醒用户检查 USB 线或打印机电源。
请使用纯文本简短回复，不要使用 Markdown 表格。用户说：{userInput}";

                var response = await _chatClient.GetResponseAsync(userInputWithTime, chatOptions);

                list.Remove(typingMsg);
                AddChatMessage("管家", TextHelper.CleanMarkdown(response.Text));
            }
            catch (Exception ex)
            {
                if (list.Contains(typingMsg)) list.Remove(typingMsg);
                AddChatMessage("系统", $"出错：{ex.Message}");
            }
            finally
            {
                SendButton.IsEnabled = true;
                InputBox.Focus();
            }
        }

        private void InputBox_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter &&
                (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Shift) == 0)
            {
                e.Handled = true;
                SendButton_Click(sender, e);
            }
        }

        private async void BalanceButton_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_apiKey))
            {
                AddChatMessage("系统", "请先设置 API Key。");
                return;
            }

            BalanceButton.IsEnabled = false;
            AddChatMessage("你", "查余额");

            try
            {
                using var http = new HttpClient();
                http.DefaultRequestHeaders.Add("Authorization", $"Bearer {_apiKey}");
                var resp = await http.GetAsync("https://api.deepseek.com/user/balance");
                var body = await resp.Content.ReadAsStringAsync();

                if (!resp.IsSuccessStatusCode) { AddChatMessage("系统", $"查询失败（{(int)resp.StatusCode}）：{body}"); return; }

                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                var available = root.GetProperty("is_available").GetBoolean();
                var infos = root.GetProperty("balance_infos");

                var sb = new System.Text.StringBuilder();
                sb.AppendLine($"账户可用状态：{(available ? "正常" : "不可用")}");
                foreach (var info in infos.EnumerateArray())
                    sb.AppendLine($"币种 {info.GetProperty("currency")}：总余额 {info.GetProperty("total_balance")}（赠送 {info.GetProperty("granted_balance")} / 充值 {info.GetProperty("topped_up_balance")}）");

                AddChatMessage("管家", sb.ToString());
            }
            catch (Exception ex) { AddChatMessage("系统", $"查余额出错：{ex.Message}"); }
            finally { BalanceButton.IsEnabled = true; }
        }
    }

    public static class TextHelper
    {
        public static string CleanMarkdown(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            var clean = text.Replace("**", "").Replace("###", "").Replace("##", "").Replace("#", "").Replace("```csharp", "").Replace("```json", "").Replace("```", "");
            var lines = clean.Split('\n');
            var result = new System.Text.StringBuilder();
            foreach (var line in lines)
            {
                var trimLine = line.Trim();
                if (trimLine.StartsWith("|") && trimLine.EndsWith("|") && trimLine.Contains("-")) continue;
                if (trimLine.StartsWith("|") && trimLine.EndsWith("|")) trimLine = trimLine.Trim('|').Replace("|", "  ");
                if (trimLine.StartsWith("- ") || trimLine.StartsWith("* ")) trimLine = "• " + trimLine.Substring(2);
                result.AppendLine(trimLine);
            }
            return result.ToString().Trim();
        }
    }
}