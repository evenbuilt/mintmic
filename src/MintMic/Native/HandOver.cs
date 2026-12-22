using System.IO;
using System.IO.Pipes;
using MintMic.Core;

namespace MintMic.Native;

/// <summary>
/// A .mintmic file opened from Explorer starts a second MintMic, which hands the file's name to the one already
/// running. Only this Windows user can use the pipe, and only names of profile files go through it.
/// </summary>
public sealed class HandOver : IDisposable
{
    const int MaxFiles = 20, MaxBytes = 32 * 1024;
    readonly CancellationTokenSource _stop = new();

    /// <summary>The profile files among a program's arguments.</summary>
    public static string[] Files(IEnumerable<string> args) => args
        .Where(a => a.EndsWith(ProfileFile.Extension, StringComparison.OrdinalIgnoreCase) && Path.IsPathFullyQualified(a) && File.Exists(a)).Take(MaxFiles).ToArray();

    public HandOver(string name, Action<string[]> open) => _ = Task.Run(() => Listen(name, open));

    async Task Listen(string name, Action<string[]> open)
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(_stop.Token);
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                limit.CancelAfter(2000);
                var bytes = new byte[MaxBytes];
                int n = 0, read;
                while (n < bytes.Length && (read = await pipe.ReadAsync(bytes.AsMemory(n), limit.Token)) > 0) n += read;
                if (n < bytes.Length && Files(System.Text.Encoding.UTF8.GetString(bytes, 0, n).Split('\n')) is { Length: > 0 } files) open(files);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                try { await Task.Delay(1000, _stop.Token); } catch (OperationCanceledException) { }
            }
        }
    }

    public static bool Send(string name, string[] files)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", name, PipeDirection.Out, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            pipe.Connect(3000);
            using var limit = new CancellationTokenSource(3000);
            // Off this thread's own context, and never longer than the limit.
            Task.Run(() => pipe.WriteAsync(System.Text.Encoding.UTF8.GetBytes(string.Join('\n', files)), limit.Token).AsTask()).GetAwaiter().GetResult();
            return true;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException) { return false; }
    }

    public void Dispose() => _stop.Cancel();
}
