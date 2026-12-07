using System.Buffers.Binary;

namespace ModbusTool.Protocol;

public readonly record struct MbapHeader(
    ushort TransactionId,
    ushort ProtocolId,
    ushort Length,
    byte UnitId)
{
    public const int HeaderLength = 7;
    public const ushort ModbusProtocolId = 0;
    public const ushort MaximumLength = 254;

    public static MbapHeader Parse(ReadOnlySpan<byte> buffer)
    {
        if (buffer.Length < HeaderLength)
        {
            throw new ArgumentException("MBAP header requires at least 7 bytes.", nameof(buffer));
        }

        return new MbapHeader(
            BinaryPrimitives.ReadUInt16BigEndian(buffer[..2]),
            BinaryPrimitives.ReadUInt16BigEndian(buffer.Slice(2, 2)),
            BinaryPrimitives.ReadUInt16BigEndian(buffer.Slice(4, 2)),
            buffer[6]);
    }

    public byte[] Encode(int pduLength)
    {
        ushort expected = checked((ushort)(1 + pduLength));
        if (Length != expected)
        {
            throw new InvalidOperationException(
                $"MBAP Length 必须等于 1 + PDU.Length。Length={Length}, PDU.Length={pduLength}。");
        }

        var bytes = new byte[HeaderLength];
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(0, 2), TransactionId);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2, 2), ProtocolId);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(4, 2), Length);
        bytes[6] = UnitId;
        return bytes;
    }

    public static MbapHeader ForPdu(ushort transactionId, byte unitId, int pduLength)
    {
        if (pduLength is < 1 or > 253)
        {
            throw new ArgumentOutOfRangeException(nameof(pduLength), "PDU length must be 1..253 bytes.");
        }

        return new MbapHeader(
            transactionId,
            ModbusProtocolId,
            checked((ushort)(1 + pduLength)),
            unitId);
    }
}
