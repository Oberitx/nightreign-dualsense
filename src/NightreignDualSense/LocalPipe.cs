using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text.Json;
using System.Threading.Channels;
using NightreignDualSense.Companion;

namespace NightreignDualSense;

internal static class LocalPipe
{
    private const string Prefix = "NightreignDualSense-";
    private const int MaxFrame = 1024;
    public const int InboxCapacity = 8;

    public static string UniqueName() => Prefix + Guid.NewGuid().ToString("N");

    public static bool IsSessionName(string value) => value.StartsWith(Prefix, StringComparison.Ordinal)
        && Guid.TryParseExact(value[Prefix.Length..], "N", out _);

    // The random private pipe name scopes the digest shared between this producer and its output host.
    internal static byte[] InputIdentityKey(string name) => Convert.FromHexString(name[Prefix.Length..]);

    internal static ValueTask WriteInputTargetAsync(Stream pipe, DszDevice? target, CancellationToken token)
    {
        if (target is null)
            return pipe.WriteAsync(new byte[] { 0 }, token);
        byte[] message = new byte[36];
        message[0] = 1;
        message[1] = (byte)target.Index;
        message[2] = (byte)target.Connection;
        message[3] = (byte)target.Model;
        Convert.FromHexString(target.Identity!).CopyTo(message, 4);
        return pipe.WriteAsync(message, token);
    }

    internal static async ValueTask<InputTarget?> ReadInputTargetAsync(Stream pipe, Backend backend, CancellationToken token)
    {
        byte[] header = new byte[1];
        await pipe.ReadExactlyAsync(header, token);
        if (backend == Backend.Legacy && header[0] == 0)
            return null;
        if (backend != Backend.Dsz || header[0] != 1)
            throw new InvalidDataException("Invalid companion input route.");
        byte[] route = new byte[35];
        await pipe.ReadExactlyAsync(route, token);
        if (route[0] >= 32 || route[1] > (byte)Connection.Bluetooth || route[2] > 1)
            throw new InvalidDataException("Invalid companion input route.");
        return new(route[0], (Connection)route[1], route[2], Convert.ToHexString(route.AsSpan(3)));
    }

    public static NamedPipeServerStream Listen(string name) =>
        new(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | PipeOptions.FirstPipeInstance);

    public static NamedPipeClientStream Connect(string name) =>
        new(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    public static Task ReadyAsync(Stream pipe, CancellationToken token) =>
        pipe.WriteAsync(new byte[] { 1 }, token).AsTask();

    public static async Task<bool> WaitReadyAsync(Stream pipe, CancellationToken token)
    {
        byte[] ready = new byte[1];
        return await pipe.ReadAsync(ready, token) == 1 && ready[0] == 1;
    }

    public static ValueTask WriteAsync(Stream pipe, ProducerFrame frame, CancellationToken token)
    {
        return pipe.WriteAsync(Encode(frame), token);
    }

    internal static byte[] Encode(ProducerFrame frame)
    {
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(frame);
        if (body.Length > MaxFrame)
            throw new InvalidDataException("Pipe frame exceeds the limit.");
        byte[] message = new byte[4 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(message, body.Length);
        body.CopyTo(message, 4);
        return message;
    }

    // Initialize the same serializer configuration in each process, without opening a lease.
    internal static void Warmup()
    {
        var pulse = new PulseRequest(1, PulsePriority.Action, 1, 1, 100, 1, 1, 10);
        var frame = new ProducerFrame(1, 1, FrameKind.Active, TriggerSetting.Resistance(1, 1),
            TriggerSetting.Bow(1, 2, 1, 1), 0, 0, pulse, [pulse], new TriggerInputStamp(1, 1, 2));
        byte[] encoded = Encode(frame);
        _ = JsonSerializer.Deserialize<ProducerFrame>(encoded.AsSpan(4));
    }

    public static async Task ReadFramesAsync(Stream pipe, ChannelWriter<ProducerFrame> inbox, CancellationToken token)
    {
        byte[] header = new byte[4];
        byte[] body = new byte[MaxFrame];
        try
        {
            while (await pipe.ReadAtLeastAsync(header, header.Length, false, token) == header.Length)
            {
                int size = BinaryPrimitives.ReadInt32LittleEndian(header);
                if (size <= 0 || size > MaxFrame)
                    break;
                await pipe.ReadExactlyAsync(body.AsMemory(0, size), token);
                var frame = JsonSerializer.Deserialize<ProducerFrame>(body.AsSpan(0, size));
                await inbox.WriteAsync(frame, token);
            }
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or JsonException)
        {
            // A broken, canceled, or malformed pipe ends this lease.
        }
        finally
        {
            inbox.TryComplete();
        }
    }
}
