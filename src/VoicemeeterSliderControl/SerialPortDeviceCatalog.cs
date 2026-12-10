using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO.Ports;
using System.Linq;
using System.Management;

namespace VoicemeeterSliderControl;

internal sealed class SerialPortDevice
{
    public string PortName { get; }
    public string FriendlyName { get; }
    public bool IsAvailable { get; }
    public ArduinoDeviceIdentity Identity { get; }

    public SerialPortDevice(
        string portName,
        string friendlyName,
        ArduinoDeviceIdentity identity,
        bool isAvailable = true)
    {
        PortName = portName ?? string.Empty;
        FriendlyName = friendlyName ?? string.Empty;
        Identity = identity?.Clone() ?? new ArduinoDeviceIdentity();
        IsAvailable = isAvailable;
    }

    public ArduinoDeviceIdentity ToIdentity() => Identity.Clone();

    public static SerialPortDevice CreateUnavailable(
        string portName,
        ArduinoDeviceIdentity identity)
    {
        return new SerialPortDevice(
            portName,
            "сохранённое устройство не подключено",
            identity,
            false);
    }

    public override string ToString()
    {
        if (!IsAvailable)
        {
            return string.IsNullOrWhiteSpace(PortName)
                ? "Arduino — не подключена"
                : $"{PortName} — устройство не подключено";
        }

        string name = FriendlyName;

        if (string.IsNullOrWhiteSpace(name))
            name = "Последовательное устройство";

        string suffix = $"({PortName})";
        if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            name = name[..^suffix.Length].Trim();

        return $"{PortName} — {name}";
    }
}

internal static class SerialPortDeviceCatalog
{
    private const string DeviceRegistryRoot =
        @"SYSTEM\CurrentControlSet\Enum\";

    public static IReadOnlyList<SerialPortDevice> GetAvailableDevices()
    {
        var devices = new Dictionary<string, SerialPortDevice>(
            StringComparer.OrdinalIgnoreCase);

        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT DeviceID, Name, PNPDeviceID FROM Win32_SerialPort");

            using ManagementObjectCollection results = searcher.Get();

            foreach (ManagementObject item in results)
            {
                try
                {
                    string portName = ReadWmiString(item, "DeviceID");

                    if (string.IsNullOrWhiteSpace(portName))
                        continue;

                    string instanceId = ReadWmiString(item, "PNPDeviceID");
                    string friendlyName = ReadWmiString(item, "Name");
                    ArduinoDeviceIdentity identity =
                        ReadDeviceIdentity(instanceId);

                    devices[portName] = new SerialPortDevice(
                        portName,
                        friendlyName,
                        identity);
                }
                finally
                {
                    item.Dispose();
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Warning(
                $"Не удалось получить PnP-идентификаторы COM-устройств через WMI: {ex.Message}");
        }

        AddFallbackPorts(devices);

        return devices.Values
            .OrderBy(device => GetComPortNumber(device.PortName))
            .ThenBy(device => device.PortName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    internal static SerialPortDevice FindByPortName(
        string portName,
        IEnumerable<SerialPortDevice> devices)
    {
        if (string.IsNullOrWhiteSpace(portName) || devices == null)
            return null;

        return devices.SingleOrDefault(device =>
            string.Equals(
                device.PortName,
                portName,
                StringComparison.OrdinalIgnoreCase));
    }

    internal static SerialPortDevice FindMatchingDevice(
        ArduinoDeviceIdentity savedIdentity,
        IEnumerable<SerialPortDevice> availableDevices)
    {
        if (savedIdentity == null ||
            !savedIdentity.HasIdentity ||
            availableDevices == null)
        {
            return null;
        }

        SerialPortDevice[] devices = availableDevices
            .Where(device => device != null && device.IsAvailable)
            .ToArray();

        SerialPortDevice exactInstance = FindUnique(
            devices,
            device => !string.IsNullOrWhiteSpace(savedIdentity.DeviceInstanceId) &&
                      string.Equals(
                          device.Identity.DeviceInstanceId,
                          savedIdentity.DeviceInstanceId,
                          StringComparison.OrdinalIgnoreCase));

        if (exactInstance != null)
            return exactInstance;

        SerialPortDevice exactContainer = FindUnique(
            devices,
            device => !string.IsNullOrWhiteSpace(savedIdentity.ContainerId) &&
                      string.Equals(
                          device.Identity.ContainerId,
                          savedIdentity.ContainerId,
                          StringComparison.OrdinalIgnoreCase));

        if (exactContainer != null)
            return exactContainer;

        bool hasHardwareIds = savedIdentity.HardwareIds?.Any(
            id => !string.IsNullOrWhiteSpace(id)) == true;

        bool hasLocation = !string.IsNullOrWhiteSpace(savedIdentity.LocationInformation);
        bool hasParent = !string.IsNullOrWhiteSpace(savedIdentity.ParentIdPrefix);

        if (!hasHardwareIds || (!hasLocation && !hasParent))
            return null;

        return FindUnique(
            devices,
            device => HasMatchingHardwareId(
                          savedIdentity.HardwareIds,
                          device.Identity.HardwareIds) &&
                      HasMatchingLocation(savedIdentity, device.Identity));
    }

    private static SerialPortDevice FindUnique(
        IEnumerable<SerialPortDevice> devices,
        Func<SerialPortDevice, bool> predicate)
    {
        SerialPortDevice[] matches = devices.Where(predicate).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    private static bool HasMatchingHardwareId(
        IEnumerable<string> savedIds,
        IEnumerable<string> currentIds)
    {
        if (savedIds == null || currentIds == null)
            return false;

        var current = new HashSet<string>(
            currentIds.Where(id => !string.IsNullOrWhiteSpace(id)),
            StringComparer.OrdinalIgnoreCase);

        return savedIds.Any(id =>
            !string.IsNullOrWhiteSpace(id) && current.Contains(id));
    }

    private static bool HasMatchingLocation(
        ArduinoDeviceIdentity saved,
        ArduinoDeviceIdentity current)
    {
        bool locationMatches =
            !string.IsNullOrWhiteSpace(saved.LocationInformation) &&
            !string.IsNullOrWhiteSpace(current.LocationInformation) &&
            string.Equals(
                saved.LocationInformation,
                current.LocationInformation,
                StringComparison.OrdinalIgnoreCase);

        bool parentMatches =
            !string.IsNullOrWhiteSpace(saved.ParentIdPrefix) &&
            !string.IsNullOrWhiteSpace(current.ParentIdPrefix) &&
            string.Equals(
                saved.ParentIdPrefix,
                current.ParentIdPrefix,
                StringComparison.OrdinalIgnoreCase);

        return locationMatches || parentMatches;
    }

    private static ArduinoDeviceIdentity ReadDeviceIdentity(string instanceId)
    {
        var identity = new ArduinoDeviceIdentity
        {
            DeviceInstanceId = instanceId ?? string.Empty
        };

        if (string.IsNullOrWhiteSpace(instanceId))
            return identity;

        try
        {
            using RegistryKey key = Registry.LocalMachine.OpenSubKey(
                DeviceRegistryRoot + instanceId);

            if (key == null)
                return identity;

            identity.HardwareIds = ReadMultiString(key, "HardwareID");

            identity.ContainerId = NormalizeContainerId(
                ReadString(key, "ContainerID"));

            identity.LocationInformation =
                ReadString(key, "LocationInformation");

            identity.ParentIdPrefix =
                ReadString(key, "ParentIdPrefix");
        }
        catch (Exception ex)
        {
            AppLog.Warning(
                $"Не удалось прочитать PnP-свойства устройства '{instanceId}': {ex.Message}");
        }

        return identity;
    }

    private static string ReadWmiString(
        ManagementBaseObject item,
        string propertyName)
    {
        try
        {
            return item[propertyName]?.ToString()?.Trim() ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string ReadString(
        RegistryKey key,
        string valueName)
    {
        try
        {
            return key.GetValue(
                valueName,
                null,
                RegistryValueOptions.DoNotExpandEnvironmentNames) as string
                ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static List<string> ReadMultiString(
        RegistryKey key,
        string valueName)
    {
        try
        {
            object value = key.GetValue(
                valueName,
                null,
                RegistryValueOptions.DoNotExpandEnvironmentNames);

            if (value is string[] values)
            {
                return values
                    .Where(item => !string.IsNullOrWhiteSpace(item))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }

            if (value is string single && !string.IsNullOrWhiteSpace(single))
                return new List<string> { single };

            return new List<string>();
        }
        catch
        {
            return new List<string>();
        }
    }

    private static string NormalizeContainerId(string value)
    {
        if (Guid.TryParse(value, out Guid containerId) &&
            containerId != Guid.Empty)
        {
            return containerId.ToString("D");
        }

        return value?.Trim() ?? string.Empty;
    }

    private static void AddFallbackPorts(
        IDictionary<string, SerialPortDevice> devices)
    {
        try
        {
            foreach (string portName in SerialPort.GetPortNames())
            {
                if (devices.ContainsKey(portName))
                    continue;

                devices[portName] = new SerialPortDevice(
                    portName,
                    "Последовательное устройство",
                    new ArduinoDeviceIdentity());
            }
        }
        catch (Exception ex)
        {
            AppLog.Warning(
                $"Не удалось получить список COM-портов: {ex.Message}");
        }
    }

    private static int GetComPortNumber(string portName)
    {
        if (string.IsNullOrWhiteSpace(portName) ||
            !portName.StartsWith("COM", StringComparison.OrdinalIgnoreCase))
        {
            return int.MaxValue;
        }

        return int.TryParse(portName.AsSpan(3), out int number)
            ? number
            : int.MaxValue;
    }
}
