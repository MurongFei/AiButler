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

        public MainWindow()
        {
            InitializeComponent();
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
            catch (Exception ex)
            {
                OutputBox.Text += $"检查提醒出错：{ex.Message}\n";
            }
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
                OutputBox.Text += "管家：尚未设置 API Key，AI 功能暂不可用。点击“设置Key”可重新设置。\n\n";
                return;
            }

            _apiKey = input.Trim();
            SaveApiKey(_apiKey);
            InitAI();
            OutputBox.Text += "管家：API Key 已保存。\n\n";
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

        private async void SendButton_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_apiKey))
            {
                OutputBox.Text += "管家：请先点击“设置Key”填入 DeepSeek API Key。\n\n";
                return;
            }

            var userInput = InputBox.Text.Trim();
            if (string.IsNullOrEmpty(userInput)) return;

            SendButton.IsEnabled = false;
            OutputBox.Text += $"你：{userInput}\n";

            try
            {
                var tools = new[] { AIFunctionFactory.Create(AddReminder) };
                var chatOptions = new ChatOptions { Tools = tools };

                var userInputWithTime = $"[当前时间：{DateTime.Now:yyyy-MM-dd HH:mm dddd}]\n{userInput}";
                var response = await _chatClient.GetResponseAsync(userInputWithTime, chatOptions);
                OutputBox.Text += $"管家：{response.Text}\n\n";
            }
            catch (Exception ex)
            {
                OutputBox.Text += $"出错：{ex.Message}\n\n";
            }
            finally
            {
                SendButton.IsEnabled = true;
                InputBox.Clear();
                OutputBox.ScrollToEnd();
            }
        }

        private async void BalanceButton_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_apiKey))
            {
                OutputBox.Text += "管家：请先设置 API Key。\n\n";
                return;
            }

            BalanceButton.IsEnabled = false;
            OutputBox.Text += "你：查余额\n";

            try
            {
                using var http = new HttpClient();
                http.DefaultRequestHeaders.Add("Authorization", $"Bearer {_apiKey}");

                var resp = await http.GetAsync("https://api.deepseek.com/user/balance");
                var body = await resp.Content.ReadAsStringAsync();

                if (!resp.IsSuccessStatusCode)
                {
                    OutputBox.Text += $"管家：查询失败（{(int)resp.StatusCode}）：{body}\n\n";
                    return;
                }

                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;

                var available = root.GetProperty("is_available").GetBoolean();
                var infos = root.GetProperty("balance_infos");

                var sb = new System.Text.StringBuilder();
                sb.AppendLine($"管家：账户可用状态：{(available ? "正常" : "不可用")}");
                foreach (var info in infos.EnumerateArray())
                {
                    var currency = info.GetProperty("currency").GetString();
                    var total = info.GetProperty("total_balance").GetString();
                    var granted = info.GetProperty("granted_balance").GetString();
                    var topped = info.GetProperty("topped_up_balance").GetString();
                    sb.AppendLine($"币种 {currency}：总余额 {total}（赠送 {granted} / 充值 {topped}）");
                }
                OutputBox.Text += sb.ToString() + "\n";
            }
            catch (Exception ex)
            {
                OutputBox.Text += $"管家：查余额出错：{ex.Message}\n\n";
            }
            finally
            {
                BalanceButton.IsEnabled = true;
                OutputBox.ScrollToEnd();
            }
        }
    }
}