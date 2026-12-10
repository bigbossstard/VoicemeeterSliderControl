using System;
using System.Collections.Generic;
using System.IO.Ports;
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

    private readonly SerialPortDeviceNotificationWindow _deviceMonitor;
    private readonly System.Windows.Forms.Timer _deviceChangeTimer;
    private readonly System.Windows.Forms.Timer _portPollingTimer;

    private AppConfig _current;
    private ArduinoDeviceIdentity _pendingDeviceIdentity;
    private string _pendingPortName = string.Empty;
    private string _lastPortSignature = string.Empty;
    private bool _refreshingPorts;
    private bool _deviceMonitoringDisposed;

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

        _current.ArduinoDeviceIdentity ??= new ArduinoDeviceIdentity();
        _pendingPortName = _current.PortName ?? string.Empty;
        _pendingDeviceIdentity = _current.ArduinoDeviceIdentity.Clone();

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
        _portCombo.SelectedIndexChanged += PortCombo_SelectedIndexChanged;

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

        _deviceMonitor = new SerialPortDeviceNotificationWindow();
        _deviceMonitor.DevicesChanged += ScheduleDeviceRefresh;
        _deviceMonitor.RegisterForComPortNotifications();

        _deviceChangeTimer = new System.Windows.Forms.Timer
        {
            Interval = 300
        };
        _deviceChangeTimer.Tick += (sender, args) =>
        {
            _deviceChangeTimer.Stop();
            RefreshPortList();
        };

        _portPollingTimer = new System.Windows.Forms.Timer
        {
            Interval = 2000
        };
        _portPollingTimer.Tick += (sender, args) => CheckPortList();
        _portPollingTimer.Start();

        RefreshPortList();

        FormClosed += (sender, args) => DisposeDeviceMonitoring();

        RebuildSliderRows();
    }

    private void PortCombo_SelectedIndexChanged(
        object sender,
        EventArgs args)
    {
        if (_refreshingPorts ||
            _portCombo.SelectedItem is not SerialPortDevice selected)
        {
            return;
        }

        _pendingPortName = selected.PortName;

        if (selected.IsAvailable)
            _pendingDeviceIdentity = selected.ToIdentity();
    }

    private void CheckPortList()
    {
        string signature = GetPortSignature();

        if (!string.Equals(
                signature,
                _lastPortSignature,
                StringComparison.OrdinalIgnoreCase))
        {
            ScheduleDeviceRefresh();
        }
    }

    private static string GetPortSignature()
    {
        try
        {
            return string.Join(
                "|",
                SerialPort.GetPortNames()
                    .OrderBy(name => name, StringComparer.OrdinalIgnoreCase));
        }
        catch (Exception ex)
        {
            AppLog.Warning($"Не удалось проверить список COM-портов: {ex.Message}");
            return string.Empty;
        }
    }

    private void ScheduleDeviceRefresh()
    {
        if (IsDisposed || _deviceMonitoringDisposed)
            return;

        if (InvokeRequired)
        {
            try
            {
                BeginInvoke(new Action(ScheduleDeviceRefresh));
            }
            catch (InvalidOperationException)
            {
            }

            return;
        }

        _deviceChangeTimer.Stop();
        _deviceChangeTimer.Start();
    }

    private void RefreshPortList()
    {
        if (IsDisposed || _deviceMonitoringDisposed)
            return;

        CapturePendingSelection();

        IReadOnlyList<SerialPortDevice> devices =
            SerialPortDeviceCatalog.GetAvailableDevices();

        _lastPortSignature = GetPortSignature();

        SerialPortDevice matchedDevice = _pendingDeviceIdentity.HasIdentity
            ? SerialPortDeviceCatalog.FindMatchingDevice(
                _pendingDeviceIdentity,
                devices)
            : SerialPortDeviceCatalog.FindByPortName(
                _pendingPortName,
                devices);

        _refreshingPorts = true;
        _portCombo.BeginUpdate();

        try
        {
            _portCombo.Items.Clear();

            foreach (SerialPortDevice device in devices)
                _portCombo.Items.Add(device);

            if (matchedDevice != null)
            {
                _portCombo.SelectedItem = matchedDevice;
                _pendingPortName = matchedDevice.PortName;
                _pendingDeviceIdentity = matchedDevice.ToIdentity();
            }
            else if (!string.IsNullOrWhiteSpace(_pendingPortName) ||
                     _pendingDeviceIdentity.HasIdentity)
            {
                var unavailable = SerialPortDevice.CreateUnavailable(
                    _pendingPortName,
                    _pendingDeviceIdentity);

                _portCombo.Items.Add(unavailable);
                _portCombo.SelectedItem = unavailable;
            }
        }
        finally
        {
            _portCombo.EndUpdate();
            _refreshingPorts = false;
        }
    }

    private void CapturePendingSelection()
    {
        if (_portCombo.SelectedItem is not SerialPortDevice selected)
            return;

        _pendingPortName = selected.PortName;

        if (selected.IsAvailable)
            _pendingDeviceIdentity = selected.ToIdentity();
    }

    private void DisposeDeviceMonitoring()
    {
        if (_deviceMonitoringDisposed)
            return;

        _deviceMonitoringDisposed = true;

        try
        {
            _deviceChangeTimer.Stop();
            _deviceChangeTimer.Dispose();
        }
        catch
        {
        }

        try
        {
            _portPollingTimer.Stop();
            _portPollingTimer.Dispose();
        }
        catch
        {
        }

        try
        {
            _deviceMonitor.DevicesChanged -= ScheduleDeviceRefresh;
            _deviceMonitor.Dispose();
        }
        catch
        {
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
        CapturePendingSelection();

        if (string.IsNullOrWhiteSpace(_pendingPortName) &&
            !_pendingDeviceIdentity.HasIdentity)
        {
            MessageBox.Show(
                "Подключи Arduino и выбери её COM-порт.",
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
            PortName = _pendingPortName,
            BaudRate = ArduinoConnection.DefaultBaudRate,
            ShowOsd = _current.ShowOsd,
            ArduinoDeviceIdentity = _pendingDeviceIdentity.Clone(),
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
