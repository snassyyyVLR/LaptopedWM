using System.Drawing;
using System.Windows.Forms;
using LaptopedWM.UI;

namespace LaptopedWM;

/// <summary>Small dark text prompt used for editing checklist widgets.</summary>
internal sealed class TextPromptForm : Form
{
    private readonly TextBox _box;
    public string Value => _box.Text;

    public TextPromptForm(string title, string initial, bool multiline)
    {
        Text = title;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        ShowInTaskbar = false;
        MaximizeBox = false;
        MinimizeBox = false;
        BackColor = Color.FromArgb(22, 22, 25);
        ForeColor = ModernUI.Text;
        Font = new Font("Segoe UI", 9f);
        ClientSize = multiline ? new Size(420, 300) : new Size(420, 130);

        _box = new TextBox
        {
            Left = 16,
            Top = 16,
            Width = 388,
            Height = multiline ? 220 : 28,
            Multiline = multiline,
            ScrollBars = multiline ? ScrollBars.Vertical : ScrollBars.None,
            AcceptsReturn = multiline,
            BackColor = Color.FromArgb(34, 36, 42),
            ForeColor = ModernUI.Text,
            BorderStyle = BorderStyle.FixedSingle,
            Text = initial,
            Font = new Font("Segoe UI", 9.5f),
        };
        Controls.Add(_box);

        var ok = new Button
        {
            Text = "OK",
            Left = 236,
            Top = multiline ? 254 : 66,
            Width = 82,
            Height = 30,
            DialogResult = DialogResult.OK,
            BackColor = Color.FromArgb(58, 62, 74),
            ForeColor = ModernUI.Text,
            FlatStyle = FlatStyle.Flat,
        };
        var cancel = new Button
        {
            Text = "Cancel",
            Left = 324,
            Top = multiline ? 254 : 66,
            Width = 82,
            Height = 30,
            DialogResult = DialogResult.Cancel,
            BackColor = Color.FromArgb(40, 42, 48),
            ForeColor = ModernUI.Text,
            FlatStyle = FlatStyle.Flat,
        };
        Controls.Add(ok);
        Controls.Add(cancel);
        AcceptButton = ok;
        CancelButton = cancel;
    }
}
