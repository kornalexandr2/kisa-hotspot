using System;
using System.IO;
using System.Text.Json;

namespace KiSa.Hotspot.Core;

public sealed class RuntimeState
{
    public bool LastDesiredRunning { get; set; }
}

/// <summary>
/// Persists the last desired engine state so "Помнить последнее состояние" can restore it after
/// service restart/reboot. Written only by the service runtime; errors never break the service.
/// </summary>
public sealed class RuntimeStateStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _path;

    public RuntimeStateStore(string? path = null)
    {
        _path = string.IsNullOrWhiteSpace(path) ? AppPaths.RuntimeStateFile : path;
    }

    public string StatePath => _path;

    public RuntimeState Load()
    {
        try
        {
            if (!File.Exists(_path))
            {
                return new RuntimeState();
            }

            var json = File.ReadAllText(_path);
            return JsonSerializer.Deserialize<RuntimeState>(json, JsonOptions) ?? new RuntimeState();
        }
        catch (Exception)
        {
            return new RuntimeState();
        }
    }

    public bool LoadLastDesiredRunning() => Load().LastDesiredRunning;

    public void SaveLastDesiredRunning(bool value)
    {
        try
        {
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new RuntimeState { LastDesiredRunning = value }, JsonOptions));
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception)
        {
        }
    }
}
