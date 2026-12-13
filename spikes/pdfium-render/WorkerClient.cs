using System.Diagnostics;
using System.IO.MemoryMappedFiles;

// Host-side handle on one worker process and its shared memory block.
internal sealed class WorkerClient : IDisposable
{
    public const int Capacity = 64 * 1024 * 1024;
    private static int _next;

    private readonly MemoryMappedFile _map;
    private readonly BinaryReader _reader;
    private readonly BinaryWriter _writer;

    public Process Process { get; }
    public MemoryMappedViewAccessor View { get; }

    public WorkerClient()
    {
        var name = $"vitra-spike-{Environment.ProcessId}-{Interlocked.Increment(ref _next)}";
        _map = MemoryMappedFile.CreateNew(name, Capacity);
        View = _map.CreateViewAccessor();

        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add("worker");
        start.ArgumentList.Add(name);
        Process = Process.Start(start)!;
        Process.ErrorDataReceived += (_, _) => { };
        Process.BeginErrorReadLine();
        _reader = new BinaryReader(Process.StandardOutput.BaseStream);
        _writer = new BinaryWriter(Process.StandardInput.BaseStream);
        if (_reader.ReadString() != "ready") throw new InvalidOperationException("worker did not start");
    }

    /// <returns>Page count, or a negated PDFium error code.</returns>
    public int Open(string path)
    {
        _writer.Write("open");
        _writer.Write(path);
        _writer.Flush();
        return _reader.ReadInt32();
    }

    public unsafe void CopyPixels(byte[] destination, int length)
    {
        byte* pointer = null;
        View.SafeMemoryMappedViewHandle.AcquirePointer(ref pointer);
        new ReadOnlySpan<byte>(pointer, length).CopyTo(destination);
        View.SafeMemoryMappedViewHandle.ReleasePointer();
    }

    public (int Width, int Height, double RenderMs) Render(int page, int width)
    {
        _writer.Write("render");
        _writer.Write(page);
        _writer.Write(width);
        _writer.Flush();
        return (_reader.ReadInt32(), _reader.ReadInt32(), _reader.ReadDouble());
    }

    public void Ping()
    {
        _writer.Write("ping");
        _writer.Flush();
        _reader.ReadInt32();
    }

    public void ReceiveThroughPipe(byte[] destination)
    {
        _writer.Write("send");
        _writer.Write(destination.Length);
        _writer.Flush();
        _reader.BaseStream.ReadExactly(destination);
    }

    /// <summary>Asks the worker to crash and returns once the host has noticed.</summary>
    public void Crash()
    {
        _writer.Write("crash");
        _writer.Flush();
        try { _reader.ReadInt32(); throw new InvalidOperationException("worker survived"); }
        catch (EndOfStreamException) { }
        Process.WaitForExit();
    }

    public void Dispose()
    {
        try { _writer.Close(); } catch (IOException) { }
        if (!Process.WaitForExit(3000)) Process.Kill();
        Process.Dispose();
        View.Dispose();
        _map.Dispose();
    }
}
