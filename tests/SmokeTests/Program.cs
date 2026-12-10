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
