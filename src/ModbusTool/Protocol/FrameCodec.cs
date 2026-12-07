namespace ModbusTool.Protocol;

public static class FrameCodec
{
    public static byte[] Encode(
        ushort transactionId,
        byte unitId,
        ReadOnlySpan<byte> pdu)
    {
        var header = MbapHeader.ForPdu(transactionId, unitId, pdu.Length);
        var frame = new byte[MbapHeader.HeaderLength + pdu.Length];
        header.Encode(pdu.Length).CopyTo(frame, 0);
        pdu.CopyTo(frame.AsSpan(MbapHeader.HeaderLength));
        return frame;
    }

    public static (MbapHeader Header, byte[] Pdu) Decode(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < MbapHeader.HeaderLength + 1)
        {
            throw new InvalidDataException("Modbus TCP frame is too short.");
        }

        var header = MbapHeader.Parse(frame);
        if (header.ProtocolId != MbapHeader.ModbusProtocolId)
        {
            throw new InvalidDataException(
                $"Unsupported MBAP Protocol Id 0x{header.ProtocolId:X4}.");
        }

        if (header.Length != frame.Length - 6)
        {
            throw new InvalidDataException(
                $"MBAP Length mismatch. Length={header.Length}, actual={frame.Length - 6}.");
        }

        int pduLength = header.Length - 1;
        if (pduLength < 1)
        {
            throw new InvalidDataException("PDU cannot be empty.");
        }

        return (header, frame.Slice(MbapHeader.HeaderLength, pduLength).ToArray());
    }

    public static byte[] BuildExceptionPdu(byte function, byte exceptionCode) =>
        [(byte)(function | 0x80), exceptionCode];
}
