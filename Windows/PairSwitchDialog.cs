namespace Nexus.Desktop;

internal sealed class PairSwitchDialog : Form
{
    readonly ComboBox devices = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, AccessibleName = "Switch to pair" };
    readonly TextBox code = new() { MaxLength = 6, AccessibleName = "Six-digit pairing code", PlaceholderText = "Pairing code" };
    internal WifiSwitch SelectedSwitch => (WifiSwitch)devices.SelectedItem!;
    internal string PairingCode => code.Text;

    public PairSwitchDialog(IEnumerable<WifiSwitch> candidates, Font font)
    {
        Text = "Pair your Switch";
        Font = font;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;

        int em = Font.Height;
        var layout = new TableLayoutPanel {
            ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill, Padding = new Padding(em)
        };
        var help = new Label {
            AutoSize = true, MaximumSize = new Size(22 * em, 0),
            Text = "Match the Switch ID on both screens, then enter the six-digit code shown on your Switch."
        };
        devices.Items.AddRange(candidates.Cast<object>().ToArray());
        devices.SelectedIndex = 0;
        code.Width = 8 * em;
        var actions = new FlowLayoutPanel {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false,
            Anchor = AnchorStyles.Right, Margin = new Padding(0, em / 2, 0, 0)
        };
        var pair = new Button { Text = "Pair", AutoSize = true, Enabled = false, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        NexusTheme.ButtonStyle(pair, active: true);
        NexusTheme.ButtonStyle(cancel);
        if (NexusTheme.Enabled) {
            BackColor = NexusTheme.Surface;
            ForeColor = NexusTheme.Text;
            foreach (Control input in new Control[] { devices, code }) {
                input.BackColor = NexusTheme.Header;
                input.ForeColor = NexusTheme.Text;
                NexusTheme.NativeDark(input);
            }
            HandleCreated += (_, _) => NexusTheme.TitleBar(this);
        }
        actions.Controls.AddRange([pair, cancel]);
        layout.Controls.Add(help, 0, 0);
        layout.Controls.Add(devices, 0, 1);
        layout.Controls.Add(code, 0, 2);
        layout.Controls.Add(actions, 0, 3);
        Controls.Add(layout);
        AcceptButton = pair;
        CancelButton = cancel;
        code.TextChanged += (_, _) => pair.Enabled = code.Text.Length == 6 && code.Text.All(char.IsAsciiDigit);
        Shown += (_, _) => code.Focus();
    }
}
