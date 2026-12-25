using System;
using System.IO;
using System.Text;

namespace KiSa.Hotspot.Core;

/// <summary>
/// Append-only application log with simple size-based rotation: when app.log reaches maxBytes it is
/// moved to app.log.1 and a new app.log is started. Rotation happens under the writer lock and is
/// best-effort (if another process briefly holds the file, logging continues in the current file).
/// </summary>
public sealed class AppLog : IDisposable
{
    private const long DefaultMaxBytes = 5 * 1024 * 1024;
    private static readonly UTF8Encoding Encoding = new(false);

    private readonly object _sync = new();
    private readonly string _path;
    private readonly long _maxBytes;
    private StreamWriter _writer;
    private long _bytes;
    private bool _disposed;

    public AppLog(string? path = null, long maxBytes = DefaultMaxBytes)
    {
        _path = path ?? Path.Combine(AppPaths.LogsDirectory, "app.log");
        _maxBytes = maxBytes > 0 ? maxBytes : DefaultMaxBytes;
        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        RotateIfOversizeAtStartup();
        _writer = OpenWriter();
    }

    public string LogPath => _path;

    public void Info(string message) => Write("INFO", message);

    public void Warn(string message) => Write("WARN", message);

    public void Error(string message) => Write("ERROR", message);

    public void Write(string level, string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}";
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            var lineBytes = Encoding.GetByteCount(line) + Encoding.GetByteCount(Environment.NewLine);
            if (_bytes > 0 && _bytes + lineBytes > _maxBytes)
            {
                RotateCurrentFile();
            }

            try
            {
                _writer.WriteLine(line);
                _bytes += lineBytes;
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    private void RotateIfOversizeAtStartup()
    {
        try
        {
            if (File.Exists(_path) && new FileInfo(_path).Length >= _maxBytes)
            {
                RotateFiles();
            }
        }
        catch (Exception)
        {
            // Another process may temporary hold the file; append to the current file.
        }
    }

    private StreamWriter OpenWriter()
    {
        var stream = new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        _bytes = stream.Length;
        return new StreamWriter(stream, Encoding) { AutoFlush = true };
    }

    private void RotateFiles()
    {
        var backup = _path + ".1";
        if (File.Exists(backup))
        {
            File.Delete(backup);
        }

        if (File.Exists(_path))
        {
            File.Move(_path, backup);
        }
    }

    private void RotateCurrentFile()
    {
        try
        {
            _writer.Dispose();
            RotateFiles();
            _writer = OpenWriter();
        }
        catch (Exception)
        {
            try
            {
                _writer = OpenWriter();
            }
            catch (Exception)
            {
            }
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            try
            {
                _writer.Dispose();
            }
            catch (Exception)
            {
            }
        }
    }
}
