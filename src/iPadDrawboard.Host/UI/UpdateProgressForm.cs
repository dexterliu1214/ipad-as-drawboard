using iPadDrawboard.Host.Update;
using DrawingColor = System.Drawing.Color;
using DrawingFont = System.Drawing.Font;
using DrawingFontStyle = System.Drawing.FontStyle;
using DrawingPoint = System.Drawing.Point;
using DrawingSize = System.Drawing.Size;

namespace iPadDrawboard.Host.UI;

public sealed class UpdateProgressForm : Form
{
    private readonly ReleaseUpdateInfo _release;
    private readonly string _targetExePath;
    private readonly CancellationTokenSource _cts = new();

    private readonly Label _statusLabel;
    private readonly Label _detailLabel;
    private readonly ProgressBar _progressBar;
    private readonly Button _cancelButton;

    public string? DownloadedTempPath { get; private set; }
    public string? ErrorMessage { get; private set; }

    public UpdateProgressForm(ReleaseUpdateInfo release, string targetExePath)
    {
        _release = release;
        _targetExePath = targetExePath;

        Text = $"正在更新至 {release.TagName}";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ControlBox = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new DrawingSize(430, 154);
        BackColor = DrawingColor.FromArgb(24, 26, 32);
        ForeColor = DrawingColor.FromArgb(238, 240, 245);
        Font = new DrawingFont("Segoe UI", 9.5f);

        _statusLabel = new Label
        {
            Text = $"準備下載 {release.AssetName}...",
            Font = new DrawingFont("Segoe UI", 10f, DrawingFontStyle.Bold),
            ForeColor = DrawingColor.White,
            Location = new DrawingPoint(18, 16),
            Size = new DrawingSize(394, 22)
        };
        Controls.Add(_statusLabel);

        _detailLabel = new Label
        {
            Text = "0.0 MB / 0.0 MB",
            ForeColor = DrawingColor.FromArgb(165, 175, 194),
            Location = new DrawingPoint(18, 42),
            Size = new DrawingSize(394, 20)
        };
        Controls.Add(_detailLabel);

        _progressBar = new ProgressBar
        {
            Location = new DrawingPoint(18, 70),
            Size = new DrawingSize(394, 22),
            Minimum = 0,
            Maximum = 100,
            Style = ProgressBarStyle.Continuous
        };
        Controls.Add(_progressBar);

        _cancelButton = new Button
        {
            Text = "取消下載",
            Location = new DrawingPoint(312, 108),
            Size = new DrawingSize(100, 30),
            FlatStyle = FlatStyle.Flat,
            BackColor = DrawingColor.FromArgb(52, 58, 74),
            ForeColor = DrawingColor.White,
            Cursor = Cursors.Hand
        };
        _cancelButton.FlatAppearance.BorderColor = DrawingColor.FromArgb(72, 80, 100);
        _cancelButton.Click += (_, _) =>
        {
            _cancelButton.Enabled = false;
            _statusLabel.Text = "正在取消...";
            _cts.Cancel();
        };
        Controls.Add(_cancelButton);

        Shown += async (_, _) => await StartDownloadAsync();
    }

    private async Task StartDownloadAsync()
    {
        var progress = new Progress<(long DownloadedBytes, long TotalBytes, string Stage)>(p =>
        {
            if (IsDisposed) return;

            _statusLabel.Text = p.Stage;
            double dlMb = p.DownloadedBytes / (1024.0 * 1024.0);
            if (p.TotalBytes > 0)
            {
                double totalMb = p.TotalBytes / (1024.0 * 1024.0);
                int pct = (int)Math.Clamp(Math.Round(p.DownloadedBytes * 100.0 / p.TotalBytes), 0, 100);
                _progressBar.Style = ProgressBarStyle.Continuous;
                _progressBar.Value = pct;
                _detailLabel.Text = $"{dlMb:0.1} MB / {totalMb:0.1} MB ({pct}%)";
            }
            else
            {
                _progressBar.Style = ProgressBarStyle.Marquee;
                _detailLabel.Text = $"{dlMb:0.1} MB";
            }
        });

        try
        {
            DownloadedTempPath = await AutoUpdater.DownloadUpdateAsync(_release, _targetExePath, progress, _cts.Token);
            DialogResult = DialogResult.OK;
        }
        catch (OperationCanceledException)
        {
            ErrorMessage = "已取消下載。";
            DialogResult = DialogResult.Cancel;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            DialogResult = DialogResult.Abort;
        }
        finally
        {
            Close();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _cts.Dispose();
        }
        base.Dispose(disposing);
    }
}
