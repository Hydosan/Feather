using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text;

/// <summary>Answers on a pipe the way the sim's data link does, for as long as someone listens: an aircraft flying north at 45 frames a second.</summary>
internal static class TestLink
{
    public static async Task Serve(string pipe, CancellationToken cancel)
    {
        await using var stream = new NamedPipeServerStream(pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        await stream.WaitForConnectionAsync(cancel);
        for (var asked = 0; asked < 8; asked++)
        {
            var head = new byte[16];
            await stream.ReadExactlyAsync(head, cancel);
            await stream.ReadExactlyAsync(new byte[BinaryPrimitives.ReadInt32LittleEndian(head) - 16], cancel);
        }
        static byte[] I(int value) => BitConverter.GetBytes(value);
        async Task Send(int kind, params byte[][] parts)
        {
            var body = parts.SelectMany(p => p).ToArray();
            await stream.WriteAsync((byte[])[.. I(body.Length + 12), .. I(5), .. I(kind), .. body], cancel);
        }
        try
        {
            await Send(2, new byte[296]);
            await Send(4, I(0), I(2), I(1));
            for (var i = 0; ; i++)
            {
                await Send(8, I(1), I(0), I(1), I(0), I(1), I(1), I(3), [.. Encoding.UTF8.GetBytes("Cessna 172 Skyhawk").Concat(new byte[256]).Take(256)], BitConverter.GetBytes(38.70 + i * 0.002), BitConverter.GetBytes(-9.1));
                for (var n = 0; n < 9; n++) await Send(7, I(0), I(1), I(0), BitConverter.GetBytes(45f), BitConverter.GetBytes(1f));
                await Task.Delay(200, cancel);
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException) { /* Nobody listens any more. */ }
    }
}
