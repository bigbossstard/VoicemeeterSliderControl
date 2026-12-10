using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

namespace VoicemeeterSliderControl;

public sealed class SettingsForm : Form
{
    private readonly ComboBox _portCombo;
    private readonly CheckBox _autoStartCheck;
    private readonly Button _applyButton;
    private readonly List<Label> _sliderLabels = new();
    private readonly List<ComboBox> _sliderCombos = new();

    private readonly List<VmInterop.ChannelInfo> _channels;
    private readonly Action<AppConfig> _onApply;
    private readonly VoicemeeterRemoteSession _vmSession;
    private AppConfig _current;

    private const int RowsTop = 100;
    private const int RowHeight = 30;

    public SettingsForm(
        AppConfig current,
        VoicemeeterRemoteSession vmSession,
        Action<AppConfig> onApply)
    {
        _vmSession = vmSession ??
            throw new ArgumentNullException(nameof(vmSession));
        _onApply = onApply ??
            throw new ArgumentNullException(nameof(onApply));
        _current = current ?? new AppConfig();

        Text = "Настройки Voicemeeter Slider Control";
        Width = 480;
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = false;
        MinimizeBox = false;

        _channels = VmInterop.DiscoverChannels(_vmSession);

        var portLabel = new Label
        {
            Text = "COM-порт Arduino:",
            Left = 10,
            Top = 10,
            Width = 150
        };

        _portCombo = new ComboBox
        {
            Left = 170,
            Top = 8,
            Width = 280,
            DropDownStyle = ComboBoxStyle.DropDownList
        };

        _portCombo.Items.AddRange(GetPorts());

        if (_portCombo.Items.Contains(_current.PortName))
            _portCombo.SelectedItem = _current.PortName;

        _portCombo.SelectedIndexChanged += (sender, args) =>
            RebuildSliderRows();

        Controls.Add(portLabel);
        Controls.Add(_portCombo);

        var typeLabel = new Label
        {
            Text = $"VoiceMeeter {VmInterop.GetVoicemeeterKindName(_vmSession)}, " +
                   $"каналов: {_channels.Count}",
            Left = 10,
            Top = 40,
            Width = 440
        };

        Controls.Add(typeLabel);

        _autoStartCheck = new CheckBox
        {
            Text = "Запускать при старте Windows",
            Left = 10,
            Top = 65,
            Width = 300,
            Checked = AutoStart.IsEnabled()
        };

        Controls.Add(_autoStartCheck);

        _applyButton = new Button
        {
            Text = "Применить",
            Left = 170,
            Width = 280,
            Height = 30
        };

        _applyButton.Click += ApplyButton_Click;
        Controls.Add(_applyButton);

        RebuildSliderRows();
    }

    private static string[] GetPorts()
    {
        try
        {
            return System.IO.Ports.SerialPort.GetPortNames();
        }
        catch (Exception ex)
        {
            AppLog.Error("Не удалось получить список COM-портов.", ex);
            return Array.Empty<string>();
        }
    }

    private int DetectSliderCount()
    {
        if (Program.LastKnownSliderCount > 0)
            return Program.LastKnownSliderCount;

        int configured = _current.SliderSets?
            .Where(mapping => mapping != null && mapping.Slider >= 0)
            .Select(mapping => mapping.Slider + 1)
            .DefaultIfEmpty(0)
            .Max() ?? 0;

        return Math.Max(ArduinoConnection.DefaultSliderCount, configured);
    }

    private void RebuildSliderRows()
    {
        foreach (Label label in _sliderLabels)
            Controls.Remove(label);

        foreach (ComboBox combo in _sliderCombos)
            Controls.Remove(combo);

        _sliderLabels.Clear();
        _sliderCombos.Clear();

        int count = DetectSliderCount();
        int y = RowsTop;

        for (int index = 0; index < count; index++)
        {
            var label = new Label
            {
                Text = $"Потенциометр {index + 1}:",
                Left = 10,
                Top = y,
                Width = 150
            };

            var combo = new ComboBox
            {
                Left = 170,
                Top = y - 2,
                Width = 280,
                DropDownStyle = ComboBoxStyle.DropDownList
            };

            combo.Items.Add("(не назначено)");

            foreach (VmInterop.ChannelInfo channel in _channels)
            {
                combo.Items.Add(
                    $"{channel.Kind} {channel.Index + 1} — {channel.Label}");
            }

            SliderMapping existing = _current.SliderSets?
                .FirstOrDefault(mapping =>
                    mapping != null &&
                    mapping.Slider == index);

            if (existing != null)
            {
                VmInterop.ChannelInfo match = _channels.FirstOrDefault(channel =>
                    string.Equals(
                        $"{channel.ParamPrefix}.Gain",
                        existing.VoicemeeterValue,
                        StringComparison.OrdinalIgnoreCase));

                if (match != null)
                {
                    combo.SelectedItem =
                        $"{match.Kind} {match.Index + 1} — {match.Label}";
                }
            }

            if (combo.SelectedIndex < 0)
                combo.SelectedIndex = 0;

            Controls.Add(label);
            Controls.Add(combo);

            _sliderLabels.Add(label);
            _sliderCombos.Add(combo);

            y += RowHeight;
        }

        _applyButton.Top = y + 10;
        Height = y + 90;
    }

    private void ApplyButton_Click(
        object sender,
        EventArgs args)
    {
        if (_portCombo.SelectedItem == null)
        {
            MessageBox.Show(
                "Выбери COM-порт.",
                "Настройки",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        if (!AutoStart.SetEnabled(_autoStartCheck.Checked))
        {
            MessageBox.Show(
                "Не удалось изменить автозапуск Windows.",
                "Настройки",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }

        var config = new AppConfig
        {
            PortName = _portCombo.SelectedItem.ToString(),
            BaudRate = ArduinoConnection.DefaultBaudRate,
            ShowOsd = _current.ShowOsd,
            SliderSets = new List<SliderMapping>()
        };

        for (int index = 0; index < _sliderCombos.Count; index++)
        {
            ComboBox combo = _sliderCombos[index];

            if (combo.SelectedIndex <= 0)
                continue;

            VmInterop.ChannelInfo channel =
                _channels[combo.SelectedIndex - 1];

            config.SliderSets.Add(new SliderMapping
            {
                Slider = index,
                VoicemeeterValue = $"{channel.ParamPrefix}.Gain",
                DisplayName = channel.Label
            });
        }

        _current = config;
        _onApply(config);
        Close();
    }
}
