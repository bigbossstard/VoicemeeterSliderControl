using System;
using System.Collections.Generic;
using System.IO.Ports;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace VoicemeeterSliderControl;

public sealed class ArduinoConnection : IDisposable
{
    public const int DefaultBaudRate = 115200;
    public const int DefaultSliderCount = 8;

    private readonly object _sync = new();
    private readonly object _reconcileSync = new();

    private SerialPort _serialPort;
    private SerialPortDeviceNotificationWindow _deviceMonitor;
    private System.Windows.Forms.Timer _healthTimer;
    private SynchronizationContext _uiContext;

    private readonly StringBuilder _receiveBuffer = new();

    private DateTime _lastDataReceivedUtc = DateTime.MinValue;
    private DateTime _openedAtUtc = DateTime.MinValue;

    private string _portName = string.Empty;
    private int _baudRate = DefaultBaudRate;
    private ArduinoDeviceIdentity _deviceIdentity = new();

    private bool _stopped;
    private bool _reportedConnected;
    private int _reconcileQueued;
    private string _lastOpenError = string.Empty;

    public event Action<List<float>> ValuesReceived;
    public event Action<bool> ConnectionStateChanged;
    public event Action<string, ArduinoDeviceIdentity> DeviceSelectionChanged;

    public bool IsConnected
    {
        get
        {
            lock (_sync)
                return IsConnectedLocked();
        }
    }

    public void Start(
        string portName,
        int baudRate,
        ArduinoDeviceIdentity deviceIdentity)
    {
        lock (_sync)
        {
            if (_healthTimer != null)
                return;

            _stopped = false;
            SynchronizationContext context = SynchronizationContext.Current;
            _uiContext = context is WindowsFormsSynchronizationContext
                ? context
                : new WindowsFormsSynchronizationContext();
            _portName = portName ?? string.Empty;
            _baudRate = baudRate > 0 ? baudRate : DefaultBaudRate;
            _deviceIdentity = deviceIdentity?.Clone() ?? new ArduinoDeviceIdentity();
        }

        _deviceMonitor = new SerialPortDeviceNotificationWindow();
        _deviceMonitor.DevicesChanged += OnDevicesChanged;
        _deviceMonitor.RegisterForComPortNotifications();

        _healthTimer = new System.Windows.Forms.Timer { Interval = 5000 };
        _healthTimer.Tick += (sender, args) => HealthCheck();
        _healthTimer.Start();

        QueueDeviceReconciliation();
    }

    public void UpdateDeviceSelection(
        string portName,
        int baudRate,
        ArduinoDeviceIdentity deviceIdentity)
    {
        lock (_reconcileSync)
        {
            ClosePort();

            lock (_sync)
            {
                _portName = portName ?? string.Empty;
                _baudRate = baudRate > 0 ? baudRate : DefaultBaudRate;
                _deviceIdentity = deviceIdentity?.Clone() ?? new ArduinoDeviceIdentity();
                _lastOpenError = string.Empty;
            }
        }

        QueueDeviceReconciliation();
    }

    private void HealthCheck()
    {
        if (_stopped)
            return;

        if (!IsConnected)
        {
            QueueDeviceReconciliation();
            return;
        }

        DateTime lastData;
        DateTime openedAt;

        lock (_sync)
        {
            lastData = _lastDataReceivedUtc;
            openedAt = _openedAtUtc;
        }

        DateTime now = DateTime.UtcNow;
        bool stale =
            (lastData != DateTime.MinValue &&
             (now - lastData).TotalSeconds > 5) ||
            (lastData == DateTime.MinValue &&
             openedAt != DateTime.MinValue &&
             (now - openedAt).TotalSeconds > 5);

        if (!stale)
            return;

        AppLog.Warning(
            $"Нет данных от Arduino через {_portName}; выполняется повторное обнаружение устройства.");

        ClosePort();
        QueueDeviceReconciliation();
    }

    private void OnDevicesChanged()
    {
        QueueDeviceReconciliation();
    }

    private void QueueDeviceReconciliation()
    {
        if (_stopped ||
            Interlocked.Exchange(ref _reconcileQueued, 1) != 0)
        {
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                ReconcileDevice();
            }
            catch (Exception ex)
            {
                AppLog.Error("Ошибка обнаружения и подключения Arduino.", ex);
            }
            finally
            {
                Interlocked.Exchange(ref _reconcileQueued, 0);
            }
        });
    }

    private void ReconcileDevice()
    {
        lock (_reconcileSync)
        {
            string preferredPort;
            int baudRate;
            ArduinoDeviceIdentity savedIdentity;

            lock (_sync)
            {
                if (_stopped)
                    return;

                preferredPort = _portName;
                baudRate = _baudRate;
                savedIdentity = _deviceIdentity.Clone();
            }

            IReadOnlyList<SerialPortDevice> devices =
                SerialPortDeviceCatalog.GetAvailableDevices();

            SerialPortDevice target = savedIdentity.HasIdentity
                ? SerialPortDeviceCatalog.FindMatchingDevice(
                    savedIdentity,
                    devices)
                : SerialPortDeviceCatalog.FindByPortName(
                    preferredPort,
                    devices);

            if (target == null)
            {
                ClosePort();
                return;
            }

            SerialPort activePort;

            lock (_sync)
                activePort = IsConnectedLocked() ? _serialPort : null;

            if (activePort != null &&
                string.Equals(
                    activePort.PortName,
                    target.PortName,
                    StringComparison.OrdinalIgnoreCase))
            {
                UpdateSavedSelection(target);
                return;
            }

            ClosePort();

            if (!_stopped)
                OpenPort(target, baudRate);
        }
    }

    private void OpenPort(
        SerialPortDevice device,
        int baudRate)
    {
        if (device == null ||
            !device.IsAvailable ||
            string.IsNullOrWhiteSpace(device.PortName))
        {
            return;
        }

        SerialPort port = null;

        try
        {
            port = new SerialPort(
                device.PortName,
                baudRate,
                Parity.None,
                8,
                StopBits.One)
            {
                NewLine = "\n",
                ReadTimeout = 500,
                ReadBufferSize = 8192,
                DtrEnable = true,
                RtsEnable = true
            };

            port.DataReceived += OnDataReceived;
            port.Open();
            port.DiscardInBuffer();

            lock (_sync)
            {
                if (_stopped)
                {
                    port.DataReceived -= OnDataReceived;
                    port.Dispose();
                    return;
                }

                if (IsConnectedLocked())
                {
                    port.DataReceived -= OnDataReceived;
                    port.Dispose();
                    return;
                }

                _serialPort = port;
                _receiveBuffer.Clear();
                _lastDataReceivedUtc = DateTime.MinValue;
                _openedAtUtc = DateTime.UtcNow;
                _lastOpenError = string.Empty;
            }

            UpdateSavedSelection(device);
            RaiseConnectionState(true);

            AppLog.Info($"Arduino подключена через {device.PortName} ({device.FriendlyName}).");
        }
        catch (Exception ex)
        {
            if (port != null)
            {
                try
                {
                    port.DataReceived -= OnDataReceived;
                    port.Dispose();
                }
                catch
                {
                }
            }

            string errorKey = $"{device.PortName}: {ex.GetType().FullName}: {ex.Message}";
            bool logError;

            lock (_sync)
            {
                logError = !string.Equals(
                    _lastOpenError,
                    errorKey,
                    StringComparison.Ordinal);

                _lastOpenError = errorKey;
            }

            if (logError)
                AppLog.Warning($"Не удалось открыть {device.PortName}: {ex.Message}");
        }
    }

    private void UpdateSavedSelection(SerialPortDevice device)
    {
        if (device == null)
            return;

        string selectedPort = device.PortName;
        ArduinoDeviceIdentity discoveredIdentity = device.ToIdentity();
        ArduinoDeviceIdentity updatedIdentity;
        bool changed;

        lock (_sync)
        {
            changed = !string.Equals(
                _portName,
                selectedPort,
                StringComparison.OrdinalIgnoreCase);

            _portName = selectedPort;

            if (discoveredIdentity.HasIdentity &&
                !_deviceIdentity.IsEquivalentTo(discoveredIdentity))
            {
                _deviceIdentity = discoveredIdentity;
                changed = true;
            }

            updatedIdentity = _deviceIdentity.Clone();
        }

        if (changed)
            RaiseDeviceSelectionChanged(selectedPort, updatedIdentity);
    }

    private void RaiseDeviceSelectionChanged(
        string portName,
        ArduinoDeviceIdentity identity)
    {
        void Notify()
        {
            try
            {
                DeviceSelectionChanged?.Invoke(portName, identity);
            }
            catch (Exception ex)
            {
                AppLog.Error("Ошибка обработчика изменения COM-порта Arduino.", ex);
            }
        }

        if (_uiContext != null)
        {
            try
            {
                _uiContext.Post(_ => Notify(), null);
            }
            catch (Exception ex)
            {
                AppLog.Warning($"Не удалось передать новое назначение Arduino в UI: {ex.Message}");
            }
        }
        else
        {
            Notify();
        }
    }

    private bool IsConnectedLocked() =>
        _serialPort != null && _serialPort.IsOpen;

    private void ClosePort()
    {
        SerialPort port;

        lock (_sync)
        {
            port = _serialPort;
            _serialPort = null;
            _receiveBuffer.Clear();
            _lastDataReceivedUtc = DateTime.MinValue;
            _openedAtUtc = DateTime.MinValue;
        }

        if (port == null)
            return;

        try
        {
            port.DataReceived -= OnDataReceived;

            if (port.IsOpen)
                port.Close();

            port.Dispose();
        }
        catch (Exception ex)
        {
            AppLog.Warning($"Ошибка закрытия COM-порта: {ex.Message}");
        }

        RaiseConnectionState(false);
    }

    private void OnDataReceived(
        object sender,
        SerialDataReceivedEventArgs args)
    {
        if (sender is not SerialPort port)
            return;

        string chunk;

        try
        {
            chunk = port.ReadExisting();
        }
        catch
        {
            return;
        }

        if (string.IsNullOrEmpty(chunk))
            return;

        string latestLine = null;

        lock (_sync)
        {
            if (_stopped ||
                !ReferenceEquals(port, _serialPort) ||
                !port.IsOpen)
            {
                return;
            }

            _lastDataReceivedUtc = DateTime.UtcNow;
            _receiveBuffer.Append(chunk);

            while (true)
            {
                string buffer = _receiveBuffer.ToString();
                int newlineIndex = buffer.IndexOf('\n');

                if (newlineIndex < 0)
                    break;

                string line = buffer.Substring(0, newlineIndex);
                _receiveBuffer.Remove(0, newlineIndex + 1);

                if (!string.IsNullOrWhiteSpace(line))
                    latestLine = line;
            }

            if (_receiveBuffer.Length > 8192)
                _receiveBuffer.Clear();
        }

        if (latestLine == null)
            return;

        List<float> values = ParseValuesFloat(latestLine);

        if (values.Count == 0)
            return;

        try
        {
            ValuesReceived?.Invoke(values);
        }
        catch (Exception ex)
        {
            AppLog.Error("Ошибка обработчика данных Arduino.", ex);
        }
    }

    public static List<float> ParseValuesFloat(string input)
    {
        var values = new List<float>();

        if (string.IsNullOrWhiteSpace(input))
            return values;

        foreach (string value in input.Split('|'))
        {
            string clean = value.Trim();

            if (int.TryParse(
                clean,
                System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture,
                out int parsed))
            {
                parsed = Math.Clamp(parsed, 0, 1023);
                values.Add(Map(parsed, 0, 1023, 0f, 100f));
            }
        }

        return values;
    }

    public static float Map(
        float value,
        float from1,
        float to1,
        float from2,
        float to2)
    {
        if (Math.Abs(to1 - from1) < float.Epsilon)
        {
            throw new ArgumentException(
                "Input range cannot be zero.",
                nameof(to1));
        }

        return (value - from1) /
               (to1 - from1) *
               (to2 - from2) +
               from2;
    }

    private void RaiseConnectionState(bool connected)
    {
        lock (_sync)
        {
            if (_reportedConnected == connected)
                return;

            _reportedConnected = connected;
        }

        void Notify()
        {
            try
            {
                ConnectionStateChanged?.Invoke(connected);
            }
            catch (Exception ex)
            {
                AppLog.Error("Ошибка обработчика состояния Arduino.", ex);
            }
        }

        if (_uiContext != null)
        {
            try
            {
                _uiContext.Post(_ => Notify(), null);
            }
            catch (Exception ex)
            {
                AppLog.Warning($"Не удалось передать событие состояния Arduino в UI: {ex.Message}");
            }
        }
        else
        {
            Notify();
        }
    }

    public void Stop()
    {
        lock (_reconcileSync)
        {
            lock (_sync)
            {
                if (_stopped)
                    return;

                _stopped = true;
            }

            try
            {
                if (_healthTimer != null)
                {
                    _healthTimer.Stop();
                    _healthTimer.Dispose();
                    _healthTimer = null;
                }
            }
            catch (Exception ex)
            {
                AppLog.Warning($"Ошибка остановки таймера Arduino: {ex.Message}");
            }

            try
            {
                if (_deviceMonitor != null)
                {
                    _deviceMonitor.DevicesChanged -= OnDevicesChanged;
                    _deviceMonitor.Dispose();
                    _deviceMonitor = null;
                }
            }
            catch (Exception ex)
            {
                AppLog.Warning($"Ошибка остановки мониторинга USB: {ex.Message}");
            }

            ClosePort();
        }
    }

    public void Dispose() => Stop();
}
