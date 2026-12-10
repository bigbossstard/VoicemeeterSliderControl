using System;
using System.IO;
using System.Reflection;
using System.Text.Json;
using VoicemeeterSliderControl;

internal static class Program
{
    private static int Main()
    {
        TestValueMapping();
        TestSerialParser();
        TestConfigurationRoundTrip();
        TestLegacyConfigurationCompatibility();
        TestDeviceIdentityMatching();
        TestRemoteApiFileDiscovery();
        TestOsdAliases();
        Console.WriteLine("All smoke tests passed.");
        return 0;
    }

    private static void TestValueMapping()
    {
        AssertClose(ArduinoConnection.Map(0, 0, 1023, 0, 100), 0, 0.0001f, "Map lower bound");
        AssertClose(ArduinoConnection.Map(1023, 0, 1023, 0, 100), 100, 0.0001f, "Map upper bound");
    }

    private static void TestSerialParser()
    {
        var values = ArduinoConnection.ParseValuesFloat("0|1023|512|garbage");
        if (values.Count != 3)
            throw new Exception($"Parser returned {values.Count} values, expected 3.");
        AssertClose(values[0], 0, 0.0001f, "Parser lower bound");
        AssertClose(values[1], 100, 0.0001f, "Parser upper bound");
    }

    private static void TestConfigurationRoundTrip()
    {
        var config = new AppConfig
        {
            PortName = "COM7",
            ShowOsd = true,
            SliderSets =
            {
                new SliderMapping
                {
                    Slider = 0,
                    VoicemeeterValue = "Strip[0].Gain",
                    DisplayName = "Microphone"
                }
            }
        };

        string json = JsonSerializer.Serialize(config);
        AppConfig roundTrip = JsonSerializer.Deserialize<AppConfig>(json);

        if (roundTrip == null ||
            roundTrip.PortName != "COM7" ||
            !roundTrip.ShowOsd ||
            roundTrip.SliderSets.Count != 1 ||
            roundTrip.SliderSets[0].DisplayName != "Microphone")
            throw new Exception("Config JSON round-trip failed.");
    }


    private static void TestLegacyConfigurationCompatibility()
    {
        const string legacyJson =
            "{\"PortName\":\"COM3\",\"BaudRate\":115200,\"ShowOsd\":true,\"SliderSets\":[]}";

        AppConfig config = JsonSerializer.Deserialize<AppConfig>(legacyJson);

        if (config == null ||
            config.PortName != "COM3" ||
            config.ArduinoDeviceIdentity == null ||
            config.ArduinoDeviceIdentity.HasIdentity)
        {
            throw new Exception("Legacy configuration compatibility failed.");
        }
    }

    private static void TestDeviceIdentityMatching()
    {
        var savedIdentity = new ArduinoDeviceIdentity
        {
            DeviceInstanceId = @"USB\VID_2341&PID_0043\ARDUINO123",
            ContainerId = "11111111-2222-3333-4444-555555555555",
            HardwareIds = new() { @"USB\VID_2341&PID_0043" },
            LocationInformation = "Port_#0001.Hub_#0002"
        };

        var newPort = new SerialPortDevice(
            "COM7",
            "USB Serial Device",
            new ArduinoDeviceIdentity
            {
                DeviceInstanceId = @"USB\VID_2341&PID_0043\ARDUINO123",
                ContainerId = "11111111-2222-3333-4444-555555555555",
                HardwareIds = new() { @"USB\VID_2341&PID_0043" },
                LocationInformation = "Port_#0001.Hub_#0002"
            });

        var unrelatedPort = new SerialPortDevice(
            "COM3",
            "USB Serial Device",
            new ArduinoDeviceIdentity
            {
                DeviceInstanceId = @"USB\VID_2341&PID_0043\OTHERDEVICE",
                ContainerId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
                HardwareIds = new() { @"USB\VID_2341&PID_0043" },
                LocationInformation = "Port_#0002.Hub_#0002"
            });

        SerialPortDevice match = SerialPortDeviceCatalog.FindMatchingDevice(
            savedIdentity,
            new[] { unrelatedPort, newPort });

        AssertEqual("COM7", match?.PortName, "Device instance ID match");

        var containerIdentity = new ArduinoDeviceIdentity
        {
            DeviceInstanceId = @"USB\VID_2341&PID_0043\OLD_INSTANCE",
            ContainerId = savedIdentity.ContainerId
        };

        var containerCandidate = new SerialPortDevice(
            "COM8",
            "USB Serial Device",
            new ArduinoDeviceIdentity
            {
                DeviceInstanceId = @"USB\VID_2341&PID_0043\NEW_INSTANCE",
                ContainerId = savedIdentity.ContainerId
            });

        match = SerialPortDeviceCatalog.FindMatchingDevice(
            containerIdentity,
            new[] { containerCandidate });

        AssertEqual("COM8", match?.PortName, "Container ID fallback");

        var locationIdentity = new ArduinoDeviceIdentity
        {
            DeviceInstanceId = @"USB\VID_2341&PID_0043\OLD_INSTANCE",
            HardwareIds = new() { @"USB\VID_2341&PID_0043" },
            LocationInformation = "Port_#0001.Hub_#0002"
        };

        var locationCandidate = new SerialPortDevice(
            "COM9",
            "USB Serial Device",
            new ArduinoDeviceIdentity
            {
                DeviceInstanceId = @"USB\VID_2341&PID_0043\NEW_INSTANCE",
                HardwareIds = new() { @"USB\VID_2341&PID_0043" },
                LocationInformation = "Port_#0001.Hub_#0002"
            });

        match = SerialPortDeviceCatalog.FindMatchingDevice(
            locationIdentity,
            new[] { locationCandidate });

        AssertEqual("COM9", match?.PortName, "Hardware ID and location fallback");

        var ambiguousCandidate = new SerialPortDevice(
            "COM10",
            "USB Serial Device",
            new ArduinoDeviceIdentity
            {
                DeviceInstanceId = @"USB\VID_2341&PID_0043\ANOTHER_INSTANCE",
                HardwareIds = new() { @"USB\VID_2341&PID_0043" },
                LocationInformation = "Port_#0001.Hub_#0002"
            });

        match = SerialPortDeviceCatalog.FindMatchingDevice(
            locationIdentity,
            new[] { locationCandidate, ambiguousCandidate });

        if (match != null)
            throw new Exception("Ambiguous hardware/location match must be rejected.");

        var hardwareOnlyIdentity = new ArduinoDeviceIdentity
        {
            DeviceInstanceId = @"USB\VID_2341&PID_0043\OLD_INSTANCE",
            HardwareIds = new() { @"USB\VID_2341&PID_0043" }
        };

        match = SerialPortDeviceCatalog.FindMatchingDevice(
            hardwareOnlyIdentity,
            new[] { unrelatedPort });

        if (match != null)
            throw new Exception("Hardware ID alone must not select a device.");

        AssertEqual(
            "COM3",
            SerialPortDeviceCatalog.FindByPortName(
                "com3",
                new[] { unrelatedPort })?.PortName,
            "Legacy COM port resolution");
    }

    private static void TestRemoteApiFileDiscovery()
    {
        string temporaryDirectory = Path.Combine(
            Path.GetTempPath(),
            $"VoicemeeterSliderControlTests-{Guid.NewGuid():N}");

        Directory.CreateDirectory(temporaryDirectory);

        try
        {
            string expectedPath = Path.Combine(temporaryDirectory, "VoicemeeterRemote64.dll");
            File.WriteAllBytes(expectedPath, Array.Empty<byte>());

            string result = VoicemeeterInstallLocator.FindRemoteApiDllInDirectories(
                new[] { Path.Combine(temporaryDirectory, "missing"), temporaryDirectory },
                true);

            AssertEqual(Path.GetFullPath(expectedPath), result, "Remote API DLL discovery");
            AssertEqual(
                "VoicemeeterRemote.dll",
                VoicemeeterInstallLocator.GetRemoteApiFileName(false),
                "32-bit Remote API filename");
        }
        finally
        {
            Directory.Delete(temporaryDirectory, true);
        }
    }

    private static void TestOsdAliases()
    {
        MethodInfo getOsdName = typeof(OsdOverlayForm).GetMethod(
            "GetOsdName",
            BindingFlags.NonPublic | BindingFlags.Static);

        if (getOsdName == null)
            throw new Exception("OSD name resolver was not found.");

        AssertOsdName(getOsdName, "Любое имя", "Strip[4].Gain", "Voicemeeter Input");
        AssertOsdName(getOsdName, "Strip 6", "Strip[5].Gain", "Voicemeeter AUX 1");
        AssertOsdName(getOsdName, "Strip 7", "Strip[6].Gain", "Voicemeeter VAIO3");
        AssertOsdName(getOsdName, "Fallback", "strip[6].gain", "Voicemeeter VAIO3");
    }

    private static void AssertOsdName(MethodInfo method, string displayName, string parameter, string expected)
    {
        string actual = (string)method.Invoke(null, new object[] { 0, displayName, parameter });
        AssertEqual(expected, actual, $"OSD alias {parameter}");
    }

    private static void AssertClose(float actual, float expected, float tolerance, string name)
    {
        if (Math.Abs(actual - expected) > tolerance)
            throw new Exception($"{name}: actual={actual}, expected={expected}.");
    }

    private static void AssertEqual(string expected, string actual, string name)
    {
        if (!string.Equals(expected, actual, StringComparison.Ordinal))
            throw new Exception($"{name}: actual=\"{actual}\", expected=\"{expected}\".");
    }
}
