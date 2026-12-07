using System.Buffers.Binary;
using System.Net.Sockets;
using ModbusTool.Logging;
using ModbusTool.Protocol;

namespace ModbusTool.Master;

public sealed class ModbusTcpClient : IAsyncDisposable
{
    private readonly string _host;
    private readonly int _port;
    private readonly int _timeoutMs;
    private readonly int _retryCount;
    private readonly FrameLogger _logger;
    private readonly FrameSplitter _splitter = new();
    private TcpClient? _client;
    private NetworkStream? _stream;
    private ushort _nextTransactionId = 1;

    public ModbusTcpClient(
        string host,
        int port,
        int timeoutMs = 1000,
        int retryCount = 0,
        FrameLogger? logger = null)
    {
        _host = host;
        _port = port;
        _timeoutMs = timeoutMs;
        _retryCount = retryCount;
        _logger = logger ?? new FrameLogger("client", writeFile: false);
    }

    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        _client = new TcpClient { NoDelay = true };
        await _client.ConnectAsync(_host, _port, cancellationToken);
        _stream = _client.GetStream();
        _splitter.Clear();
    }

    public async Task<ushort[]> ReadRegistersAsync(
        byte unitId,
        byte function,
        ushort address,
        ushort count,
        CancellationToken cancellationToken = default)
    {
        if (function is not (FunctionCodes.ReadHoldingRegisters or FunctionCodes.ReadInputRegisters))
        {
            throw new ArgumentOutOfRangeException(nameof(function), "只支持 03 或 04。");
        }
        if (count is < 1 or > 125)
        {
            throw new ArgumentOutOfRangeException(nameof(count), "读取数量必须在 1..125。");
        }

        var pdu = new byte[5];
        pdu[0] = function;
        BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(1, 2), address);
        BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(3, 2), count);
        byte[] response = await SendPduWithRetryAsync(
            unitId, pdu, cancellationToken);

        if (response.Length < 2 || response[1] != count * 2)
        {
            throw new InvalidDataException(
                $"响应字节数异常，expected={count * 2}, actual={response.ElementAtOrDefault(1)}。");
        }
        if (response.Length != 2 + count * 2)
        {
            throw new InvalidDataException("响应寄存器数量与 Byte Count 不一致。");
        }

        var values = new ushort[count];
        for (int i = 0; i < count; i++)
        {
            values[i] = BinaryPrimitives.ReadUInt16BigEndian(
                response.AsSpan(2 + i * 2, 2));
        }
        return values;
    }

    public async Task WriteSingleRegisterAsync(
        byte unitId,
        ushort address,
        ushort value,
        CancellationToken cancellationToken = default)
    {
        var pdu = new byte[5];
        pdu[0] = FunctionCodes.WriteSingleRegister;
        BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(1, 2), address);
        BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(3, 2), value);
        await SendPduWithRetryAsync(unitId, pdu, cancellationToken);
    }

    public async Task WriteMultipleRegistersAsync(
        byte unitId,
        ushort address,
        IReadOnlyList<ushort> values,
        CancellationToken cancellationToken = default)
    {
        if (values.Count is < 1 or > 123)
        {
            throw new ArgumentOutOfRangeException(nameof(values), "写入数量必须在 1..123。");
        }

        var pdu = new byte[6 + values.Count * 2];
        pdu[0] = FunctionCodes.WriteMultipleRegisters;
        BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(1, 2), address);
        BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(3, 2), (ushort)values.Count);
        pdu[5] = (byte)(values.Count * 2);
        for (int i = 0; i < values.Count; i++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(6 + i * 2, 2), values[i]);
        }

        await SendPduWithRetryAsync(unitId, pdu, cancellationToken);
    }

    public Task<byte[]> SendRawPduAsync(
        byte unitId,
        byte[] pdu,
        CancellationToken cancellationToken = default)
    {
        if (pdu.Length is < 1 or > 253)
        {
            throw new ArgumentOutOfRangeException(nameof(pdu), "PDU 长度必须在 1..253。");
        }
        return SendPduWithRetryAsync(unitId, pdu, cancellationToken);
    }

    private async Task<byte[]> SendPduWithRetryAsync(
        byte unitId,
        byte[] pdu,
        CancellationToken cancellationToken)
    {
        Exception? last = null;
        for (int attempt = 0; attempt <= _retryCount; attempt++)
        {
            try
            {
                return await SendPduOnceAsync(unitId, pdu, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (attempt < _retryCount)
            {
                last = ex;
                _logger.Warning($"请求失败，准备第 {attempt + 1} 次重试：{ex.Message}");
            }
        }

        throw last ?? new InvalidOperationException("请求失败。");
    }

    private async Task<byte[]> SendPduOnceAsync(
        byte unitId,
        byte[] pdu,
        CancellationToken cancellationToken)
    {
        if (_stream is null)
        {
            throw new InvalidOperationException("尚未连接服务端。");
        }

        ushort transactionId = _nextTransactionId++;
        byte[] frame = FrameCodec.Encode(transactionId, unitId, pdu);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_timeoutMs);

        _logger.Tx(frame, $"request tid=0x{transactionId:X4}");
        await _stream.WriteAsync(frame, timeoutCts.Token);

        byte[] buffer = new byte[4096];
        while (true)
        {
            while (_splitter.TryReadFrame(out byte[]? response, out string? discarded))
            {
                if (!string.IsNullOrWhiteSpace(discarded))
                {
                    _logger.Warning(discarded);
                }
                if (response is null)
                {
                    continue;
                }

                MbapHeader header;
                byte[] responsePdu;
                try
                {
                    (header, responsePdu) = FrameCodec.Decode(response);
                }
                catch (Exception ex)
                {
                    _logger.Warning($"丢弃无效响应：{ex.Message}");
                    continue;
                }

                _logger.Rx(
                    response,
                    $"response tid=0x{header.TransactionId:X4}, " +
                    FunctionCodes.Name(responsePdu[0]));

                if (header.TransactionId != transactionId)
                {
                    _logger.Warning("Transaction ID 不匹配，继续等待当前请求响应。");
                    continue;
                }

                if ((responsePdu[0] & 0x80) != 0)
                {
                    byte function = (byte)(responsePdu[0] & 0x7F);
                    byte exception = responsePdu.Length > 1
                        ? responsePdu[1]
                        : (byte)0;
                    throw new ModbusException(function, exception);
                }

                return responsePdu;
            }

            int read = await _stream.ReadAsync(buffer, timeoutCts.Token);
            if (read == 0)
            {
                throw new IOException("服务端关闭了连接。");
            }
            _splitter.Append(buffer.AsSpan(0, read));
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_stream is not null)
        {
            await _stream.DisposeAsync();
        }
        _client?.Dispose();
    }
}

public sealed class ModbusException : Exception
{
    public ModbusException(byte function, byte exceptionCode)
        : base(
            $"Modbus 异常：function=0x{function:X2}, " +
            $"code=0x{exceptionCode:X2} {ExceptionCodes.Name(exceptionCode)}")
    {
        Function = function;
        ExceptionCode = exceptionCode;
    }

    public byte Function { get; }
    public byte ExceptionCode { get; }
}
