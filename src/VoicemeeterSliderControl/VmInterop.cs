using System;
using System.Collections.Generic;

namespace VoicemeeterSliderControl;

public static class VmInterop
{
    public const int PotatoType = 3;

    public static string GetVoicemeeterKindName(
        VoicemeeterRemoteSession session)
    {
        return session.VoicemeeterType switch
        {
            1 => "Basic",
            2 => "Banana",
            3 => "Potato",
            6 => "Potato x64",
            _ => $"неизвестно (код {session.VoicemeeterType})"
        };
    }

    public static List<ChannelInfo> DiscoverChannels(
        VoicemeeterRemoteSession session)
    {
        if (session == null)
            throw new ArgumentNullException(nameof(session));

        int stripCount = session.VoicemeeterType switch
        {
            1 => 3,
            2 => 5,
            3 or 6 => 8,
            _ => 0
        };

        int busCount = session.VoicemeeterType switch
        {
            1 => 2,
            2 => 5,
            3 or 6 => 8,
            _ => 0
        };

        var channels = new List<ChannelInfo>(
            stripCount + busCount);

        for (int index = 0; index < stripCount; index++)
        {
            channels.Add(CreateChannel(
                session,
                "Strip",
                index));
        }

        for (int index = 0; index < busCount; index++)
        {
            channels.Add(CreateChannel(
                session,
                "Bus",
                index));
        }

        return channels;
    }

    private static ChannelInfo CreateChannel(
        VoicemeeterRemoteSession session,
        string kind,
        int index)
    {
        string fallbackLabel = $"{kind} {index + 1}";
        string parameterName = $"{kind}[{index}].Label";
        string label;

        try
        {
            label = session.GetTextParameter(parameterName);
        }
        catch (Exception ex)
        {
            AppLog.Warning(
                $"Не удалось получить подпись {parameterName}: {ex.Message}");
            label = string.Empty;
        }

        if (string.IsNullOrWhiteSpace(label))
            label = fallbackLabel;

        return new ChannelInfo
        {
            Kind = kind,
            Index = index,
            Label = label
        };
    }

    public sealed class ChannelInfo
    {
        public string Kind { get; set; } = string.Empty;
        public int Index { get; set; }
        public string Label { get; set; } = string.Empty;

        public string ParamPrefix => $"{Kind}[{Index}]";
    }
}
