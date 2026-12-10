using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace VoicemeeterSliderControl;

public sealed class ArduinoDeviceIdentity
{
    public string DeviceInstanceId { get; set; } = string.Empty;
    public string ContainerId { get; set; } = string.Empty;
    public string LocationInformation { get; set; } = string.Empty;
    public string ParentIdPrefix { get; set; } = string.Empty;
    public List<string> HardwareIds { get; set; } = new();

    [JsonIgnore]
    public bool HasIdentity =>
        !string.IsNullOrWhiteSpace(DeviceInstanceId) ||
        !string.IsNullOrWhiteSpace(ContainerId) ||
        !string.IsNullOrWhiteSpace(LocationInformation) ||
        !string.IsNullOrWhiteSpace(ParentIdPrefix) ||
        (HardwareIds?.Any(id => !string.IsNullOrWhiteSpace(id)) ?? false);

    public ArduinoDeviceIdentity Clone()
    {
        return new ArduinoDeviceIdentity
        {
            DeviceInstanceId = DeviceInstanceId ?? string.Empty,
            ContainerId = ContainerId ?? string.Empty,
            LocationInformation = LocationInformation ?? string.Empty,
            ParentIdPrefix = ParentIdPrefix ?? string.Empty,
            HardwareIds = HardwareIds?
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList() ?? new List<string>()
        };
    }

    internal bool IsEquivalentTo(ArduinoDeviceIdentity other)
    {
        if (other == null)
            return false;

        return string.Equals(
                   DeviceInstanceId,
                   other.DeviceInstanceId,
                   StringComparison.OrdinalIgnoreCase) &&
               string.Equals(
                   ContainerId,
                   other.ContainerId,
                   StringComparison.OrdinalIgnoreCase) &&
               string.Equals(
                   LocationInformation,
                   other.LocationInformation,
                   StringComparison.OrdinalIgnoreCase) &&
               string.Equals(
                   ParentIdPrefix,
                   other.ParentIdPrefix,
                   StringComparison.OrdinalIgnoreCase) &&
               (HardwareIds ?? new List<string>())
                   .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                   .SequenceEqual(
                       (other.HardwareIds ?? new List<string>())
                           .OrderBy(id => id, StringComparer.OrdinalIgnoreCase),
                       StringComparer.OrdinalIgnoreCase);
    }
}
