namespace ModbusTool.Protocol;

public static class RtuFrameCodec
{
    public static byte[] Encode(byte unitId, ReadOnlySpan<byte> pdu)
    {
        if (pdu.Length is < 1 or > 253)
        {
            throw new ArgumentOutOfRangeException(nameof(pdu), "RTU PDU must be 1..253 bytes.");
        }

        var frame = new byte[1 + pdu.Length + 2];
        frame[0] = unitId;
        pdu.CopyTo(frame.AsSpan(1));
        ushort crc = Crc16.Compute(frame.AsSpan(0, frame.Length - 2));
        frame[^2] = (byte)(crc & 0xFF);
        frame[^1] = (byte)(crc >> 8);
        return frame;
    }

    public static bool TryDecode(
        ReadOnlySpan<byte> frame,
        out byte unitId,
        out byte[]? pdu,
        out string? error)
    {
        unitId = 0;
        pdu = null;
        error = null;

        if (frame.Length < 4)
        {
            error = "RTU 帧长度至少为 4 字节。";
            return false;
        }

        ushort expected = Crc16.Compute(frame[..^2]);
        ushort actual = (ushort)(frame[^2] | (frame[^1] << 8));
        if (expected != actual)
        {
            error = $"CRC16 校验失败，expected=0x{expected:X4}, actual=0x{actual:X4}。";
            return false;
        }

        unitId = frame[0];
        pdu = frame.Slice(1, frame.Length - 3).ToArray();
        return true;
    }
}
