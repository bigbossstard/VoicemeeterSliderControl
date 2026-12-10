using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace VoicemeeterSliderControl;

internal static class VoicemeeterInstallLocator
{
    private const string UninstallRegistryPath =
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    private const string AppPathsRegistryPath =
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths";

    public static string FindRemoteApiDll()
    {
        var directories = new List<string>();

        AddRunningProcessDirectories(directories);
        AddApplicationPathDirectories(directories);
        AddUninstallEntryDirectories(directories);
        AddStandardInstallDirectories(directories);
        AddDirectory(directories, AppContext.BaseDirectory);
        AddEnvironmentPathDirectories(directories);

        string dllName = GetRemoteApiFileName(Environment.Is64BitProcess);
        string resolvedPath = FindRemoteApiDllInDirectories(
            directories,
            Environment.Is64BitProcess);

        if (!string.IsNullOrEmpty(resolvedPath))
            return resolvedPath;

        string searched = string.Join(
            Environment.NewLine,
            directories
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(path => Path.Combine(path, dllName)));

        throw new FileNotFoundException(
            $"Не найдена библиотека VoiceMeeter Remote API: {dllName}.{Environment.NewLine}" +
            "Проверьте установку VoiceMeeter. Поиск выполнялся по пути запущенного процесса, " +
            "регистрации Windows, стандартным каталогам установки и PATH." +
            (string.IsNullOrWhiteSpace(searched)
                ? string.Empty
                : $"{Environment.NewLine}{Environment.NewLine}Проверенные пути:{Environment.NewLine}{searched}"));
    }

    internal static string FindRemoteApiDllInDirectories(
        IEnumerable<string> candidateDirectories,
        bool is64Bit)
    {
        string dllName = GetRemoteApiFileName(is64Bit);

        foreach (string directory in candidateDirectories)
        {
            if (string.IsNullOrWhiteSpace(directory))
                continue;

            try
            {
                string fullDirectory = Path.GetFullPath(directory);
                string candidate = Path.Combine(fullDirectory, dllName);

                if (File.Exists(candidate))
                    return candidate;
            }
            catch
            {
                // Invalid or inaccessible candidate; continue with the remaining locations.
            }
        }

        return string.Empty;
    }

    internal static string GetRemoteApiFileName(bool is64Bit) =>
        is64Bit ? "VoicemeeterRemote64.dll" : "VoicemeeterRemote.dll";

    private static void AddRunningProcessDirectories(List<string> directories)
    {
        foreach (Process process in Process.GetProcesses())
        {
            try
            {
                if (!process.ProcessName.StartsWith(
                        "voicemeeter",
                        StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string processPath = process.MainModule?.FileName;

                if (!string.IsNullOrWhiteSpace(processPath))
                    AddDirectory(directories, Path.GetDirectoryName(processPath));
            }
            catch
            {
                // Process information may be unavailable for protected or exiting processes.
            }
            finally
            {
                process.Dispose();
            }
        }
    }

    private static void AddApplicationPathDirectories(List<string> directories)
    {
        foreach (RegistryHive hive in new[]
                 {
                     RegistryHive.LocalMachine,
                     RegistryHive.CurrentUser
                 })
        {
            foreach (RegistryView view in new[]
                     {
                         RegistryView.Registry64,
                         RegistryView.Registry32
                     })
            {
                try
                {
                    using RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, view);
                    using RegistryKey appPaths = baseKey.OpenSubKey(AppPathsRegistryPath);

                    if (appPaths == null)
                        continue;

                    foreach (string subKeyName in appPaths.GetSubKeyNames())
                    {
                        if (!subKeyName.StartsWith(
                                "voicemeeter",
                                StringComparison.OrdinalIgnoreCase) ||
                            !subKeyName.EndsWith(
                                ".exe",
                                StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        using RegistryKey appPath = appPaths.OpenSubKey(subKeyName);

                        if (appPath == null)
                            continue;

                        AddPathReference(
                            directories,
                            ReadRegistryString(appPath, string.Empty));

                        AddPathList(
                            directories,
                            ReadRegistryString(appPath, "Path"));
                    }
                }
                catch
                {
                    // Registry views can be unavailable on some Windows configurations.
                }
            }
        }
    }

    private static void AddUninstallEntryDirectories(List<string> directories)
    {
        foreach (RegistryHive hive in new[]
                 {
                     RegistryHive.LocalMachine,
                     RegistryHive.CurrentUser
                 })
        {
            foreach (RegistryView view in new[]
                     {
                         RegistryView.Registry64,
                         RegistryView.Registry32
                     })
            {
                try
                {
                    using RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, view);
                    using RegistryKey uninstall = baseKey.OpenSubKey(UninstallRegistryPath);

                    if (uninstall == null)
                        continue;

                    foreach (string subKeyName in uninstall.GetSubKeyNames())
                    {
                        using RegistryKey entry = uninstall.OpenSubKey(subKeyName);

                        if (entry == null)
                            continue;

                        string displayName = ReadRegistryString(entry, "DisplayName");

                        if (displayName.IndexOf(
                                "Voicemeeter",
                                StringComparison.OrdinalIgnoreCase) < 0)
                        {
                            continue;
                        }

                        AddPathReference(
                            directories,
                            ReadRegistryString(entry, "InstallLocation"));

                        AddPathReference(
                            directories,
                            ReadRegistryString(entry, "DisplayIcon"));

                        AddPathReference(
                            directories,
                            ReadRegistryString(entry, "UninstallString"));
                    }
                }
                catch
                {
                    // Registry views can be unavailable on some Windows configurations.
                }
            }
        }
    }

    private static void AddStandardInstallDirectories(List<string> directories)
    {
        foreach (Environment.SpecialFolder folder in new[]
                 {
                     Environment.SpecialFolder.ProgramFiles,
                     Environment.SpecialFolder.ProgramFilesX86
                 })
        {
            string root = Environment.GetFolderPath(folder);

            if (string.IsNullOrWhiteSpace(root))
                continue;

            AddDirectory(directories, Path.Combine(root, "VB", "Voicemeeter"));
            AddDirectory(directories, Path.Combine(root, "VB-Audio", "Voicemeeter"));
        }
    }

    private static void AddEnvironmentPathDirectories(List<string> directories)
    {
        string path = Environment.GetEnvironmentVariable("PATH");

        if (string.IsNullOrWhiteSpace(path))
            return;

        foreach (string directory in path.Split(
                     Path.PathSeparator,
                     StringSplitOptions.RemoveEmptyEntries |
                     StringSplitOptions.TrimEntries))
        {
            AddDirectory(directories, directory);
        }
    }

    private static void AddPathList(
        List<string> directories,
        string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return;

        foreach (string directory in value.Split(
                     Path.PathSeparator,
                     StringSplitOptions.RemoveEmptyEntries |
                     StringSplitOptions.TrimEntries))
        {
            AddDirectory(directories, directory);
        }
    }

    private static void AddPathReference(
        List<string> directories,
        string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return;

        string candidate = Environment.ExpandEnvironmentVariables(value.Trim());

        if (Directory.Exists(candidate))
        {
            AddDirectory(directories, candidate);
            return;
        }

        if (candidate.StartsWith('"'))
        {
            int closingQuote = candidate.IndexOf('"', 1);

            if (closingQuote > 1)
                candidate = candidate.Substring(1, closingQuote - 1);
        }
        else
        {
            int executableEnd = candidate.IndexOf(
                ".exe",
                StringComparison.OrdinalIgnoreCase);

            if (executableEnd >= 0)
                candidate = candidate.Substring(0, executableEnd + 4);
        }

        candidate = candidate.Trim().Trim('"');

        if (File.Exists(candidate))
        {
            AddDirectory(directories, Path.GetDirectoryName(candidate));
            return;
        }

        if (Directory.Exists(candidate))
            AddDirectory(directories, candidate);
    }

    private static void AddDirectory(
        List<string> directories,
        string directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
            return;

        try
        {
            string fullPath = Path.GetFullPath(directory);

            if (!directories.Contains(
                    fullPath,
                    StringComparer.OrdinalIgnoreCase))
            {
                directories.Add(fullPath);
            }
        }
        catch
        {
            // Ignore malformed paths from registry or environment data.
        }
    }

    private static string ReadRegistryString(
        RegistryKey key,
        string valueName)
    {
        try
        {
            return key.GetValue(
                valueName,
                null,
                RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }
}
