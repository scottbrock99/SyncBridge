using System.IO.Pipes;
using System.Text;

namespace SyncBridge.Platform;

/// <summary>Keeps one copy running. A second launch asks the running copy to show its window, then exits.</summary>
public sealed class SingleInstance : IDisposable
{
    const string Id = "SyncBridge-4C9E7A21";
    static string PipeName => $"{Id}-{Environment.UserName}";

    readonly Mutex mutex;
    readonly CancellationTokenSource cts = new();
    public bool IsFirst { get; }

    /// <summary>Raised on a background thread.</summary>
    public event Action<string>? MessageReceived;

    public SingleInstance()
    {
        mutex = new Mutex(true, $@"Local\{Id}", out bool first);
        IsFirst = first;
    }

    public void StartListening() => _ = Task.Run(ListenAsync);

    async Task ListenAsync()
    {
        while (!cts.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                await server.WaitForConnectionAsync(cts.Token);
                using var reader = new StreamReader(server, Encoding.UTF8);
                MessageReceived?.Invoke((await reader.ReadToEndAsync(cts.Token)).Trim());
            }
            catch (OperationCanceledException) { return; }
            catch { await Task.Delay(200); }
        }
    }

    public static bool SendToRunning(string message)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(2000);
            var bytes = Encoding.UTF8.GetBytes(message);
            client.Write(bytes, 0, bytes.Length);
            return true;
        }
        catch { return false; }
    }

    public void Dispose()
    {
        cts.Cancel();
        if (IsFirst) { try { mutex.ReleaseMutex(); } catch { } }
        mutex.Dispose();
    }
}
