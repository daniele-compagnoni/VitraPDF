using System.IO.Pipes;

namespace VitraPdf.Core;

/// <summary>
/// Lets the first copy of the app receive the files that later copies were asked to open.
/// A later copy does no UI work at all: it hands over its files and exits.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private readonly string _name;
    private readonly Mutex _mutex;
    private readonly CancellationTokenSource _stop = new();

    private SingleInstance(string name, Mutex mutex) => (_name, _mutex) = (name, mutex);

    /// <returns>The claim, or null when another copy already holds it.</returns>
    public static SingleInstance? TryClaim(string name)
    {
        var mutex = new Mutex(initiallyOwned: false, @"Local\" + name, out bool first);
        if (first) return new SingleInstance(name, mutex);
        mutex.Dispose();
        return null;
    }

    public void Listen(Action<string[]> received) => _ = Task.Run(async () =>
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(_name, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(_stop.Token);

                using var writer = new BinaryWriter(pipe, System.Text.Encoding.UTF8, leaveOpen: true);
                writer.Write(Environment.ProcessId); // so the sender can pass on the right to come to the front
                writer.Flush();

                using var reader = new BinaryReader(pipe, System.Text.Encoding.UTF8, leaveOpen: true);
                var files = new string[Math.Clamp(reader.ReadInt32(), 0, 1000)];
                for (int i = 0; i < files.Length; i++) files[i] = reader.ReadString();
                received(files);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (IOException)
            {
                // A sender that gave up half way; wait for the next one.
            }
        }
    });

    /// <returns>False when the other copy did not answer in time.</returns>
    public static bool Send(string name, string[] files, Action<int>? beforeSending = null, int timeoutMilliseconds = 5000)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
            pipe.Connect(timeoutMilliseconds);
            using var reader = new BinaryReader(pipe, System.Text.Encoding.UTF8, leaveOpen: true);
            beforeSending?.Invoke(reader.ReadInt32());

            using var writer = new BinaryWriter(pipe, System.Text.Encoding.UTF8, leaveOpen: true);
            writer.Write(files.Length);
            foreach (var file in files) writer.Write(file);
            writer.Flush();
            return true;
        }
        catch (Exception error) when (error is IOException or TimeoutException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _mutex.Dispose();
    }
}
