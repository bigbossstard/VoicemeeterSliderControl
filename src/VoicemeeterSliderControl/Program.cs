using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;

namespace VoicemeeterSliderControl;

internal static class Program
{
    private static VoicemeeterRemoteSession _vmSession;
    private static AppConfig _config;
    private static bool _enabled = true;
    private static NotifyIcon _trayIcon;

    private static readonly object ConfigLock = new();
    private static readonly object CleanupLock = new();

    private static ArduinoConnection _connection;
    private static VoicemeeterController _vmController;
    private static OsdOverlayForm _osd;
    private static bool _cleanedUp;

    public static volatile int LastKnownSliderCount;

    private static string ConfigPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "VoicemeeterSliderControl",
        "config.json");

    [STAThread]
    private static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetUnhandledExceptionMode(
            UnhandledExceptionMode.CatchException);

        AppDomain.CurrentDomain.UnhandledException += (sender, args) =>
        {
            Exception exception = args.ExceptionObject as Exception;
            AppLog.Error(
                "Необработанная ошибка приложения.",
                exception ?? new Exception(args.ExceptionObject?.ToString()));

            MessageBox.Show(
                exception?.ToString() ?? args.ExceptionObject?.ToString(),
                "Критическая ошибка",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        };

        Application.ThreadException += (sender, args) =>
        {
            AppLog.Error("Ошибка UI-потока.", args.Exception);
            MessageBox.Show(
                args.Exception.ToString(),
                "Ошибка",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        };

        _config = new AppConfig();
        LoadConfig();

        try
        {
            _vmSession = VoicemeeterRemoteSession.Connect(
                VmInterop.PotatoType);

            AppLog.Info(
                $"Подключено к VoiceMeeter, тип {_vmSession.VoicemeeterType}. " +
                $"Remote API: {_vmSession.DllPath}");
        }
        catch (Exception ex)
        {
            AppLog.Error("Не удалось подключиться к VoiceMeeter.", ex);

            MessageBox.Show(
                "Не удалось подключиться к VoiceMeeter." +
                Environment.NewLine + Environment.NewLine +
                ex.Message +
                Environment.NewLine + Environment.NewLine +
                $"Подробный журнал: {AppLog.LogFilePath}",
                "Ошибка подключения",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);

            return;
        }

        lock (ConfigLock)
            NormalizeConfig(_config);

        bool legacyPortMissing =
            !_config.ArduinoDeviceIdentity.HasIdentity &&
            !string.IsNullOrWhiteSpace(_config.PortName) &&
            SerialPortDeviceCatalog.FindByPortName(
                _config.PortName,
                SerialPortDeviceCatalog.GetAvailableDevices()) == null;

        if (_config.SliderSets.Count == 0 ||
            string.IsNullOrWhiteSpace(_config.PortName) ||
            legacyPortMissing)
        {
            using var form = new SettingsForm(
                _config,
                _vmSession,
                updatedConfig =>
                {
                    lock (ConfigLock)
                    {
                        _config = updatedConfig;
                        NormalizeConfig(_config);
                    }

                    SaveConfig();
                });

            form.ShowDialog();

            if (_config.SliderSets.Count == 0 ||
                string.IsNullOrWhiteSpace(_config.PortName))
            {
                Cleanup();
                return;
            }
        }

        _osd = new OsdOverlayForm();
        _vmController = new VoicemeeterController(_vmSession);

        _vmController.SliderValueApplied += (slider, mapping, db) =>
        {
            bool showOsd;

            lock (ConfigLock)
                showOsd = _config.ShowOsd;

            if (showOsd && _enabled)
            {
                _osd.ShowValue(
                    slider,
                    mapping.DisplayName,
                    mapping.VoicemeeterValue,
                    db);
            }
        };

        _vmController.UpdateConfiguration(_config);
        _vmController.SetEnabled(_enabled);

        var menu = new ContextMenuStrip();

        var toggleItem = new ToolStripMenuItem("Включено ✓");
        toggleItem.Click += (sender, args) =>
        {
            _enabled = !_enabled;
            toggleItem.Text = _enabled ? "Включено ✓" : "Выключено";
            _vmController.SetEnabled(_enabled);

            if (!_enabled)
                _osd.HideOverlay();
        };

        var osdItem = new ToolStripMenuItem();
        void RefreshOsdText()
        {
            bool showOsd;

            lock (ConfigLock)
                showOsd = _config.ShowOsd;

            osdItem.Text = showOsd
                ? "Подсказка на экране ✓"
                : "Подсказка на экране";
        }

        osdItem.Click += (sender, args) =>
        {
            lock (ConfigLock)
                _config.ShowOsd = !_config.ShowOsd;

            SaveConfig();
            RefreshOsdText();

            bool showOsd;

            lock (ConfigLock)
                showOsd = _config.ShowOsd;

            if (!showOsd)
                _osd.HideOverlay();
        };

        RefreshOsdText();

        var settingsItem = new ToolStripMenuItem("Настройки...");
        settingsItem.Click += (sender, args) => OpenSettings();

        var exitItem = new ToolStripMenuItem("Выход");
        exitItem.Click += (sender, args) =>
        {
            Cleanup();
            Application.Exit();
        };

        menu.Items.Add(toggleItem);
        menu.Items.Add(osdItem);
        menu.Items.Add(settingsItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(exitItem);

        _trayIcon = new NotifyIcon
        {
            Icon = LoadEmbeddedIcon("icon.ico"),
            Text = "Voicemeeter Slider Control",
            ContextMenuStrip = menu,
            Visible = true
        };

        _connection = new ArduinoConnection();
        _connection.ValuesReceived += OnValuesReceived;
        _connection.DeviceSelectionChanged += OnDeviceSelectionChanged;
        _connection.ConnectionStateChanged += connected =>
        {
            if (_trayIcon != null)
                _trayIcon.Icon = LoadEmbeddedIcon(
                    connected ? "icon_connected.ico" : "icon.ico");

            if (!connected)
            {
                LastKnownSliderCount = 0;
                _osd?.HideOverlay();
            }
        };

        _connection.Start(
            _config.PortName,
            _config.BaudRate,
            _config.ArduinoDeviceIdentity);

        Application.ApplicationExit += (sender, args) => Cleanup();
        Application.Run();
    }

    private static System.Drawing.Icon LoadEmbeddedIcon(string name)
    {
        var assembly = System.Reflection.Assembly.GetExecutingAssembly();

        using var stream = assembly.GetManifestResourceStream(
            $"VoicemeeterSliderControl.{name}");

        return stream == null
            ? System.Drawing.SystemIcons.Application
            : new System.Drawing.Icon(stream);
    }

    private static void OpenSettings()
    {
        AppConfig snapshot;

        lock (ConfigLock)
            snapshot = CloneConfig(_config);

        using var form = new SettingsForm(
            snapshot,
            _vmSession,
            updatedConfig =>
            {
                lock (ConfigLock)
                {
                    _config = updatedConfig;
                    NormalizeConfig(_config);
                }

                if (!SaveConfig())
                    return;

                _vmController.UpdateConfiguration(_config);
                _connection.UpdateDeviceSelection(
                    _config.PortName,
                    _config.BaudRate,
                    _config.ArduinoDeviceIdentity);
            });

        form.ShowDialog();
    }

    private static void OnDeviceSelectionChanged(
        string portName,
        ArduinoDeviceIdentity identity)
    {
        bool changed;

        lock (ConfigLock)
        {
            ArduinoDeviceIdentity updatedIdentity =
                identity?.Clone() ?? new ArduinoDeviceIdentity();

            changed =
                !string.Equals(
                    _config.PortName,
                    portName,
                    StringComparison.OrdinalIgnoreCase) ||
                !_config.ArduinoDeviceIdentity.IsEquivalentTo(updatedIdentity);

            _config.PortName = portName ?? string.Empty;
            _config.ArduinoDeviceIdentity = updatedIdentity;
        }

        if (changed)
            SaveConfig();
    }

    private static void OnValuesReceived(List<float> values)
    {
        LastKnownSliderCount = values.Count;
        _vmController?.SubmitValues(values);
    }

    private static void LoadConfig()
    {
        if (!File.Exists(ConfigPath))
            return;

        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                string json = File.ReadAllText(ConfigPath);
                AppConfig loaded = JsonSerializer.Deserialize<AppConfig>(json);

                if (loaded != null)
                {
                    NormalizeConfig(loaded);
                    _config = loaded;
                }

                return;
            }
            catch (Exception ex)
            {
                AppLog.Warning(
                    $"Не удалось прочитать конфигурацию (попытка {attempt + 1}/3): {ex.Message}");

                System.Threading.Thread.Sleep(250);
            }
        }

        AppLog.Warning("Используется конфигурация по умолчанию.");
        _config = new AppConfig();
    }

    private static bool SaveConfig()
    {
        try
        {
            string json;

            lock (ConfigLock)
            {
                NormalizeConfig(_config);
                json = JsonSerializer.Serialize(
                    _config,
                    new JsonSerializerOptions
                    {
                        WriteIndented = true
                    });
            }

            string directory = Path.GetDirectoryName(ConfigPath);
            Directory.CreateDirectory(directory);

            string temporaryPath = ConfigPath + ".tmp";

            File.WriteAllText(
                temporaryPath,
                json,
                new UTF8Encoding(false));

            File.Move(temporaryPath, ConfigPath, true);
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("Не удалось сохранить конфигурацию.", ex);

            MessageBox.Show(
                $"Не удалось сохранить настройки:{Environment.NewLine}{ex.Message}",
                "Ошибка сохранения",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);

            return false;
        }
    }

    private static void NormalizeConfig(AppConfig config)
    {
        if (config == null)
            return;

        if (config.BaudRate <= 0)
            config.BaudRate = ArduinoConnection.DefaultBaudRate;

        config.PortName ??= string.Empty;
        config.ArduinoDeviceIdentity ??= new ArduinoDeviceIdentity();
        config.ArduinoDeviceIdentity.HardwareIds ??= new List<string>();
        config.SliderSets ??= new List<SliderMapping>();

        config.SliderSets = config.SliderSets
            .Where(mapping =>
                mapping != null &&
                mapping.Slider >= 0 &&
                !string.IsNullOrWhiteSpace(mapping.VoicemeeterValue))
            .GroupBy(mapping => mapping.Slider)
            .Select(group => group.Last())
            .ToList();

        foreach (SliderMapping mapping in config.SliderSets)
        {
            mapping.VoicemeeterValue = mapping.VoicemeeterValue.Trim();
            mapping.DisplayName = mapping.DisplayName?.Trim() ?? string.Empty;
        }
    }

    private static AppConfig CloneConfig(AppConfig source)
    {
        if (source == null)
            return new AppConfig();

        var clone = new AppConfig
        {
            PortName = source.PortName,
            BaudRate = source.BaudRate,
            ShowOsd = source.ShowOsd,
            ArduinoDeviceIdentity = source.ArduinoDeviceIdentity?.Clone()
                ?? new ArduinoDeviceIdentity(),
            SliderSets = source.SliderSets?
                .Select(mapping => new SliderMapping
                {
                    Slider = mapping.Slider,
                    VoicemeeterValue = mapping.VoicemeeterValue,
                    DisplayName = mapping.DisplayName
                })
                .ToList() ?? new List<SliderMapping>()
        };

        NormalizeConfig(clone);
        return clone;
    }

    private static void Cleanup()
    {
        lock (CleanupLock)
        {
            if (_cleanedUp)
                return;

            _cleanedUp = true;
        }

        try { _connection?.Stop(); }
        catch (Exception ex) { AppLog.Error("Ошибка остановки Arduino-соединения.", ex); }

        try { _vmController?.Dispose(); }
        catch (Exception ex) { AppLog.Error("Ошибка остановки контроллера.", ex); }

        try { _osd?.Dispose(); }
        catch (Exception ex) { AppLog.Error("Ошибка закрытия OSD.", ex); }

        try { _vmSession?.Dispose(); }
        catch (Exception ex) { AppLog.Error("Ошибка закрытия Remote API.", ex); }

        try
        {
            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Ошибка закрытия значка в системном трее.", ex);
        }
    }
}
