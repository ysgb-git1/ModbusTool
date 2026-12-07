using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using ModbusTool.Logging;
using ModbusTool.Protocol;

namespace ModbusTool.Slave;

public sealed class ModbusSlaveServer
{
    private readonly RegisterMap _registerMap;
    private readonly FaultInjector _faultInjector;
    private readonly FrameLogger _logger;
    private readonly ConcurrentDictionary<int, TcpClient> _clients = new();
    private TcpListener? _listener;
    private int _nextSessionId;

    public ModbusSlaveServer(
        RegisterMap registerMap,
        FaultInjector faultInjector,
        FrameLogger? logger = null)
    {
        _registerMap = registerMap;
        _faultInjector = faultInjector;
        _logger = logger ?? new FrameLogger("server");
    }

    public int BoundPort { get; private set; }

    public async Task RunAsync(
        IPAddress ipAddress,
        int port,
        CancellationToken cancellationToken)
    {
        _listener = new TcpListener(ipAddress, port);
        _listener.Start();
        BoundPort = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _logger.Info(
            $"Modbus TCP 从站启动，监听 {ipAddress}:{BoundPort}，UnitId={_registerMap.UnitId}");

        var clientTasks = new ConcurrentBag<Task>();
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                TcpClient client = await _listener.AcceptTcpClientAsync(cancellationToken);
                int sessionId = Interlocked.Increment(ref _nextSessionId);
                _clients[sessionId] = client;
                clientTasks.Add(Task.Run(
                    () => HandleClientAsync(client, sessionId, cancellationToken),
                    CancellationToken.None));
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _listener.Stop();
            foreach (TcpClient client in _clients.Values)
            {
                client.Dispose();
            }
            _clients.Clear();

            try
            {
                await Task.WhenAll(clientTasks);
            }
            catch
            {
                // Client sessions are terminated as part of graceful shutdown.
            }
            _logger.Info("Modbus TCP 从站已停止。");
        }
    }

    private async Task HandleClientAsync(
        TcpClient client,
        int sessionId,
        CancellationToken cancellationToken)
    {
        string session = $"S{sessionId}";
        string remote = client.Client.RemoteEndPoint?.ToString() ?? "unknown";
        _logger.Info($"{session} 客户端连接：{remote}");

        try
        {
            client.NoDelay = true;
            using NetworkStream stream = client.GetStream();
            var splitter = new FrameSplitter();
            byte[] buffer = new byte[4096];

            while (!cancellationToken.IsCancellationRequested)
            {
                int read = await stream.ReadAsync(buffer, cancellationToken);
                if (read == 0)
                {
                    break;
                }

                splitter.Append(buffer.AsSpan(0, read));
                while (splitter.TryReadFrame(out byte[]? frame, out string? discarded))
                {
                    if (!string.IsNullOrWhiteSpace(discarded))
                    {
                        _logger.Warning($"{session} {discarded}");
                    }

                    if (frame is null)
                    {
                        continue;
                    }

                    bool keepConnection = await HandleFrameAsync(
                        stream, frame, session, cancellationToken);
                    if (!keepConnection)
                    {
                        return;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger.Warning($"{session} 会话异常：{ex.Message}");
        }
        finally
        {
            _clients.TryRemove(sessionId, out _);
            client.Dispose();
            _logger.Info($"{session} 客户端断开。");
        }
    }

    private async Task<bool> HandleFrameAsync(
        NetworkStream stream,
        byte[] frame,
        string session,
        CancellationToken cancellationToken)
    {
        MbapHeader header;
        byte[] pdu;
        try
        {
            (header, pdu) = FrameCodec.Decode(frame);
        }
        catch (Exception ex)
        {
            _logger.Warning($"{session} 丢弃畸形帧：{ex.Message}；{FrameLogger.Hex(frame)}");
            return true;
        }

        string summary = Summarize(pdu);
        _logger.Rx(frame, summary);

        if (header.UnitId != _registerMap.UnitId)
        {
            _logger.Warning(
                $"{session} UnitId={header.UnitId} 与配置 {_registerMap.UnitId} 不符，静默忽略。");
            return true;
        }

        int? address = TryGetAddress(pdu);
        FaultDecision fault = _faultInjector.Evaluate(pdu[0], address);
        if (fault.Action == FaultAction.Silent)
        {
            return true;
        }
        if (fault.Action == FaultAction.CloseConnection)
        {
            return false;
        }
        if (fault.Action == FaultAction.Delay)
        {
            await Task.Delay(Math.Max(0, fault.DelayMs), cancellationToken);
        }

        byte[]? pduResponse;
        if (fault.Action == FaultAction.Exception)
        {
            pduResponse = FrameCodec.BuildExceptionPdu(pdu[0], fault.ExceptionCode);
        }
        else
        {
            _registerMap.UpdateDynamicValues();
            pduResponse = ProcessPdu(pdu);
        }

        byte[] response = FrameCodec.Encode(
            header.TransactionId,
            header.UnitId,
            pduResponse);

        if (fault.Action == FaultAction.BadLength)
        {
            ushort broken = BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(4, 2));
            BinaryPrimitives.WriteUInt16BigEndian(
                response.AsSpan(4, 2),
                unchecked((ushort)(broken + 1)));
        }
        else if (fault.Action == FaultAction.InvalidMbap)
        {
            response = BuildInvalidMbap(header.TransactionId, header.UnitId);
        }

        await stream.WriteAsync(response, cancellationToken);
        _logger.Tx(response, SummarizeResponse(pduResponse, fault));
        return true;
    }

    private byte[] ProcessPdu(ReadOnlySpan<byte> pdu)
    {
        byte function = pdu[0];
        switch (function)
        {
            case FunctionCodes.ReadHoldingRegisters:
                return ReadRegisters(pdu, useHolding: true);
            case FunctionCodes.ReadInputRegisters:
                return ReadRegisters(pdu, useHolding: false);
            case FunctionCodes.WriteSingleRegister:
                return WriteSingle(pdu);
            case FunctionCodes.WriteMultipleRegisters:
                return WriteMultiple(pdu);
            default:
                return FrameCodec.BuildExceptionPdu(function, ExceptionCodes.IllegalFunction);
        }
    }

    private byte[] ReadRegisters(ReadOnlySpan<byte> pdu, bool useHolding)
    {
        if (pdu.Length != 5)
        {
            return FrameCodec.BuildExceptionPdu(pdu[0], ExceptionCodes.IllegalDataValue);
        }

        int address = BinaryPrimitives.ReadUInt16BigEndian(pdu.Slice(1, 2));
        int count = BinaryPrimitives.ReadUInt16BigEndian(pdu.Slice(3, 2));
        if (count is < 1 or > 125)
        {
            return FrameCodec.BuildExceptionPdu(pdu[0], ExceptionCodes.IllegalDataValue);
        }

        bool success = useHolding
            ? _registerMap.TryReadHolding(address, count, out ushort[] values)
            : _registerMap.TryReadInput(address, count, out values);
        if (!success)
        {
            return FrameCodec.BuildExceptionPdu(pdu[0], ExceptionCodes.IllegalDataAddress);
        }

        var response = new byte[2 + values.Length * 2];
        response[0] = pdu[0];
        response[1] = checked((byte)(values.Length * 2));
        for (int i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(
                response.AsSpan(2 + i * 2, 2),
                values[i]);
        }
        return response;
    }

    private byte[] WriteSingle(ReadOnlySpan<byte> pdu)
    {
        if (pdu.Length != 5)
        {
            return FrameCodec.BuildExceptionPdu(pdu[0], ExceptionCodes.IllegalDataValue);
        }

        int address = BinaryPrimitives.ReadUInt16BigEndian(pdu.Slice(1, 2));
        ushort value = BinaryPrimitives.ReadUInt16BigEndian(pdu.Slice(3, 2));
        if (!_registerMap.TryWriteHolding(address, [value]))
        {
            return FrameCodec.BuildExceptionPdu(pdu[0], ExceptionCodes.IllegalDataAddress);
        }

        return pdu.ToArray();
    }

    private byte[] WriteMultiple(ReadOnlySpan<byte> pdu)
    {
        if (pdu.Length < 6)
        {
            return FrameCodec.BuildExceptionPdu(pdu[0], ExceptionCodes.IllegalDataValue);
        }

        int address = BinaryPrimitives.ReadUInt16BigEndian(pdu.Slice(1, 2));
        int quantity = BinaryPrimitives.ReadUInt16BigEndian(pdu.Slice(3, 2));
        int byteCount = pdu[5];
        if (quantity is < 1 or > 123 || byteCount != quantity * 2)
        {
            return FrameCodec.BuildExceptionPdu(pdu[0], ExceptionCodes.IllegalDataValue);
        }
        if (pdu.Length != 6 + byteCount)
        {
            return FrameCodec.BuildExceptionPdu(pdu[0], ExceptionCodes.IllegalDataValue);
        }

        var values = new ushort[quantity];
        for (int i = 0; i < quantity; i++)
        {
            values[i] = BinaryPrimitives.ReadUInt16BigEndian(
                pdu.Slice(6 + i * 2, 2));
        }

        if (!_registerMap.TryWriteHolding(address, values))
        {
            return FrameCodec.BuildExceptionPdu(pdu[0], ExceptionCodes.IllegalDataAddress);
        }

        var response = new byte[5];
        response[0] = pdu[0];
        pdu.Slice(1, 4).CopyTo(response.AsSpan(1));
        return response;
    }

    private static int? TryGetAddress(ReadOnlySpan<byte> pdu)
    {
        if (pdu.Length < 3)
        {
            return null;
        }

        return BinaryPrimitives.ReadUInt16BigEndian(pdu.Slice(1, 2));
    }

    private static string Summarize(ReadOnlySpan<byte> pdu)
    {
        if (pdu.Length == 0)
        {
            return "空 PDU";
        }

        byte function = pdu[0];
        string baseText = FunctionCodes.Name(function);
        if (pdu.Length >= 5 && function is 3 or 4 or 6 or 16)
        {
            int address = BinaryPrimitives.ReadUInt16BigEndian(pdu.Slice(1, 2));
            int quantity = function == 6 ? 1 : BinaryPrimitives.ReadUInt16BigEndian(pdu.Slice(3, 2));
            return $"{baseText}, address={address}, quantity={quantity}";
        }
        return baseText;
    }

    private static string SummarizeResponse(
        ReadOnlySpan<byte> pdu,
        FaultDecision fault)
    {
        if (fault.Action != FaultAction.None &&
            fault.Action is not (FaultAction.Delay or FaultAction.BadLength or FaultAction.InvalidMbap))
        {
            return $"fault={fault.Action}";
        }
        if (pdu.Length >= 2 && (pdu[0] & 0x80) != 0)
        {
            return $"{FunctionCodes.Name((byte)(pdu[0] & 0x7F))}, " +
                   $"exception={ExceptionCodes.Name(pdu[1])}";
        }
        if (fault.Action != FaultAction.None)
        {
            return $"fault={fault.Action}";
        }
        return Summarize(pdu);
    }

    private static byte[] BuildInvalidMbap(ushort transactionId, byte unitId)
    {
        var frame = new byte[9];
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(0, 2), transactionId);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(2, 2), 1);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(4, 2), 3);
        frame[6] = unitId;
        frame[7] = 0x83;
        frame[8] = ExceptionCodes.SlaveDeviceFailure;
        return frame;
    }
}
