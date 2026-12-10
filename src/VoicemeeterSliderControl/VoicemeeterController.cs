using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;

namespace VoicemeeterSliderControl;

public sealed class VoicemeeterController : IDisposable
{
    private const float SendThresholdDb = 0.10f;
    private const float OsdThresholdDb = 0.10f;

    private static readonly TimeSpan RetryDelay =
        TimeSpan.FromMilliseconds(500);

    private readonly object _sync = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly Thread _worker;
    private readonly VoicemeeterRemoteSession _session;

    private SliderMapping[] _mappings = Array.Empty<SliderMapping>();
    private float[] _latestValues = Array.Empty<float>();

    private readonly Dictionary<string, float> _lastSent =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, float> _lastOsd =
        new(StringComparer.OrdinalIgnoreCase);

    private DateTime _nextRetryUtc = DateTime.MinValue;
    private string _lastError;
    private bool _enabled = true;
    private bool _stopping;

    public event Action<int, SliderMapping, float> SliderValueApplied;

    public VoicemeeterController(VoicemeeterRemoteSession session)
    {
        _session = session ??
            throw new ArgumentNullException(nameof(session));

        _worker = new Thread(WorkerLoop)
        {
            IsBackground = true,
            Name = "Voicemeeter Output Worker"
        };

        _worker.Start();
    }

    public void UpdateConfiguration(AppConfig config)
    {
        SliderMapping[] mappings = (config?.SliderSets ??
                                    new List<SliderMapping>())
            .Where(mapping =>
                mapping != null &&
                mapping.Slider >= 0 &&
                !string.IsNullOrWhiteSpace(mapping.VoicemeeterValue))
            .Select(mapping => new SliderMapping
            {
                Slider = mapping.Slider,
                VoicemeeterValue = mapping.VoicemeeterValue.Trim(),
                DisplayName = string.IsNullOrWhiteSpace(mapping.DisplayName)
                    ? mapping.VoicemeeterValue
                    : mapping.DisplayName.Trim()
            })
            .GroupBy(mapping => mapping.Slider)
            .Select(group => group.Last())
            .ToArray();

        lock (_sync)
        {
            _mappings = mappings;
            _lastSent.Clear();
            _lastOsd.Clear();
            _nextRetryUtc = DateTime.MinValue;
        }

        _wake.Set();
    }

    public void SetEnabled(bool enabled)
    {
        lock (_sync)
        {
            _enabled = enabled;

            if (!enabled)
            {
                _lastSent.Clear();
                _lastOsd.Clear();
            }
        }

        _wake.Set();
    }

    public void SubmitValues(IReadOnlyList<float> values)
    {
        if (values == null || values.Count == 0)
            return;

        lock (_sync)
            _latestValues = values.ToArray();

        _wake.Set();
    }

    private void WorkerLoop()
    {
        while (true)
        {
            _wake.WaitOne(20);

            lock (_sync)
            {
                if (_stopping)
                    return;
            }

            ProcessLatest();
        }
    }

    private void ProcessLatest()
    {
        SliderMapping[] mappings;
        float[] values;
        bool enabled;

        lock (_sync)
        {
            mappings = _mappings;
            values = _latestValues;
            enabled = _enabled;
        }

        if (!enabled ||
            mappings.Length == 0 ||
            values.Length == 0)
        {
            return;
        }

        var updates = new List<(SliderMapping Mapping, float Db)>();

        foreach (SliderMapping mapping in mappings)
        {
            if (mapping.Slider >= values.Length)
                continue;

            float db = ArduinoConnection.Map(
                values[mapping.Slider],
                0f,
                100f,
                -60f,
                12f);

            db = Math.Clamp(db, -60f, 12f);

            lock (_sync)
            {
                if (!_lastSent.TryGetValue(
                        mapping.VoicemeeterValue,
                        out float previous) ||
                    Math.Abs(db - previous) >= SendThresholdDb)
                {
                    updates.Add((mapping, db));
                }
            }
        }

        if (updates.Count == 0 ||
            DateTime.UtcNow < _nextRetryUtc)
        {
            return;
        }

        try
        {
            string script = string.Join(
                ";",
                updates.Select(update =>
                    $"{update.Mapping.VoicemeeterValue}=" +
                    $"{update.Db.ToString("0.00", CultureInfo.InvariantCulture)}"));

            _session.SetParameters(script);

            lock (_sync)
            {
                foreach (var update in updates)
                {
                    _lastSent[update.Mapping.VoicemeeterValue] =
                        update.Db;
                }

                _nextRetryUtc = DateTime.MinValue;
                _lastError = null;
            }

            var osdCandidate = updates
                .Where(update =>
                {
                    lock (_sync)
                    {
                        return !_lastOsd.TryGetValue(
                                   update.Mapping.VoicemeeterValue,
                                   out float previous) ||
                               Math.Abs(update.Db - previous) >= OsdThresholdDb;
                    }
                })
                .LastOrDefault();

            if (osdCandidate.Mapping != null)
            {
                lock (_sync)
                {
                    _lastOsd[osdCandidate.Mapping.VoicemeeterValue] =
                        osdCandidate.Db;
                }

                SliderValueApplied?.Invoke(
                    osdCandidate.Mapping.Slider,
                    osdCandidate.Mapping,
                    osdCandidate.Db);
            }
        }
        catch (Exception ex)
        {
            bool logError;

            lock (_sync)
            {
                string errorKey = $"{ex.GetType().FullName}: {ex.Message}";
                logError = !string.Equals(
                    _lastError,
                    errorKey,
                    StringComparison.Ordinal);

                _lastError = errorKey;
                _lastSent.Clear();
                _nextRetryUtc = DateTime.UtcNow + RetryDelay;
            }

            if (logError)
                AppLog.Error("Не удалось передать параметры в VoiceMeeter.", ex);
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_stopping)
                return;

            _stopping = true;
        }

        _wake.Set();

        try
        {
            _worker.Join(1000);
        }
        catch (Exception ex)
        {
            AppLog.Error("Ошибка остановки рабочего потока VoiceMeeter.", ex);
        }

        _wake.Dispose();
    }
}
