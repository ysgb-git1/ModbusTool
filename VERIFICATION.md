# 验证记录

验证日期：2026-12-03

构建环境：Windows、.NET SDK 10.0.402

## 自动测试

```text
dotnet build ModbusTool.slnx --no-restore -warnaserror
```

结果：

```text
生成成功
0 个警告
0 个错误
```

```text
dotnet run --project .\tests\ModbusTool.Tests\ModbusTool.Tests.csproj
```

结果：

```text
PASS MBAP lengths and 9-byte exception frame
PASS FrameSplitter full/half/sticky/malformed
PASS Four 32-bit word orders
PASS Holding and Input are independent
PASS RTU CRC and corrupted frame
PASS Fault rule matching
PASS TCP server/client end-to-end
RESULT passed=7 failed=0
```

## 手工与进程级验证

服务端：

```powershell
dotnet .\src\ModbusTool\bin\Debug\net10.0\ModbusTool.dll serve `
  --port 15020 --config .\config\registers.json
```

| 场景 | 命令 | 预期 | 实际结果 |
|---|---|---|---|
| 正常 FC03 | `read --function 03 --address 0 --count 1` | 返回 Holding 0 的初值 | `FC03 address=0 count=1: [100]` |
| 正常 FC04 | `read --function 04 --address 0 --count 1` | 返回 Input 0 的初值 | `FC04 address=0 count=1: [7]` |
| FC06 写入 | `write --address 0 --value 250` | 返回成功 | `FC06 address=0 value=250: OK` |
| FC06 后回读 | `read --function 03 --address 0 --count 1` | Holding 变成 250 | `FC03 address=0 count=1: [250]` |
| FC04 不受写入影响 | `read --function 04 --address 0 --count 1` | Input 仍为 7 | `[7]`，与 Holding 独立 |
| FC16 多写 | `write-many --address 30 --values 1,2,3` | 返回成功 | `FC16 address=30 values=[1, 2, 3]: OK` |
| FC16 后回读 | `read --address 30 --count 3` | 返回 1,2,3 | `FC03 address=30 count=3: [1, 2, 3]` |
| 非法地址 | FC03 从地址 65535 读 2 个 | 异常码 02 | `83 02; Illegal Data Address` |
| 不支持功能码 | `raw --pdu "08 00 00"` | 异常码 01 | `88 01; Illegal Function` |
| 参数值非法 | FC16 的 Byte Count 与 Quantity 不一致 | 异常码 03 | 自动测试断言通过 |

## 故障注入验证

| 场景 | 故障文件 | 客户端参数 | 实际结果 |
|---|---|---|---|
| 延迟响应 | `fault-delay.json`，延迟 1200 ms | timeout 200 ms | `ERROR: The operation was canceled.` |
| 静默不回复 | `fault-silent.json` | timeout 200 ms | `ERROR: The operation was canceled.` |
| 主动断线 | `fault-close.json` | timeout 800 ms | `ERROR: 服务端关闭了连接。` |
| 指定异常码 | `fault-exception.json` | timeout 800 ms | `83 02; Illegal Data Address` |
| 错误 Length | `fault-bad-length.json` | timeout 200 ms | 分帧等待超时：`The operation was canceled.` |
| 非法 MBAP | `fault-invalid-mbap.json` | timeout 200 ms | 非法报文被丢弃：`The operation was canceled.` |

## 帧字节证据

FC03 单寄存器读取：

```text
TX 00 01 00 00 00 06 01 03 00 00 00 01
RX 00 01 00 00 00 05 01 03 02 00 64
```

FC04 单寄存器读取：

```text
TX 00 01 00 00 00 06 01 04 00 00 00 01
RX 00 01 00 00 00 05 01 04 02 00 07
```

FC06 写入：

```text
TX 00 01 00 00 00 06 01 06 00 00 00 FA
RX 00 01 00 00 00 06 01 06 00 00 00 FA
```

FC16 写入 3 个寄存器：

```text
TX 00 01 00 00 00 0D 01 10 00 1E 00 03 06 00 01 00 02 00 03
RX 00 01 00 00 00 06 01 10 00 1E 00 03
```

非法地址异常：

```text
TX 00 01 00 00 00 06 01 03 FF FF 00 02
RX 00 01 00 00 00 03 01 83 02
```

## 当前限制

- 未进行 Wireshark 抓包截图。
- 未实现并发在途请求表；客户端为顺序请求。
- 未实现 Modbus RTU/SerialPort 实际串口通信。
- RTU 仅完成帧编解码和 CRC16 自动测试，未验证 RS485 半双工时序。
