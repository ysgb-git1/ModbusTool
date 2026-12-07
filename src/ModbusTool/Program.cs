using System.Net;
using ModbusTool.Config;
using ModbusTool.Logging;
using ModbusTool.Master;
using ModbusTool.Protocol;
using ModbusTool.Slave;

Console.OutputEncoding = System.Text.Encoding.UTF8;

if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
{
    PrintHelp();
    return 0;
}

try
{
    return args[0].ToLowerInvariant() switch
    {
        "serve" => await RunServeAsync(args),
        "read" => await RunReadAsync(args),
        "write" => await RunWriteAsync(args),
        "write-many" => await RunWriteManyAsync(args),
        "raw" => await RunRawAsync(args),
        _ => throw new ArgumentException($"未知命令: {args[0]}")
    };
}
catch (Exception ex)
{
    Console.Error.WriteLine($"ERROR: {ex.Message}");
    return 1;
}

static async Task<int> RunServeAsync(string[] args)
{
    string configPath = GetRequired(args, "--config");
    string? faultPath = GetOptional(args, "--fault");
    string ipText = GetOptional(args, "--ip") ?? "127.0.0.1";
    int port = GetInt(args, "--port", 1502);

    SlaveConfig config = ConfigLoader.Load<SlaveConfig>(configPath);
    FaultConfig? fault = faultPath is null
        ? null
        : ConfigLoader.Load<FaultConfig>(faultPath);
    if (!IPAddress.TryParse(ipText, out IPAddress? ipAddress))
    {
        throw new ArgumentException($"无效监听地址: {ipText}");
    }

    using var logger = new FrameLogger("server", writeFile: true, writeConsole: true);
    var server = new ModbusSlaveServer(
        new RegisterMap(config),
        new FaultInjector(fault),
        logger);
    using var cts = new CancellationTokenSource();
    ConsoleCancelEventHandler handler = (_, eventArgs) =>
    {
        eventArgs.Cancel = true;
        cts.Cancel();
    };
    Console.CancelKeyPress += handler;
    try
    {
        await server.RunAsync(ipAddress, port, cts.Token);
    }
    finally
    {
        Console.CancelKeyPress -= handler;
    }
    return 0;
}

static async Task<int> RunReadAsync(string[] args)
{
    await using var client = CreateClient(args);
    await client.ConnectAsync();
    byte function = ParseFunction(GetOptional(args, "--function") ?? "03");
    byte slave = GetByte(args, "--slave", 1);
    ushort address = GetUShort(args, "--address", 0);
    ushort count = GetUShort(args, "--count", 1);
    ushort[] values = await client.ReadRegistersAsync(
        slave, function, address, count);
    Console.WriteLine(
        $"FC{function:X2} address={address} count={count}: " +
        $"[{string.Join(", ", values)}]");
    return 0;
}

static async Task<int> RunWriteAsync(string[] args)
{
    await using var client = CreateClient(args);
    await client.ConnectAsync();
    byte slave = GetByte(args, "--slave", 1);
    ushort address = GetUShort(args, "--address", 0);
    ushort value = GetUShort(args, "--value", 0);
    await client.WriteSingleRegisterAsync(slave, address, value);
    Console.WriteLine($"FC06 address={address} value={value}: OK");
    return 0;
}

static async Task<int> RunWriteManyAsync(string[] args)
{
    string valuesText = GetRequired(args, "--values");
    ushort[] values = valuesText
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(value => ushort.Parse(value))
        .ToArray();
    await using var client = CreateClient(args);
    await client.ConnectAsync();
    byte slave = GetByte(args, "--slave", 1);
    ushort address = GetUShort(args, "--address", 0);
    await client.WriteMultipleRegistersAsync(slave, address, values);
    Console.WriteLine(
        $"FC16 address={address} values=[{string.Join(", ", values)}]: OK");
    return 0;
}

static async Task<int> RunRawAsync(string[] args)
{
    string pduText = GetRequired(args, "--pdu");
    string compact = new(pduText.Where(character => !char.IsWhiteSpace(character) &&
                                                    character is not '-' and not ',').ToArray());
    if (compact.Length % 2 != 0)
    {
        throw new ArgumentException("--pdu 必须是偶数个十六进制字符。");
    }

    byte[] pdu = Convert.FromHexString(compact);
    await using var client = CreateClient(args);
    await client.ConnectAsync();
    byte slave = GetByte(args, "--slave", 1);
    byte[] response = await client.SendRawPduAsync(slave, pdu);
    Console.WriteLine($"raw response PDU: {FrameLogger.Hex(response)}");
    return 0;
}

static ModbusTcpClient CreateClient(string[] args) => new(
    GetOptional(args, "--host") ?? "127.0.0.1",
    GetInt(args, "--port", 1502),
    GetInt(args, "--timeout-ms", 1000),
    GetInt(args, "--retry", 0),
    new FrameLogger("client", writeFile: false, writeConsole: true));

static byte ParseFunction(string value)
{
    string trimmed = value.Trim();
    if (trimmed.Equals("holding", StringComparison.OrdinalIgnoreCase))
    {
        return FunctionCodes.ReadHoldingRegisters;
    }
    if (trimmed.Equals("input", StringComparison.OrdinalIgnoreCase))
    {
        return FunctionCodes.ReadInputRegisters;
    }
    return Convert.ToByte(trimmed, 16);
}

static string GetRequired(string[] args, string name) =>
    GetOptional(args, name) ?? throw new ArgumentException($"缺少参数 {name}");

static string? GetOptional(string[] args, string name)
{
    for (int i = 0; i < args.Length - 1; i++)
    {
        if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase))
        {
            return args[i + 1];
        }
    }
    return null;
}

static int GetInt(string[] args, string name, int defaultValue) =>
    GetOptional(args, name) is { } value ? int.Parse(value) : defaultValue;

static byte GetByte(string[] args, string name, byte defaultValue) =>
    GetOptional(args, name) is { } value ? byte.Parse(value) : defaultValue;

static ushort GetUShort(string[] args, string name, ushort defaultValue) =>
    GetOptional(args, name) is { } value ? ushort.Parse(value) : defaultValue;

static void PrintHelp()
{
    Console.WriteLine(
        """
        Modbus TCP 协议分析与从站仿真工具

        serve:
          ModbusTool serve --port 1502 --config config/registers.json [--fault config/fault.json]

        read FC03/FC04:
          ModbusTool read --host 127.0.0.1 --port 1502 --slave 1 --function 03 --address 0 --count 4

        write FC06:
          ModbusTool write --host 127.0.0.1 --port 1502 --slave 1 --address 10 --value 1600

        write multiple FC16:
          ModbusTool write-many --host 127.0.0.1 --port 1502 --slave 1 --address 20 --values 1,2,3

        raw PDU:
          ModbusTool raw --host 127.0.0.1 --port 1502 --slave 1 --pdu "08 00 00"

        options:
          --timeout-ms 1000
          --retry 0
        """);
}
