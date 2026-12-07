using System.Text;

namespace ModbusTool.Logging;

public sealed class FrameLogger : IDisposable
{
    private readonly object _sync = new();
    private readonly StreamWriter? _writer;
    private readonly bool _writeConsole;

    public FrameLogger(string? session, bool writeFile = true, bool writeConsole = true)
    {
        Session = session ?? "-";
        _writeConsole = writeConsole;
        if (!writeFile)
        {
            return;
        }

        string directory = Path.Combine(AppContext.BaseDirectory, "logs");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, $"frames-{DateTime.Now:yyyyMMdd}.log");
        _writer = new StreamWriter(
            new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite),
            new UTF8Encoding(false))
        {
            AutoFlush = true
        };
    }

    public string Session { get; }

    public void Rx(byte[] frame, string summary) => Write("RX", frame, summary);

    public void Tx(byte[] frame, string summary) => Write("TX", frame, summary);

    public void Info(string message)
    {
        string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [INFO] [{Session}] {message}";
        WriteLine(line);
    }

    public void Warning(string message)
    {
        string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [WARN] [{Session}] {message}";
        WriteLine(line);
    }

    public static string Hex(ReadOnlySpan<byte> frame) =>
        string.Join(' ', frame.ToArray().Select(value => value.ToString("X2")));

    private void Write(string direction, byte[] frame, string summary)
    {
        string line =
            $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{direction}] [{Session}] " +
            $"{Hex(frame)} | {summary}";
        WriteLine(line);
    }

    private void WriteLine(string line)
    {
        lock (_sync)
        {
            if (_writeConsole)
            {
                Console.WriteLine(line);
            }
            _writer?.WriteLine(line);
        }
    }

    public void Dispose() => _writer?.Dispose();
}
