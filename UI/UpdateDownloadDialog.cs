using System.Drawing;
using System.Windows.Forms;
using LaptopedWM.UI;

namespace LaptopedWM;

/// <summary>
/// Small modal-looking progress window for downloading an update. It is shown modeless so the
/// async download can keep the UI responsive; closing it requests cancellation.
/// </summary>
internal sealed class UpdateDownloadDialog : Form
{
    private readonly ProgressBar _bar;
    private readonly Label _status;
    private readonly Label _cancel;
    private bool _allowClose;

    public event Action? CancelRequested;

    public UpdateDownloadDialog(string tag)
    {
        Text = "LaptopedWM Update";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        ShowInTaskbar = true;
        ControlBox = false;
        MaximizeBox = false;
        MinimizeBox = false;
        BackColor = Color.FromArgb(22, 22, 25);
        ForeColor = ModernUI.Text;
        Font = new Font("Segoe UI", 9f);
        ClientSize = new Size(420, 130);

        var title = new Label
        {
            Text = $"Downloading LaptopedWM {tag}",
            Left = 20,
            Top = 18,
            Width = 380,
            Height = 24,
            Font = new Font("Segoe UI Semibold", 10.5f),
            ForeColor = ModernUI.Text,
        };
        Controls.Add(title);

        _status = new Label
        {
            Text = "Starting download…",
            Left = 20,
            Top = 44,
            Width = 380,
            Height = 20,
            ForeColor = ModernUI.SubText,
        };
        Controls.Add(_status);

        _bar = new ProgressBar
        {
            Left = 20,
            Top = 70,
            Width = 380,
            Height = 10,
            Minimum = 0,
            Maximum = 1000,
            Style = ProgressBarStyle.Continuous,
        };
        Controls.Add(_bar);

        _cancel = new Label
        {
            Text = "Cancel",
            Left = 330,
            Top = 96,
            Width = 70,
            Height = 24,
            TextAlign = ContentAlignment.MiddleCenter,
            ForeColor = ModernUI.SubText,
            BackColor = Color.FromArgb(36, 255, 255, 255),
            Cursor = Cursors.Hand,
        };
        _cancel.MouseEnter += (_, _) => _cancel.ForeColor = ModernUI.Text;
        _cancel.MouseLeave += (_, _) => _cancel.ForeColor = ModernUI.SubText;
        _cancel.Click += (_, _) =>
        {
            _status.Text = "Cancelling…";
            _cancel.Enabled = false;
            CancelRequested?.Invoke();
        };
        Controls.Add(_cancel);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_allowClose && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            _status.Text = "Cancelling…";
            _cancel.Enabled = false;
            CancelRequested?.Invoke();
            return;
        }
        base.OnFormClosing(e);
    }

    public void SetProgress(double fraction)
    {
        if (IsDisposed) return;
        fraction = Math.Clamp(fraction, 0, 1);
        _bar.Value = (int)Math.Round(fraction * _bar.Maximum);
        _status.Text = fraction >= 1 ? "Verifying checksum…" : $"Downloading… {fraction * 100:0}%";
    }

    public void Finish()
    {
        _allowClose = true;
        if (!IsDisposed) Close();
    }
}
