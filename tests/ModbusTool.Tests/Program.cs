using System.Buffers.Binary;
using System.Net;
using ModbusTool.Config;
using ModbusTool.Logging;
using ModbusTool.Master;
using ModbusTool.Protocol;
using ModbusTool.Slave;

var suite = new TestSuite();
await suite.RunAsync();
return suite.Failed == 0 ? 0 : 1;

internal sealed class TestSuite
{
    private readonly List<string> _lines = [];

    public int Passed { get; private set; }
    public int Failed { get; private set; }

    public async Task RunAsync()
    {
        Run("MBAP lengths and 9-byte exception frame", TestMbap);
        Run("FrameSplitter full/half/sticky/malformed", TestSplitter);
        Run("Four 32-bit word orders", TestWordOrders);
        Run("Holding and Input are independent", TestRegisterAreas);
        Run("RTU CRC and corrupted frame", TestRtu);
        Run("Fault rule matching", TestFault);
        await RunAsyncTest("TCP server/client end-to-end", TestEndToEnd);

        foreach (string line in _lines)
        {
            Console.WriteLine(line);
        }
        Console.WriteLine($"RESULT passed={Passed} failed={Failed}");
    }

    private void Run(string name, Action test) => InternalRun(name, test);

    private async Task RunAsyncTest(string name, Func<Task> test)
    {
        try
        {
            await test();
            Passed++;
            _lines.Add($"PASS {name}");
        }
        catch (Exception ex)
        {
            Failed++;
            _lines.Add($"FAIL {name}: {ex.Message}");
        }
    }

    private void InternalRun(string name, Action test)
    {
        try
        {
            test();
            Passed++;
            _lines.Add($"PASS {name}");
        }
        catch (Exception ex)
        {
            Failed++;
            _lines.Add($"FAIL {name}: {ex.Message}");
        }
    }

    private static void TestMbap()
    {
        byte[] readRequestPdu = [0x03, 0x00, 0x00, 0x00, 0x0A];
        byte[] frame = FrameCodec.Encode(0x1234, 1, readRequestPdu);
        Equal(12, frame.Length);
        Equal((ushort)6, BinaryPrimitives.ReadUInt16BigEndian(frame.AsSpan(4, 2)));

        var decoded = FrameCodec.Decode(frame);
        Equal((ushort)0x1234, decoded.Header.TransactionId);
        Equal((byte)1, decoded.Header.UnitId);
        SequenceEqual(readRequestPdu, decoded.Pdu);

        var tenRegisterResponsePdu = new byte[22];
        tenRegisterResponsePdu[0] = 0x03;
        tenRegisterResponsePdu[1] = 20;
        byte[] tenRegisterResponse = FrameCodec.Encode(0x1235, 1, tenRegisterResponsePdu);
        Equal(29, tenRegisterResponse.Length);
        Equal((ushort)23, BinaryPrimitives.ReadUInt16BigEndian(
            tenRegisterResponse.AsSpan(4, 2)));

        byte[] exceptionPdu = FrameCodec.BuildExceptionPdu(0x03, ExceptionCodes.IllegalDataAddress);
        byte[] exception = FrameCodec.Encode(0x4321, 1, exceptionPdu);
        Equal(9, exception.Length);
        Equal((ushort)3, BinaryPrimitives.ReadUInt16BigEndian(exception.AsSpan(4, 2)));

        bool threw = false;
        try
        {
            _ = new MbapHeader(1, 0, 5, 1).Encode(5);
        }
        catch (InvalidOperationException)
        {
            threw = true;
        }
        True(threw, "MBAP length mismatch should throw.");
    }

    private static void TestSplitter()
    {
        byte[] first = FrameCodec.Encode(1, 1, [0x03, 0x00, 0x00, 0x00, 0x01]);
        byte[] second = FrameCodec.Encode(2, 1, [0x04, 0x00, 0x00, 0x00, 0x01]);

        var whole = new FrameSplitter();
        whole.Append(first);
        True(whole.TryReadFrame(out byte[]? wholeFrame, out _), "Whole frame not parsed.");
        SequenceEqual(first, wholeFrame!);

        var half = new FrameSplitter();
        half.Append(first.AsSpan(0, 5));
        True(!half.TryReadFrame(out _, out _), "Half frame should wait for more bytes.");
        half.Append(first.AsSpan(5));
        True(half.TryReadFrame(out byte[]? completed, out _), "Completed frame not parsed.");
        SequenceEqual(first, completed!);

        var sticky = new FrameSplitter();
        sticky.Append(first);
        sticky.Append(second);
        True(sticky.TryReadFrame(out byte[]? stickyFirst, out _), "First sticky frame missing.");
        SequenceEqual(first, stickyFirst!);
        True(sticky.TryReadFrame(out byte[]? stickySecond, out _), "Second sticky frame missing.");
        SequenceEqual(second, stickySecond!);

        var malformed = new FrameSplitter();
        malformed.Append([0x77, 0x88, 0x99]);
        malformed.Append(first);
        True(malformed.TryReadFrame(out byte[]? resynced, out string? discarded),
            "Malformed prefix resynchronization failed.");
        SequenceEqual(first, resynced!);
        True(!string.IsNullOrWhiteSpace(discarded), "Discarded bytes not reported.");
    }

    private static void TestWordOrders()
    {
        foreach (string order in new[] { "ABCD", "CDAB", "BADC", "DCBA" })
        {
            ushort[] floatRegisters = RegisterValue.Encode(25.6, "float32", order);
            float decodedFloat = (float)RegisterValue.Decode(floatRegisters, "float32", order);
            Equal(BitConverter.SingleToUInt32Bits(25.6f),
                BitConverter.SingleToUInt32Bits(decodedFloat));

            ushort[] intRegisters = RegisterValue.Encode(-12345, "int32", order);
            int decodedInt = (int)RegisterValue.Decode(intRegisters, "int32", order);
            Equal(-12345, decodedInt);
        }

        SequenceEqual(
            new ushort[] { 0x41CC, 0xCCCD },
            RegisterValue.Encode(25.6, "float32", "ABCD"));
        SequenceEqual(
            new ushort[] { 0xCCCD, 0x41CC },
            RegisterValue.Encode(25.6, "float32", "CDAB"));
        SequenceEqual(
            new ushort[] { 0xCC41, 0xCDCC },
            RegisterValue.Encode(25.6, "float32", "BADC"));
        SequenceEqual(
            new ushort[] { 0xCDCC, 0xCC41 },
            RegisterValue.Encode(25.6, "float32", "DCBA"));
    }

    private static void TestRegisterAreas()
    {
        var map = new RegisterMap(Config());
        True(map.TryReadHolding(0, 1, out ushort[] holding), "Holding read failed.");
        True(map.TryReadInput(0, 1, out ushort[] input), "Input read failed.");
        Equal((ushort)100, holding[0]);
        Equal((ushort)7, input[0]);

        True(map.TryWriteHolding(0, [250]), "Holding write failed.");
        map.TryReadHolding(0, 1, out holding);
        map.TryReadInput(0, 1, out input);
        Equal((ushort)250, holding[0]);
        Equal((ushort)7, input[0]);
    }

    private static void TestRtu()
    {
        byte[] request = RtuFrameCodec.Encode(1, [0x03, 0x00, 0x00, 0x00, 0x0A]);
        SequenceEqual(
            new byte[] { 0x01, 0x03, 0x00, 0x00, 0x00, 0x0A, 0xC5, 0xCD },
            request);

        True(RtuFrameCodec.TryDecode(request, out byte unit, out byte[]? pdu, out _),
            "RTU frame decode failed.");
        Equal((byte)1, unit);
        SequenceEqual(new byte[] { 0x03, 0x00, 0x00, 0x00, 0x0A }, pdu!);

        request[4] ^= 0x01;
        True(!RtuFrameCodec.TryDecode(request, out _, out _, out string? error),
            "Corrupted RTU frame should fail.");
        Contains("CRC16", error!);
    }

    private static void TestFault()
    {
        var injector = new FaultInjector(new FaultConfig
        {
            Rules =
            [
                new FaultRuleConfig
                {
                    Match = new FaultMatchConfig { Function = "03", RequestIndex = 2 },
                    Action = "delay",
                    DelayMs = 50
                }
            ]
        });
        Equal(FaultAction.None, injector.Evaluate(3, 0).Action);
        Equal(FaultAction.Delay, injector.Evaluate(3, 0).Action);
        Equal(FaultAction.None, injector.Evaluate(4, 0).Action);
    }

    private static async Task TestEndToEnd()
    {
        var config = Config();
        using var logger = new FrameLogger("test", writeFile: false, writeConsole: false);
        var server = new ModbusSlaveServer(
            new RegisterMap(config),
            new FaultInjector(null),
            logger);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Task serverTask = server.RunAsync(IPAddress.Loopback, 0, cts.Token);
        await WaitUntilAsync(() => server.BoundPort > 0, 2000);

        await using var client = new ModbusTcpClient(
            "127.0.0.1",
            server.BoundPort,
            timeoutMs: 1000,
            retryCount: 0,
            new FrameLogger("test-client", writeFile: false, writeConsole: false));
        await client.ConnectAsync();

        ushort[] holding = await client.ReadRegistersAsync(1, 0x03, 0, 1);
        ushort[] input = await client.ReadRegistersAsync(1, 0x04, 0, 1);
        Equal((ushort)100, holding[0]);
        Equal((ushort)7, input[0]);

        await client.WriteSingleRegisterAsync(1, 0, 250);
        holding = await client.ReadRegistersAsync(1, 0x03, 0, 1);
        input = await client.ReadRegistersAsync(1, 0x04, 0, 1);
        Equal((ushort)250, holding[0]);
        Equal((ushort)7, input[0]);

        await client.WriteMultipleRegistersAsync(1, 2, new ushort[] { 1, 2, 3 });
        ushort[] written = await client.ReadRegistersAsync(1, 0x03, 2, 3);
        SequenceEqual(new ushort[] { 1, 2, 3 }, written);

        bool exception02 = false;
        try
        {
            await client.ReadRegistersAsync(1, 0x03, 65535, 2);
        }
        catch (ModbusException ex)
        {
            exception02 = ex.ExceptionCode == ExceptionCodes.IllegalDataAddress;
        }
        True(exception02, "Expected Illegal Data Address exception 02.");

        bool exception01 = false;
        try
        {
            _ = await client.SendRawPduAsync(1, [0x08, 0x00, 0x00]);
        }
        catch (ModbusException ex)
        {
            exception01 = ex.ExceptionCode == ExceptionCodes.IllegalFunction;
        }
        True(exception01, "Expected Illegal Function exception 01.");

        bool exception03 = false;
        try
        {
            _ = await client.SendRawPduAsync(1, [0x10, 0x00, 0x1E, 0x00, 0x02, 0x02, 0x00, 0x01]);
        }
        catch (ModbusException ex)
        {
            exception03 = ex.ExceptionCode == ExceptionCodes.IllegalDataValue;
        }
        True(exception03, "Expected Illegal Data Value exception 03.");

        cts.Cancel();
        try
        {
            await serverTask;
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static SlaveConfig Config() => new()
    {
        UnitId = 1,
        HoldingRegisters =
        [
            new RegisterDefinitionConfig
            {
                Address = 0,
                Type = "uint16",
                Value = 100,
                Mode = "fixed"
            }
        ],
        InputRegisters =
        [
            new RegisterDefinitionConfig
            {
                Address = 0,
                Type = "uint16",
                Value = 7,
                Mode = "fixed"
            }
        ]
    };

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs)
    {
        DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return;
            }
            await Task.Delay(20);
        }
        throw new TimeoutException("Condition was not met before timeout.");
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"expected={expected}, actual={actual}");
        }
    }

    private static void True(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static void Contains(string expected, string actual)
    {
        if (!actual.Contains(expected, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Expected '{actual}' to contain '{expected}'.");
        }
    }

    private static void SequenceEqual<T>(IEnumerable<T> expected, IEnumerable<T> actual)
    {
        if (!expected.SequenceEqual(actual))
        {
            throw new InvalidOperationException(
                $"Sequence mismatch. expected=[{string.Join(",", expected)}], " +
                $"actual=[{string.Join(",", actual)}]");
        }
    }
}
