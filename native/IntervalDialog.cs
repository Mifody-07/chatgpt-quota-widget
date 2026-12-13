using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

internal sealed class IntervalDialog : Form
{
    public int Seconds { get; private set; }

    public IntervalDialog(int current)
    {
        Text = "Интервал опроса";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = ShowIcon = MaximizeBox = MinimizeBox = false;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);

        var rows = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Dock = DockStyle.Fill };
        rows.Controls.Add(new Label { AutoSize = true, Text = "Как часто проверять остаток лимита?" });
        var field = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        var input = new TextBox { Width = 100, Text = current.ToString(), AccessibleName = "Интервал в секундах" };
        field.Controls.Add(input);
        field.Controls.Add(new Label { AutoSize = true, Text = "секунд", Anchor = AnchorStyles.Left });
        rows.Controls.Add(field);
        var hint = new Label { AutoSize = true, Text = $"Введи целое число от {Settings.Min} до {Settings.Max}." };
        rows.Controls.Add(hint);
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Padding = new Padding(0, 8, 0, 0) };
        var reset = new Button { Text = "По умолчанию", AutoSize = true };
        var cancel = new Button { Text = "Отмена", AutoSize = true, DialogResult = DialogResult.Cancel };
        var save = new Button { Text = "Сохранить", AutoSize = true };
        buttons.Controls.AddRange([reset, cancel, save]);
        rows.Controls.Add(buttons);
        Controls.Add(rows);
        AcceptButton = save;
        CancelButton = cancel;
        Shown += (_, _) => { Activate(); input.Focus(); input.SelectAll(); };
        reset.Click += (_, _) =>
        {
            input.Text = Settings.Default.ToString();
            input.Focus();
            input.SelectAll();
        };
        input.TextChanged += (_, _) => hint.ForeColor = SystemColors.ControlText;
        save.Click += (_, _) =>
        {
            if (int.TryParse(input.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value)
                && value is >= Settings.Min and <= Settings.Max)
            {
                Seconds = value;
                DialogResult = DialogResult.OK;
                return;
            }
            hint.ForeColor = Color.Firebrick;
            input.Focus();
            input.SelectAll();
        };
    }
}
