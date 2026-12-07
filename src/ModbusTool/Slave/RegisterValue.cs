using System.Buffers.Binary;

namespace ModbusTool.Slave;

public static class RegisterValue
{
    public static int GetRegisterCount(string type) => Normalize(type) switch
    {
        "uint16" or "int16" => 1,
        "uint32" or "int32" or "float32" => 2,
        _ => throw new ArgumentOutOfRangeException(nameof(type), $"不支持的数据类型: {type}")
    };

    public static ushort[] Encode(
        double value,
        string type,
        string wordOrder = "ABCD")
    {
        switch (Normalize(type))
        {
            case "uint16":
                return [unchecked((ushort)(long)Math.Round(value))];
            case "int16":
                return [unchecked((ushort)(short)(long)Math.Round(value))];
            case "uint32":
                return EncodeUInt32(unchecked((uint)(long)Math.Round(value)), wordOrder);
            case "int32":
                return EncodeUInt32(unchecked((uint)(int)(long)Math.Round(value)), wordOrder);
            case "float32":
                return EncodeUInt32(BitConverter.SingleToUInt32Bits((float)value), wordOrder);
            default:
                throw new ArgumentOutOfRangeException(nameof(type));
        }
    }

    public static double Decode(
        ReadOnlySpan<ushort> registers,
        string type,
        string wordOrder = "ABCD")
    {
        switch (Normalize(type))
        {
            case "uint16":
                EnsureCount(registers, 1);
                return registers[0];
            case "int16":
                EnsureCount(registers, 1);
                return unchecked((short)registers[0]);
            case "uint32":
                EnsureCount(registers, 2);
                return DecodeUInt32(registers[0], registers[1], wordOrder);
            case "int32":
                EnsureCount(registers, 2);
                return unchecked((int)DecodeUInt32(registers[0], registers[1], wordOrder));
            case "float32":
                EnsureCount(registers, 2);
                return BitConverter.UInt32BitsToSingle(
                    DecodeUInt32(registers[0], registers[1], wordOrder));
            default:
                throw new ArgumentOutOfRangeException(nameof(type));
        }
    }

    private static ushort[] EncodeUInt32(uint bits, string wordOrder)
    {
        Span<byte> canonical = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(canonical, bits);
        Span<byte> wire = stackalloc byte[4];
        string order = NormalizeWordOrder(wordOrder);

        switch (order)
        {
            case "ABCD":
                canonical.CopyTo(wire);
                break;
            case "CDAB":
                wire[0] = canonical[2];
                wire[1] = canonical[3];
                wire[2] = canonical[0];
                wire[3] = canonical[1];
                break;
            case "BADC":
                wire[0] = canonical[1];
                wire[1] = canonical[0];
                wire[2] = canonical[3];
                wire[3] = canonical[2];
                break;
            case "DCBA":
                wire[0] = canonical[3];
                wire[1] = canonical[2];
                wire[2] = canonical[1];
                wire[3] = canonical[0];
                break;
        }

        return
        [
            BinaryPrimitives.ReadUInt16BigEndian(wire[..2]),
            BinaryPrimitives.ReadUInt16BigEndian(wire.Slice(2, 2))
        ];
    }

    private static uint DecodeUInt32(
        ushort first,
        ushort second,
        string wordOrder)
    {
        Span<byte> wire = stackalloc byte[4];
        BinaryPrimitives.WriteUInt16BigEndian(wire[..2], first);
        BinaryPrimitives.WriteUInt16BigEndian(wire.Slice(2, 2), second);
        Span<byte> canonical = stackalloc byte[4];

        switch (NormalizeWordOrder(wordOrder))
        {
            case "ABCD":
                wire.CopyTo(canonical);
                break;
            case "CDAB":
                canonical[0] = wire[2];
                canonical[1] = wire[3];
                canonical[2] = wire[0];
                canonical[3] = wire[1];
                break;
            case "BADC":
                canonical[0] = wire[1];
                canonical[1] = wire[0];
                canonical[2] = wire[3];
                canonical[3] = wire[2];
                break;
            case "DCBA":
                canonical[0] = wire[3];
                canonical[1] = wire[2];
                canonical[2] = wire[1];
                canonical[3] = wire[0];
                break;
        }

        return BinaryPrimitives.ReadUInt32BigEndian(canonical);
    }

    private static string Normalize(string value) =>
        value.Trim().ToLowerInvariant();

    private static string NormalizeWordOrder(string value)
    {
        string normalized = value.Trim().ToUpperInvariant();
        return normalized is "ABCD" or "CDAB" or "BADC" or "DCBA"
            ? normalized
            : throw new ArgumentOutOfRangeException(nameof(value), $"不支持的字序: {value}");
    }

    private static void EnsureCount(ReadOnlySpan<ushort> registers, int count)
    {
        if (registers.Length < count)
        {
            throw new ArgumentException($"需要至少 {count} 个寄存器。", nameof(registers));
        }
    }
}
