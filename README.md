# Modbus TCP 协议分析与从站仿真工具

这是一个无 UI、无第三方 Modbus 库的 .NET 10 控制台工具。主程序同时提供：

- 手写 MBAP/PDU 编解码。
- TCP 字节流分帧器。
- Modbus TCP 从站。
- Modbus TCP 顺序请求客户端。
- 配置驱动的故障注入。
- Holding Register 与 Input Register 独立数据区。
- 32 位整数、Float32 和四种字序。
- RTU 帧编解码和 CRC16 帧级校验。

用途：为 `IndustrialMonitor` 一类上位机项目提供可控设备端、异常响应和通信回归测试环境。

## 支持范围

| 数据区 | 功能码 | 读/写 |
|---|---|---|
| Holding Register | 03 | 读 |
| Input Register | 04 | 读 |
| Holding Register | 06、16 | 写单/写多 |

Holding 与 Input 分开存储。写 Holding 不会改变 Input。

本版本不包含线圈、串口和 RS485，也不声称完成真实 RTU 硬件链路。RTU 仅实现帧格式与 CRC16，能做纯内存帧级测试。

## 项目结构

```text
src/ModbusTool/
├─ Program.cs
├─ Protocol/
│  ├─ MbapHeader.cs
│  ├─ FrameCodec.cs
│  ├─ FrameSplitter.cs
│  ├─ FunctionCodes.cs
│  ├─ Crc16.cs
│  └─ RtuFrameCodec.cs
├─ Slave/
│  ├─ ModbusSlaveServer.cs
│  ├─ RegisterMap.cs
│  ├─ RegisterValue.cs
│  └─ FaultInjector.cs
├─ Master/
│  └─ ModbusTcpClient.cs
├─ Config/
│  ├─ SlaveConfig.cs
│  └─ ConfigLoader.cs
└─ Logging/
   └─ FrameLogger.cs

tests/ModbusTool.Tests/
└─ Program.cs
```

## 构建

```powershell
dotnet restore .\ModbusTool.slnx
dotnet build .\ModbusTool.slnx -warnaserror
```

## 测试

当前测试项目是不依赖 NuGet 的控制台测试运行器，便于在离线环境直接执行：

```powershell
dotnet run --project .\tests\ModbusTool.Tests\ModbusTool.Tests.csproj
```

当前自动测试覆盖：

1. MBAP 编解码与 Length 自检。
2. FC03 请求 12 字节、异常帧 9 字节。
3. TCP 分帧器的完整帧、半包、粘包和无效前缀重同步。
4. Float32/Int32 的 ABCD、CDAB、BADC、DCBA 字序。
5. Holding 与 Input 独立存储。
6. Crc16 与 RTU 帧解码。
7. 故障规则匹配。
8. 本地 TCP 主从端到端读写与异常码。

## 启动从站

```powershell
dotnet .\src\ModbusTool\bin\Debug\net10.0\ModbusTool.dll serve `
  --port 1502 `
  --config .\config\registers.json
```

带故障配置：

```powershell
dotnet .\src\ModbusTool\bin\Debug\net10.0\ModbusTool.dll serve `
  --port 1502 `
  --config .\config\registers.json `
  --fault .\config\fault-delay.json
```

## 客户端命令

读 Holding Register：

```powershell
dotnet .\src\ModbusTool\bin\Debug\net10.0\ModbusTool.dll read `
  --host 127.0.0.1 --port 1502 --slave 1 `
  --function 03 --address 0 --count 4
```

读 Input Register：

```powershell
dotnet .\src\ModbusTool\bin\Debug\net10.0\ModbusTool.dll read `
  --host 127.0.0.1 --port 1502 --slave 1 `
  --function 04 --address 0 --count 2
```

写单个寄存器：

```powershell
dotnet .\src\ModbusTool\bin\Debug\net10.0\ModbusTool.dll write `
  --host 127.0.0.1 --port 1502 --slave 1 `
  --address 0 --value 250
```

写多个寄存器：

```powershell
dotnet .\src\ModbusTool\bin\Debug\net10.0\ModbusTool.dll write-many `
  --host 127.0.0.1 --port 1502 --slave 1 `
  --address 30 --values 1,2,3
```

发送任意 PDU：

```powershell
dotnet .\src\ModbusTool\bin\Debug\net10.0\ModbusTool.dll raw `
  --host 127.0.0.1 --port 1502 --slave 1 --pdu "08 00 00"
```

客户端支持：

```text
--timeout-ms 1000
--retry 0
```

## 寄存器配置

示例见 [config/registers.json](config/registers.json)。

| 字段 | 含义 |
|---|---|
| `unitId` | 从站单元 ID |
| `holdingRegisters` | Holding 数据区定义 |
| `inputRegisters` | Input 数据区定义 |
| `address` | 0 基协议地址 |
| `type` | `uint16`、`int16`、`uint32`、`int32`、`float32` |
| `wordOrder` | `ABCD`、`CDAB`、`BADC`、`DCBA` |
| `value` | 初始值 |
| `mode` | `fixed`、`increment`、`sine` |
| `step` | 递增步长 |
| `amplitude` | 正弦幅值 |
| `offset` | 正弦偏移 |
| `periodMs` | 正弦周期，单位毫秒 |

32 位值占用两个连续寄存器。配置加载时会检查地址越界和同区重叠。

## 故障配置

示例见 [config/fault-example.json](config/fault-example.json)。

| 动作 | 行为 | 主站侧典型表现 |
|---|---|---|
| `delay` | 延迟指定毫秒后正常回复 | 请求超时或高延迟 |
| `silent` | 保持连接但不回复 | 读取超时 |
| `closeConnection` | 收到请求后关闭连接 | 连接被关闭 |
| `exception` | 返回指定标准异常码 | 收到 ModbusException |
| `badLength` | 返回 Length 字段错误的响应 | 分帧器等待更多字节并超时 |
| `invalidMbap` | 返回 Protocol ID 非 0 的报文 | 报文被丢弃并超时 |

匹配字段：

| 字段 | 含义 |
|---|---|
| `function` | 十六进制功能码，例如 `"03"` |
| `addressFrom` / `addressTo` | 地址范围 |
| `requestIndex` | 从 1 开始的服务端全局请求序号 |

所有故障在服务端进程内生效，不需要第二个注入进程或控制通道。

## 真实日志样例

```text
2026-12-03 22:40:58.008 [TX] [client] 00 01 00 00 00 06 01 03 00 00 00 01 | request tid=0x0001
2026-12-03 22:40:58.021 [RX] [client] 00 01 00 00 00 05 01 03 02 00 64 | response tid=0x0001, 03 Read Holding Registers
FC03 address=0 count=1: [100]
```

异常响应：

```text
TX: 00 01 00 00 00 06 01 03 FF FF 00 02
RX: 00 01 00 00 00 03 01 83 02
ERROR: Modbus 异常：function=0x03, code=0x02 Illegal Data Address
```

异常响应整帧为 9 字节，Length 字段为 3。

## 数据字序

以 Float32 25.6 为例，网络字节按 ABCD 为：

```text
41 CC CC CD
```

不同配置生成的寄存器：

| 字序 | Register 0 | Register 1 |
|---|---:|---:|
| ABCD | 0x41CC | 0xCCCD |
| CDAB | 0xCCCD | 0x41CC |
| BADC | 0xCC41 | 0xCDCC |
| DCBA | 0xCDCC | 0xCC41 |

## RTU 帧级模块

RTU 只用于纯帧编解码，不包含 SerialPort 和 RS485 物理层。

已知帧：

```text
01 03 00 00 00 0A C5 CD
```

该帧已由自动测试验证；修改任一内容字节会导致 CRC16 校验失败。

## 已知边界

- 当前客户端为顺序请求，不实现并发在途请求表。
- 当前功能码仅为 03、04、06、16。
- RTU 仅验证帧和 CRC16，不验证串口、3.5 字符间隔和 RS485 方向控制。
- JSON 配置用于演示；大型寄存器地图可以改为二进制或数据库加载。

完整人工验证结果见 [VERIFICATION.md](VERIFICATION.md)。
