using System.Diagnostics;
using System.Reflection;
using System.Text;
using QRCoder;
using iPadDrawboard.Host.Models;
using iPadDrawboard.Host.Native;
using iPadDrawboard.Host.Server;
using iPadDrawboard.Host.Update;
using DrawingBitmap = System.Drawing.Bitmap;
using DrawingColor = System.Drawing.Color;
using DrawingFont = System.Drawing.Font;
using DrawingFontStyle = System.Drawing.FontStyle;
using DrawingImage = System.Drawing.Image;
using DrawingPoint = System.Drawing.Point;
using DrawingRectangle = System.Drawing.Rectangle;
using DrawingSize = System.Drawing.Size;
using WinFormsTimer = System.Windows.Forms.Timer;

namespace iPadDrawboard.Host.UI;

public sealed class MainForm : Form
{
    private readonly TabletConfig _config;
    private readonly SyntheticPenInjector _penInjector;
    private readonly TabletWebServer _server;
    private readonly ScreenStreamService _streamService;
    private readonly WinFormsTimer _uiTimer;

    private readonly PictureBox _qrPictureBox;
    private readonly TextBox _urlTextBox;
    private readonly ComboBox _networkComboBox;
    private readonly ComboBox _monitorComboBox;
    private readonly CheckBox _lockAspectCheckBox;
    private readonly TrackBoxPanel _gammaPanel;

    private readonly CheckBox _streamEnabledCheckBox;
    private readonly CheckBox _showCursorCheckBox;
    private readonly ComboBox _resolutionComboBox;
    private readonly ComboBox _fpsComboBox;
    private readonly TrackBar _qualityTrackBar;
    private readonly Label _qualityValueLabel;
    private readonly Label _streamTelemetryLabel;

    private readonly Label _connectionBadge;
    private readonly Label _penStateLabel;
    private readonly Label _coordsLabel;
    private readonly Label _rateLabel;
    private readonly ProgressBar _pressureBar;
    private readonly Label _pressureValueLabel;
    private readonly Label _errorLabel;

    private readonly NotifyIcon _trayIcon;
    private readonly Button _updateButton;
    private ReleaseUpdateInfo? _pendingUpdate;
    private bool _checkingUpdate;
    private bool _allowExit;

    public MainForm(
        TabletConfig config,
        SyntheticPenInjector penInjector,
        TabletWebServer server,
        ScreenStreamService streamService)
    {
        _config = config;
        _penInjector = penInjector;
        _server = server;
        _streamService = streamService;

        string version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.2.0";
        Text = $"iPad Drawboard Host v{version} — Windows Ink 繪圖板 & 螢幕鏡像";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new DrawingSize(760, 676);
        BackColor = DrawingColor.FromArgb(24, 26, 32);
        ForeColor = DrawingColor.FromArgb(238, 240, 245);
        Font = new DrawingFont("Segoe UI", 9.5f);

        // === Left column: Connection & QR ===
        var leftCard = CreateCard(18, 18, 300, 484);
        Controls.Add(leftCard);

        var titleLabel = new Label
        {
            Text = "iPad 掃碼連線",
            Font = new DrawingFont("Segoe UI", 12f, DrawingFontStyle.Bold),
            ForeColor = DrawingColor.White,
            Location = new DrawingPoint(16, 14),
            AutoSize = true
        };
        leftCard.Controls.Add(titleLabel);

        _updateButton = CreateButton("檢查更新", 196, 12, 88, 26);
        _updateButton.Font = new DrawingFont("Segoe UI", 8.5f);
        _updateButton.Click += async (_, _) => await HandleUpdateButtonClickAsync();
        leftCard.Controls.Add(_updateButton);

        var subtitleLabel = new Label
        {
            Text = "請確認 iPad 與電腦在同一個 Wi-Fi 區網",
            ForeColor = DrawingColor.FromArgb(165, 173, 190),
            Location = new DrawingPoint(16, 40),
            Size = new DrawingSize(268, 20)
        };
        leftCard.Controls.Add(subtitleLabel);

        var qrFrame = new Panel
        {
            BackColor = DrawingColor.White,
            Location = new DrawingPoint(30, 68),
            Size = new DrawingSize(240, 240),
            Padding = new Padding(8)
        };
        _qrPictureBox = new PictureBox
        {
            Dock = DockStyle.Fill,
            SizeMode = PictureBoxSizeMode.Zoom,
            BackColor = DrawingColor.White
        };
        qrFrame.Controls.Add(_qrPictureBox);
        leftCard.Controls.Add(qrFrame);

        var netLabel = new Label
        {
            Text = "網卡位址 (IPv4)：",
            ForeColor = DrawingColor.FromArgb(180, 188, 204),
            Location = new DrawingPoint(16, 320),
            AutoSize = true
        };
        leftCard.Controls.Add(netLabel);

        _networkComboBox = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Location = new DrawingPoint(16, 342),
            Size = new DrawingSize(222, 28),
            BackColor = DrawingColor.FromArgb(36, 40, 50),
            ForeColor = DrawingColor.White,
            FlatStyle = FlatStyle.Flat
        };
        _networkComboBox.SelectedIndexChanged += (_, _) => UpdateUrlAndQr();
        leftCard.Controls.Add(_networkComboBox);

        var refreshNetBtn = CreateButton("↻", 244, 341, 40, 27);
        refreshNetBtn.Click += (_, _) => LoadNetworkAddresses();
        leftCard.Controls.Add(refreshNetBtn);

        _urlTextBox = new TextBox
        {
            ReadOnly = true,
            Location = new DrawingPoint(16, 380),
            Size = new DrawingSize(200, 26),
            BackColor = DrawingColor.FromArgb(18, 20, 26),
            ForeColor = DrawingColor.FromArgb(120, 200, 255),
            BorderStyle = BorderStyle.FixedSingle
        };
        leftCard.Controls.Add(_urlTextBox);

        var copyUrlBtn = CreateButton("複製", 222, 379, 62, 27);
        copyUrlBtn.Click += (_, _) =>
        {
            if (!string.IsNullOrEmpty(_urlTextBox.Text))
            {
                try { Clipboard.SetText(_urlTextBox.Text); } catch { return; }
                copyUrlBtn.Text = "已複製";
                var reset = new WinFormsTimer { Interval = 1200 };
                reset.Tick += (_, _) =>
                {
                    copyUrlBtn.Text = "複製";
                    reset.Stop();
                    reset.Dispose();
                };
                reset.Start();
            }
        };
        leftCard.Controls.Add(copyUrlBtn);

        var testLocalBtn = CreateButton("本機測試", 16, 414, 128, 28);
        testLocalBtn.Click += (_, _) =>
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = $"http://127.0.0.1:{_server.Port}/",
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show($"無法開啟瀏覽器：{ex.Message}", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        leftCard.Controls.Add(testLocalBtn);

        var firewallBtn = CreateButton("一鍵放行防火牆", 150, 414, 134, 28);
        firewallBtn.Click += (_, _) => OpenFirewallRule();
        leftCard.Controls.Add(firewallBtn);

        var listenHint = new Label
        {
            Text = $"監聽位址：{_server.BoundAddresses}",
            ForeColor = DrawingColor.FromArgb(145, 155, 172),
            Location = new DrawingPoint(16, 448),
            Size = new DrawingSize(268, 28),
            Font = new DrawingFont("Segoe UI", 8.5f)
        };
        leftCard.Controls.Add(listenHint);

        // === Right top card: Live Status ===
        var statusCard = CreateCard(334, 18, 408, 210);
        Controls.Add(statusCard);

        var statusHeader = new Label
        {
            Text = "即時輸入狀態",
            Font = new DrawingFont("Segoe UI", 11f, DrawingFontStyle.Bold),
            ForeColor = DrawingColor.White,
            Location = new DrawingPoint(16, 14),
            AutoSize = true
        };
        statusCard.Controls.Add(statusHeader);

        _connectionBadge = new Label
        {
            Text = "● 等待 iPad 連線",
            Font = new DrawingFont("Segoe UI", 9.5f, DrawingFontStyle.Bold),
            ForeColor = DrawingColor.FromArgb(245, 185, 70),
            Location = new DrawingPoint(170, 16),
            Size = new DrawingSize(222, 22),
            TextAlign = ContentAlignment.MiddleRight
        };
        statusCard.Controls.Add(_connectionBadge);

        _penStateLabel = new Label
        {
            Text = "狀態：待機中",
            Location = new DrawingPoint(16, 50),
            Size = new DrawingSize(210, 22)
        };
        statusCard.Controls.Add(_penStateLabel);

        _rateLabel = new Label
        {
            Text = "頻率：0 Hz",
            Location = new DrawingPoint(240, 50),
            Size = new DrawingSize(152, 22),
            TextAlign = ContentAlignment.MiddleRight,
            ForeColor = DrawingColor.FromArgb(165, 173, 190)
        };
        statusCard.Controls.Add(_rateLabel);

        _coordsLabel = new Label
        {
            Text = "座標：(0, 0)    傾角：(0°, 0°)",
            Location = new DrawingPoint(16, 78),
            Size = new DrawingSize(376, 22),
            ForeColor = DrawingColor.FromArgb(190, 198, 212)
        };
        statusCard.Controls.Add(_coordsLabel);

        var pressureLabel = new Label
        {
            Text = "壓感 (0 ~ 1024)：",
            Location = new DrawingPoint(16, 112),
            AutoSize = true,
            ForeColor = DrawingColor.FromArgb(180, 188, 204)
        };
        statusCard.Controls.Add(pressureLabel);

        _pressureValueLabel = new Label
        {
            Text = "0",
            Location = new DrawingPoint(310, 112),
            Size = new DrawingSize(82, 20),
            TextAlign = ContentAlignment.MiddleRight
        };
        statusCard.Controls.Add(_pressureValueLabel);

        _pressureBar = new ProgressBar
        {
            Location = new DrawingPoint(16, 136),
            Size = new DrawingSize(376, 18),
            Minimum = 0,
            Maximum = 1024,
            Style = ProgressBarStyle.Continuous
        };
        statusCard.Controls.Add(_pressureBar);

        _errorLabel = new Label
        {
            Text = _penInjector.LastError ?? "Windows Ink 虛擬筆已就緒",
            Location = new DrawingPoint(16, 166),
            Size = new DrawingSize(376, 36),
            ForeColor = _penInjector.IsDeviceReady
                ? DrawingColor.FromArgb(110, 215, 150)
                : DrawingColor.FromArgb(255, 110, 110)
        };
        statusCard.Controls.Add(_errorLabel);

        // === Right bottom card: Tablet Settings ===
        var settingsCard = CreateCard(334, 244, 408, 258);
        Controls.Add(settingsCard);

        var settingsHeader = new Label
        {
            Text = "繪圖板映射設定",
            Font = new DrawingFont("Segoe UI", 11f, DrawingFontStyle.Bold),
            ForeColor = DrawingColor.White,
            Location = new DrawingPoint(16, 14),
            AutoSize = true
        };
        settingsCard.Controls.Add(settingsHeader);

        var monitorLabel = new Label
        {
            Text = "映射目標螢幕：",
            Location = new DrawingPoint(16, 48),
            AutoSize = true,
            ForeColor = DrawingColor.FromArgb(180, 188, 204)
        };
        settingsCard.Controls.Add(monitorLabel);

        _monitorComboBox = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Location = new DrawingPoint(16, 70),
            Size = new DrawingSize(330, 28),
            BackColor = DrawingColor.FromArgb(36, 40, 50),
            ForeColor = DrawingColor.White,
            FlatStyle = FlatStyle.Flat
        };
        _monitorComboBox.SelectedIndexChanged += (_, _) => ApplySelectedMonitor();
        settingsCard.Controls.Add(_monitorComboBox);

        var refreshMonBtn = CreateButton("↻", 352, 69, 40, 27);
        refreshMonBtn.Click += (_, _) => LoadMonitors();
        settingsCard.Controls.Add(refreshMonBtn);

        _lockAspectCheckBox = new CheckBox
        {
            Text = "鎖定長寬比（在 iPad 顯示對應區域框，避免畫圓變橢圓）",
            Checked = _config.LockAspectRatio,
            Location = new DrawingPoint(16, 108),
            Size = new DrawingSize(376, 24),
            ForeColor = DrawingColor.FromArgb(225, 230, 240)
        };
        _lockAspectCheckBox.CheckedChanged += (_, _) =>
        {
            _config.LockAspectRatio = _lockAspectCheckBox.Checked;
        };
        settingsCard.Controls.Add(_lockAspectCheckBox);

        _gammaPanel = new TrackBoxPanel(_config);
        _gammaPanel.Location = new DrawingPoint(16, 142);
        _gammaPanel.Size = new DrawingSize(376, 80);
        settingsCard.Controls.Add(_gammaPanel);

        // === Bottom full-width card: Screen Mirroring (Phase 3) ===
        var streamCard = CreateCard(18, 514, 724, 146);
        Controls.Add(streamCard);

        var streamHeader = new Label
        {
            Text = "螢幕畫面串流 (類 Cintiq 鏡像)",
            Font = new DrawingFont("Segoe UI", 11f, DrawingFontStyle.Bold),
            ForeColor = DrawingColor.White,
            Location = new DrawingPoint(16, 12),
            AutoSize = true
        };
        streamCard.Controls.Add(streamHeader);

        _streamTelemetryLabel = new Label
        {
            Text = "待機中（iPad 開啟鏡像後自動開始）",
            Location = new DrawingPoint(280, 14),
            Size = new DrawingSize(428, 22),
            TextAlign = ContentAlignment.MiddleRight,
            ForeColor = DrawingColor.FromArgb(145, 195, 255)
        };
        streamCard.Controls.Add(_streamTelemetryLabel);

        _streamEnabledCheckBox = new CheckBox
        {
            Text = "啟用螢幕串流至 iPad",
            Checked = _config.StreamEnabled,
            Location = new DrawingPoint(16, 46),
            Size = new DrawingSize(186, 24),
            ForeColor = DrawingColor.FromArgb(225, 230, 240)
        };
        _streamEnabledCheckBox.CheckedChanged += (_, _) =>
        {
            _config.StreamEnabled = _streamEnabledCheckBox.Checked;
        };
        streamCard.Controls.Add(_streamEnabledCheckBox);

        _showCursorCheckBox = new CheckBox
        {
            Text = "顯示 Windows 游標",
            Checked = _config.StreamShowCursor,
            Location = new DrawingPoint(210, 46),
            Size = new DrawingSize(166, 24),
            ForeColor = DrawingColor.FromArgb(225, 230, 240)
        };
        _showCursorCheckBox.CheckedChanged += (_, _) =>
        {
            _config.StreamShowCursor = _showCursorCheckBox.Checked;
        };
        streamCard.Controls.Add(_showCursorCheckBox);

        var fpsLabel = new Label
        {
            Text = "目標幀率：",
            Location = new DrawingPoint(392, 49),
            AutoSize = true,
            ForeColor = DrawingColor.FromArgb(180, 188, 204)
        };
        streamCard.Controls.Add(fpsLabel);

        _fpsComboBox = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Location = new DrawingPoint(466, 45),
            Size = new DrawingSize(92, 26),
            BackColor = DrawingColor.FromArgb(36, 40, 50),
            ForeColor = DrawingColor.White,
            FlatStyle = FlatStyle.Flat
        };
        _fpsComboBox.Items.AddRange(["30 FPS", "60 FPS"]);
        _fpsComboBox.SelectedIndex = _config.StreamFps >= 50 ? 1 : 0;
        _fpsComboBox.SelectedIndexChanged += (_, _) =>
        {
            _config.StreamFps = _fpsComboBox.SelectedIndex == 0 ? 30 : 60;
        };
        streamCard.Controls.Add(_fpsComboBox);

        var qualityLabel = new Label
        {
            Text = "畫質：",
            Location = new DrawingPoint(574, 49),
            AutoSize = true,
            ForeColor = DrawingColor.FromArgb(180, 188, 204)
        };
        streamCard.Controls.Add(qualityLabel);

        _qualityValueLabel = new Label
        {
            Text = $"{_config.StreamQuality}%",
            Location = new DrawingPoint(622, 49),
            Size = new DrawingSize(86, 20),
            TextAlign = ContentAlignment.MiddleRight,
            ForeColor = DrawingColor.FromArgb(120, 200, 255)
        };
        streamCard.Controls.Add(_qualityValueLabel);

        var resLabel = new Label
        {
            Text = "解析度上限：",
            Location = new DrawingPoint(16, 86),
            AutoSize = true,
            ForeColor = DrawingColor.FromArgb(180, 188, 204)
        };
        streamCard.Controls.Add(resLabel);

        _resolutionComboBox = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Location = new DrawingPoint(104, 82),
            Size = new DrawingSize(222, 26),
            BackColor = DrawingColor.FromArgb(36, 40, 50),
            ForeColor = DrawingColor.White,
            FlatStyle = FlatStyle.Flat
        };
        _resolutionComboBox.Items.Add(new ResolutionOption(1280, "1280px（省頻寬 / 最低延遲）"));
        _resolutionComboBox.Items.Add(new ResolutionOption(1600, "1600px（均衡推薦）"));
        _resolutionComboBox.Items.Add(new ResolutionOption(1920, "1920px（Full HD 高畫質）"));
        _resolutionComboBox.Items.Add(new ResolutionOption(0, "原生解析度（最高頻寬）"));
        _resolutionComboBox.SelectedIndex = 1;
        _resolutionComboBox.SelectedIndexChanged += (_, _) =>
        {
            if (_resolutionComboBox.SelectedItem is ResolutionOption opt)
            {
                _config.StreamMaxWidth = opt.MaxWidth;
            }
        };
        streamCard.Controls.Add(_resolutionComboBox);

        _qualityTrackBar = new TrackBar
        {
            Location = new DrawingPoint(344, 80),
            Size = new DrawingSize(366, 34),
            Minimum = 50,
            Maximum = 92,
            Value = _config.StreamQuality,
            TickFrequency = 6,
            BackColor = DrawingColor.FromArgb(32, 35, 44)
        };
        _qualityTrackBar.ValueChanged += (_, _) =>
        {
            _config.StreamQuality = _qualityTrackBar.Value;
            _qualityValueLabel.Text = $"{_qualityTrackBar.Value}%";
        };
        streamCard.Controls.Add(_qualityTrackBar);

        var streamTip = new Label
        {
            Text = "提示：在 iPad 繪圖板上方開啟「螢幕鏡像」，畫面會自動對齊映射到 iPad 畫板區域（DXGI 硬體擷取＋局部更新）。",
            ForeColor = DrawingColor.FromArgb(145, 155, 172),
            Location = new DrawingPoint(16, 118),
            Size = new DrawingSize(692, 20),
            Font = new DrawingFont("Segoe UI", 8.5f)
        };
        streamCard.Controls.Add(streamTip);

        // === System Tray ===
        var trayMenu = new ContextMenuStrip();
        trayMenu.Items.Add("顯示主視窗", null, (_, _) => RestoreFromTray());
        trayMenu.Items.Add("檢查更新", null, async (_, _) =>
        {
            RestoreFromTray();
            await HandleUpdateButtonClickAsync();
        });
        trayMenu.Items.Add(new ToolStripSeparator());
        trayMenu.Items.Add("結束程式", null, (_, _) =>
        {
            _allowExit = true;
            Close();
        });

        _trayIcon = new NotifyIcon
        {
            Icon = SystemIcons.Application,
            Text = "iPad Drawboard Host",
            ContextMenuStrip = trayMenu,
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => RestoreFromTray();

        // Populate data
        LoadMonitors();
        LoadNetworkAddresses();

        // 20 FPS UI telemetry timer
        _uiTimer = new WinFormsTimer { Interval = 50 };
        _uiTimer.Tick += (_, _) => RefreshTelemetry();
        _uiTimer.Start();

        // Automatic background update check shortly after launch
        Shown += async (_, _) =>
        {
            await Task.Delay(1500);
            if (!IsDisposed)
            {
                await CheckForUpdateInternalAsync(interactive: false);
            }
        };
    }

    private static Panel CreateCard(int x, int y, int width, int height)
    {
        return new Panel
        {
            Location = new DrawingPoint(x, y),
            Size = new DrawingSize(width, height),
            BackColor = DrawingColor.FromArgb(32, 35, 44)
        };
    }

    private static Button CreateButton(string text, int x, int y, int width, int height)
    {
        var btn = new Button
        {
            Text = text,
            Location = new DrawingPoint(x, y),
            Size = new DrawingSize(width, height),
            FlatStyle = FlatStyle.Flat,
            BackColor = DrawingColor.FromArgb(52, 58, 74),
            ForeColor = DrawingColor.White,
            Cursor = Cursors.Hand
        };
        btn.FlatAppearance.BorderColor = DrawingColor.FromArgb(72, 80, 100);
        return btn;
    }

    private async Task HandleUpdateButtonClickAsync()
    {
        if (_pendingUpdate is not null)
        {
            PromptAndInstallUpdate(_pendingUpdate);
            return;
        }

        await CheckForUpdateInternalAsync(interactive: true);
    }

    private async Task CheckForUpdateInternalAsync(bool interactive)
    {
        if (_checkingUpdate || IsDisposed)
            return;

        _checkingUpdate = true;
        string prevText = _updateButton.Text;
        _updateButton.Enabled = false;
        if (interactive)
        {
            _updateButton.Text = "檢查中...";
        }

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var result = await AutoUpdater.CheckForUpdateAsync(cts.Token);

            if (IsDisposed)
                return;

            if (!result.Success)
            {
                if (interactive)
                {
                    MessageBox.Show(
                        $"無法檢查更新：{result.ErrorMessage}\n\n請確認網路連線正常，或稍後再試。",
                        "檢查更新失敗",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                }
                return;
            }

            if (result.UpdateAvailable && result.Release is not null)
            {
                _pendingUpdate = result.Release;
                _updateButton.Text = $"更新 {result.Release.TagName}";
                _updateButton.BackColor = DrawingColor.FromArgb(40, 128, 82);
                _updateButton.FlatAppearance.BorderColor = DrawingColor.FromArgb(72, 186, 122);

                PromptAndInstallUpdate(result.Release);
            }
            else if (interactive)
            {
                MessageBox.Show(
                    $"目前已是最新版本 (v{result.CurrentVersion.Major}.{result.CurrentVersion.Minor}.{result.CurrentVersion.Build})。",
                    "檢查更新",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
        }
        finally
        {
            _checkingUpdate = false;
            if (!IsDisposed)
            {
                _updateButton.Enabled = true;
                if (_pendingUpdate is null)
                {
                    _updateButton.Text = prevText == "檢查中..." ? "檢查更新" : prevText;
                }
            }
        }
    }

    private void PromptAndInstallUpdate(ReleaseUpdateInfo release)
    {
        double sizeMb = release.AssetSizeBytes / (1024.0 * 1024.0);
        string sizeText = sizeMb > 0 ? $"（約 {sizeMb:0.1} MB）" : string.Empty;

        var answer = MessageBox.Show(
            $"發現新版本 {release.TagName}（目前為 v{AutoUpdater.GetCurrentVersionString()}）{sizeText}。\n\n" +
            "是否立即下載並自動覆蓋更新、重新啟動程式？\n（更新後會保留原本路徑，無需重設防火牆）",
            "發現新版本",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Information);

        if (answer != DialogResult.Yes)
            return;

        if (!AutoUpdater.CanSelfReplaceExecutable(out string? exePath, out string? reason) || exePath is null)
        {
            var openPage = MessageBox.Show(
                $"{reason}\n\n是否改為開啟 GitHub Releases 下載頁面？",
                "無法自動覆蓋更新",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning);

            if (openPage == DialogResult.Yes)
            {
                try
                {
                    Process.Start(new ProcessStartInfo { FileName = release.HtmlUrl, UseShellExecute = true });
                }
                catch { }
            }
            return;
        }

        using var progressForm = new UpdateProgressForm(release, exePath);
        var dialogResult = progressForm.ShowDialog(this);

        if (dialogResult == DialogResult.OK && !string.IsNullOrEmpty(progressForm.DownloadedTempPath))
        {
            try
            {
                AutoUpdater.LaunchSwapAndRestartScript(exePath, progressForm.DownloadedTempPath);
                _allowExit = true;
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    $"啟動自動替換腳本失敗：{ex.Message}\n請手動前往 GitHub Releases 下載新版。",
                    "更新失敗",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        }
        else if (dialogResult == DialogResult.Abort)
        {
            MessageBox.Show(
                $"下載或驗證更新檔失敗：\n{progressForm.ErrorMessage}",
                "更新失敗",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    private void OpenFirewallRule()
    {
        string exePath = Environment.ProcessPath ?? string.Empty;
        string escapedExe = exePath.Replace("'", "''");
        string tempDir = Path.GetTempPath();
        string scriptPath = Path.Combine(tempDir, $"ipad-drawboard-fw-{Guid.NewGuid():N}.ps1");
        string logPath = Path.Combine(tempDir, $"ipad-drawboard-fw-{Guid.NewGuid():N}.log");
        string escapedLog = logPath.Replace("'", "''");

        string psScript =
            $"$ErrorActionPreference = 'Continue'\r\n" +
            $"$port = {_server.Port}\r\n" +
            $"$exePath = '{escapedExe}'\r\n" +
            $"$logPath = '{escapedLog}'\r\n" +
            $"$removed = 0\r\n" +
            $"try {{\r\n" +
            $"    $blocked = Get-NetFirewallApplicationFilter -ErrorAction SilentlyContinue | Where-Object {{\r\n" +
            $"        $_.Program -like '*iPadDrawboard*' -or ($exePath -and $_.Program -eq $exePath)\r\n" +
            $"    }} | Get-NetFirewallRule -ErrorAction SilentlyContinue | Where-Object {{ $_.Action -eq 'Block' }}\r\n" +
            $"    if ($blocked) {{\r\n" +
            $"        foreach ($rule in @($blocked)) {{\r\n" +
            $"            Remove-NetFirewallRule -Name $rule.Name -ErrorAction SilentlyContinue\r\n" +
            $"            $removed++\r\n" +
            $"        }}\r\n" +
            $"    }}\r\n" +
            $"    Get-NetFirewallRule -DisplayName 'iPad Drawboard Host*' -ErrorAction SilentlyContinue | Remove-NetFirewallRule -ErrorAction SilentlyContinue\r\n" +
            $"    New-NetFirewallRule -DisplayName \"iPad Drawboard Host (Port $port)\" -Direction Inbound -Protocol TCP -LocalPort $port -Profile Any -Action Allow -ErrorAction Stop | Out-Null\r\n" +
            $"    if ($exePath -and (Test-Path $exePath)) {{\r\n" +
            $"        New-NetFirewallRule -DisplayName 'iPad Drawboard Host (App)' -Direction Inbound -Protocol TCP -Program $exePath -Profile Any -Action Allow -ErrorAction Stop | Out-Null\r\n" +
            $"    }}\r\n" +
            $"    Set-Content -Path $logPath -Value \"OK|$removed\" -Encoding UTF8\r\n" +
            $"}} catch {{\r\n" +
            $"    Set-Content -Path $logPath -Value \"ERR|$($_.Exception.Message)\" -Encoding UTF8\r\n" +
            $"    exit 1\r\n" +
            $"}}\r\n";

        try
        {
            // UTF-8 with BOM ensures Windows PowerShell 5.1 handles non-ASCII (e.g. Chinese) folder paths properly
            File.WriteAllText(scriptPath, psScript, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{scriptPath}\"",
                Verb = "runas",
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden
            });
            proc?.WaitForExit(15000);

            string result = File.Exists(logPath) ? File.ReadAllText(logPath, Encoding.UTF8).Trim() : string.Empty;
            if (proc is { ExitCode: 0 } && result.StartsWith("OK|", StringComparison.Ordinal))
            {
                string removedCount = result.Substring(3);
                MessageBox.Show(
                    $"已成功放行 Windows 防火牆（移除 {removedCount} 條封鎖規則，並允許程式與 TCP Port {_server.Port} 私人/公用網路連線）！\n\n請立刻用 iPad 重新整理繪圖板網址。",
                    "防火牆設定完成",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
            else
            {
                string detail = result.StartsWith("ERR|", StringComparison.Ordinal)
                    ? result.Substring(4)
                    : $"ExitCode={proc?.ExitCode}";
                MessageBox.Show(
                    $"防火牆規則設定未完成（{detail}）。\n請確認已授予系統管理員權限。",
                    "防火牆設定提示",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // User canceled UAC prompt
        }
        catch (Exception ex)
        {
            MessageBox.Show($"無法設定防火牆：{ex.Message}", "錯誤", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            try { if (File.Exists(scriptPath)) File.Delete(scriptPath); } catch { }
            try { if (File.Exists(logPath)) File.Delete(logPath); } catch { }
        }
    }

    private void LoadNetworkAddresses()
    {
        var list = NetworkHelper.GetCandidateAddresses();
        _networkComboBox.Items.Clear();
        foreach (var item in list)
        {
            _networkComboBox.Items.Add(item);
        }

        if (_networkComboBox.Items.Count > 0)
        {
            _networkComboBox.SelectedIndex = 0;
        }
    }

    private void UpdateUrlAndQr()
    {
        if (_networkComboBox.SelectedItem is not NetworkAddressOption opt)
            return;

        string url = $"http://{opt.IpAddress}:{_server.Port}/";
        _urlTextBox.Text = url;

        try
        {
            using var qrGenerator = new QRCodeGenerator();
            using var qrData = qrGenerator.CreateQrCode(url, QRCodeGenerator.ECCLevel.M);
            using var pngQr = new PngByteQRCode(qrData);
            byte[] pngBytes = pngQr.GetGraphic(8);

            using var ms = new MemoryStream(pngBytes);
            using var tempImg = DrawingImage.FromStream(ms);
            var oldImg = _qrPictureBox.Image;
            _qrPictureBox.Image = new DrawingBitmap(tempImg);
            oldImg?.Dispose();
        }
        catch (Exception ex)
        {
            _errorLabel.Text = $"QR Code 產生失敗：{ex.Message}";
            _errorLabel.ForeColor = DrawingColor.FromArgb(255, 110, 110);
        }
    }

    private void LoadMonitors()
    {
        _monitorComboBox.Items.Clear();
        var screens = Screen.AllScreens;
        int primaryIndex = 0;

        for (int i = 0; i < screens.Length; i++)
        {
            var s = screens[i];
            string primaryTag = s.Primary ? " [主螢幕]" : "";
            string label = $"螢幕 {i + 1}{primaryTag} ({s.Bounds.Width}×{s.Bounds.Height})";
            _monitorComboBox.Items.Add(new MonitorOption($"screen-{i}", label, s.Bounds));
            if (s.Primary) primaryIndex = i;
        }

        if (screens.Length > 1)
        {
            var unionBounds = SystemInformation.VirtualScreen;
            _monitorComboBox.Items.Add(new MonitorOption(
                "all",
                $"所有螢幕合併 ({unionBounds.Width}×{unionBounds.Height})",
                unionBounds));
        }

        if (_monitorComboBox.Items.Count > 0)
        {
            _monitorComboBox.SelectedIndex = primaryIndex;
        }
    }

    private void ApplySelectedMonitor()
    {
        if (_monitorComboBox.SelectedItem is MonitorOption opt)
        {
            _config.SetTargetMonitor(opt);
        }
    }

    private void RefreshTelemetry()
    {
        var snap = _penInjector.GetSnapshot(_server.IsClientConnected, _server.ClientAddress);

        if (snap.IsConnected)
        {
            _connectionBadge.Text = $"● 已連線 ({snap.ClientAddress})";
            _connectionBadge.ForeColor = DrawingColor.FromArgb(95, 225, 145);
        }
        else
        {
            _connectionBadge.Text = "● 等待 iPad 連線";
            _connectionBadge.ForeColor = DrawingColor.FromArgb(245, 185, 70);
        }

        _penStateLabel.Text = $"狀態：{snap.PenStateText}";
        _rateLabel.Text = $"頻率：{snap.PacketsPerSecond:0} Hz";
        _coordsLabel.Text = $"座標：({snap.ScreenX}, {snap.ScreenY})    傾角：({snap.TiltX}°, {snap.TiltY}°)";

        int clampedPressure = (int)Math.Clamp(snap.Pressure, 0u, 1024u);
        _pressureBar.Value = clampedPressure;
        _pressureValueLabel.Text = clampedPressure.ToString();

        if (!string.IsNullOrEmpty(snap.LastError))
        {
            _errorLabel.Text = snap.LastError;
            _errorLabel.ForeColor = DrawingColor.FromArgb(255, 115, 115);
        }
        else if (_penInjector.IsDeviceReady)
        {
            _errorLabel.Text = "Windows Ink 虛擬筆運作正常";
            _errorLabel.ForeColor = DrawingColor.FromArgb(110, 215, 150);
        }

        var streamSnap = _streamService.GetTelemetry();
        if (streamSnap.IsStreaming && streamSnap.OutputWidth > 0)
        {
            _streamTelemetryLabel.Text =
                $"● {streamSnap.Engine} | {streamSnap.Fps:0} FPS | {streamSnap.BandwidthMbps:0.0} Mbps | {streamSnap.OutputWidth}×{streamSnap.OutputHeight}";
            _streamTelemetryLabel.ForeColor = DrawingColor.FromArgb(95, 225, 145);
        }
        else
        {
            _streamTelemetryLabel.Text = streamSnap.StatusText;
            _streamTelemetryLabel.ForeColor = DrawingColor.FromArgb(155, 168, 192);
        }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (WindowState == FormWindowState.Minimized)
        {
            Hide();
            _trayIcon.ShowBalloonTip(
                1500,
                "iPad Drawboard Host",
                "已最小化到系統匣，繪圖板仍在背景運作中。",
                ToolTipIcon.Info);
        }
    }

    private void RestoreFromTray()
    {
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_allowExit && e.CloseReason == CloseReason.UserClosing)
        {
            // Close directly when user clicks X so exiting is intuitive
            _allowExit = true;
        }

        _uiTimer.Stop();
        _uiTimer.Dispose();
        _trayIcon.Visible = false;
        _trayIcon.Dispose();
        _qrPictureBox.Image?.Dispose();
        base.OnFormClosing(e);
    }

    private sealed class TrackBoxPanel : Panel
    {
        private readonly TrackBar _trackBar;
        private readonly Label _valueLabel;

        public TrackBoxPanel(TabletConfig config)
        {
            BackColor = DrawingColor.Transparent;

            var title = new Label
            {
                Text = "壓感曲線 (Gamma)：",
                Location = new DrawingPoint(0, 0),
                AutoSize = true,
                ForeColor = DrawingColor.FromArgb(180, 188, 204)
            };
            Controls.Add(title);

            _valueLabel = new Label
            {
                Text = "1.00 (標準線性)",
                Location = new DrawingPoint(180, 0),
                Size = new DrawingSize(196, 20),
                TextAlign = ContentAlignment.MiddleRight,
                ForeColor = DrawingColor.FromArgb(120, 200, 255)
            };
            Controls.Add(_valueLabel);

            _trackBar = new TrackBar
            {
                Location = new DrawingPoint(0, 24),
                Size = new DrawingSize(376, 36),
                Minimum = 40,   // 0.40 (軟)
                Maximum = 220,  // 2.20 (硬)
                Value = 100,    // 1.00 (線性)
                TickFrequency = 20,
                BackColor = DrawingColor.FromArgb(32, 35, 44)
            };
            _trackBar.ValueChanged += (_, _) =>
            {
                double gamma = _trackBar.Value / 100.0;
                config.PressureGamma = gamma;
                string desc = gamma switch
                {
                    < 0.85 => "輕筆觸 / 較軟",
                    > 1.15 => "重筆觸 / 較硬",
                    _ => "標準線性"
                };
                _valueLabel.Text = $"{gamma:0.00} ({desc})";
            };
            Controls.Add(_trackBar);

            var leftHint = new Label
            {
                Text = "軟 (輕壓即重)",
                Location = new DrawingPoint(2, 60),
                AutoSize = true,
                Font = new DrawingFont("Segoe UI", 8f),
                ForeColor = DrawingColor.FromArgb(140, 148, 165)
            };
            var rightHint = new Label
            {
                Text = "硬 (需用力壓)",
                Location = new DrawingPoint(290, 60),
                Size = new DrawingSize(86, 16),
                TextAlign = ContentAlignment.MiddleRight,
                Font = new DrawingFont("Segoe UI", 8f),
                ForeColor = DrawingColor.FromArgb(140, 148, 165)
            };
            Controls.Add(leftHint);
            Controls.Add(rightHint);
        }
    }
}
