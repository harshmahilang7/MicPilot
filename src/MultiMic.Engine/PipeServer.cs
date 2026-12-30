using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using MultiMic.Core;

namespace MultiMic.Engine;

/// <summary>Lets UI processes of the same Windows user connect. A bad or dead client never affects audio.</summary>
public sealed class PipeServer : IDisposable
{
    private readonly Func<Command, EngineState> _handle;
    private readonly List<Client> _clients = [];
    private readonly CancellationTokenSource _stop = new();

    private sealed record Client(NamedPipeServerStream Pipe, SemaphoreSlim Writing);

    public PipeServer(Func<Command, EngineState> handle)
    {
        _handle = handle;
        _ = Task.Run(AcceptAsync);
    }

    public static string ToLine(EngineState state) => JsonSerializer.Serialize(state, Wire.Line);

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var pipe = new NamedPipeServerStream(Wire.PipeName, PipeDirection.InOut, 4, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly,
                    inBufferSize: 65536, outBufferSize: 65536); // without buffers both sides can wait on each other
                await pipe.WaitForConnectionAsync(_stop.Token);
                _ = Task.Run(() => ServeAsync(new Client(pipe, new SemaphoreSlim(1))));
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Log.Write($"Pipe: {ex.Message}");
                await Task.Delay(500);
            }
        }
    }

    private async Task ServeAsync(Client client)
    {
        try
        {
            using var reader = new StreamReader(client.Pipe, Encoding.UTF8, leaveOpen: true);
            await SendAsync(client, ToLine(_handle(new Command("hello"))));
            lock (_clients) _clients.Add(client);
            while (await reader.ReadLineAsync(_stop.Token) is { } line)
            {
                try
                {
                    if (JsonSerializer.Deserialize<Command>(line, Wire.Line) is { } command)
                        await SendAsync(client, ToLine(_handle(command)));
                }
                catch (Exception ex) when (ex is not IOException) { Log.Write($"Command failed: {ex.Message}"); }
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { }
        finally
        {
            lock (_clients) _clients.Remove(client);
            await client.Pipe.DisposeAsync();
        }
    }

    public void Broadcast(string line)
    {
        Client[] clients;
        lock (_clients) clients = [.. _clients];
        foreach (Client client in clients) _ = SendAsync(client, line);
    }

    private static async Task SendAsync(Client client, string line)
    {
        // A client that stopped reading is dropped instead of piling up messages.
        using var timeout = new CancellationTokenSource(2000);
        try
        {
            await client.Writing.WaitAsync(timeout.Token);
            try { await client.Pipe.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"), timeout.Token); }
            finally { client.Writing.Release(); }
        }
        catch { try { client.Pipe.Dispose(); } catch { /* already gone */ } }
    }

    public void Dispose()
    {
        _stop.Cancel();
        lock (_clients) foreach (Client c in _clients) c.Pipe.Dispose();
    }
}
