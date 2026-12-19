using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace FireStudio.App.Shell;

public sealed class SingleInstanceCoordinator : IDisposable
{
    private readonly Mutex _mutex;
    private CancellationTokenSource? _cts;
    private Task? _listenTask;

    public SingleInstanceCoordinator(string? channelName = null)
    {
        ChannelName = string.IsNullOrWhiteSpace(channelName) ? DefaultChannelName() : channelName;
        _mutex = new Mutex(initiallyOwned: true, name: $@"Local\{ChannelName}.Mutex", out var createdNew);
        IsPrimaryInstance = createdNew;
    }

    public string ChannelName { get; }

    public bool IsPrimaryInstance { get; }

    public static bool TryForwardArguments(string channelName, IReadOnlyList<string> args, int timeoutMs = 1500)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", $"{channelName}.Pipe", PipeDirection.Out);
            client.Connect(timeoutMs);
            var payload = JsonSerializer.Serialize(args) + "\n";
            var bytes = Encoding.UTF8.GetBytes(payload);
            client.Write(bytes, 0, bytes.Length);
            client.Flush();
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            return false;
        }
    }

    public void StartListening(Action<IReadOnlyList<string>> onArgumentsReceived)
    {
        if (!IsPrimaryInstance || _cts is not null)
            return;

        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _listenTask = Task.Run(() => ListenLoopAsync(onArgumentsReceived, token), token);
    }

    private async Task ListenLoopAsync(Action<IReadOnlyList<string>> onArgumentsReceived, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(
                    $"{ChannelName}.Pipe",
                    PipeDirection.In,
                    1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                await server.WaitForConnectionAsync(token).ConfigureAwait(false);
                using var reader = new StreamReader(server, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
                var line = await reader.ReadLineAsync(token).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(line)
                    && JsonSerializer.Deserialize<string[]>(line) is { } args)
                {
                    onArgumentsReceived(args);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ObjectDisposedException)
            {
                // Continue listening for subsequent launches.
            }
        }
    }

    private static string DefaultChannelName()
    {
        var user = new string(Environment.UserName.Where(char.IsLetterOrDigit).ToArray());
        return string.IsNullOrEmpty(user)
            ? "FireStudio.SingleInstance"
            : $"FireStudio.SingleInstance.{user}";
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        if (IsPrimaryInstance)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch (ApplicationException)
            {
                // Already released or owned by another thread.
            }
        }
        _mutex.Dispose();
    }
}
