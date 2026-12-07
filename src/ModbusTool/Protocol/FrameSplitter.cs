using System.Buffers.Binary;

namespace ModbusTool.Protocol;

public sealed class FrameSplitter
{
    private readonly List<byte> _buffer = [];

    public int BufferedByteCount => _buffer.Count;

    public void Append(ReadOnlySpan<byte> data)
    {
        foreach (byte value in data)
        {
            _buffer.Add(value);
        }
    }

    public bool TryReadFrame(out byte[]? frame, out string? discardedBytes)
    {
        frame = null;
        discardedBytes = null;

        if (_buffer.Count < MbapHeader.HeaderLength)
        {
            return false;
        }

        for (int offset = 0; offset <= _buffer.Count - MbapHeader.HeaderLength; offset++)
        {
            ushort protocol = BinaryPrimitives.ReadUInt16BigEndian(
                _buffer.GetRange(offset + 2, 2).ToArray());
            if (protocol != MbapHeader.ModbusProtocolId)
            {
                continue;
            }

            ushort length = BinaryPrimitives.ReadUInt16BigEndian(
                _buffer.GetRange(offset + 4, 2).ToArray());
            if (length is < 2 or > MbapHeader.MaximumLength)
            {
                continue;
            }

            int totalLength = 6 + length;
            if (_buffer.Count - offset < totalLength)
            {
                if (offset > 0)
                {
                    discardedBytes = $"丢弃 {offset} 个无效前缀字节";
                    _buffer.RemoveRange(0, offset);
                }
                return false;
            }

            if (offset > 0)
            {
                discardedBytes = $"丢弃 {offset} 个无效前缀字节";
            }

            frame = _buffer.GetRange(offset, totalLength).ToArray();
            _buffer.RemoveRange(0, offset + totalLength);
            return true;
        }

        int keepBytes = Math.Min(_buffer.Count, MbapHeader.HeaderLength - 1);
        int removeCount = _buffer.Count - keepBytes;
        if (removeCount > 0)
        {
            discardedBytes = $"丢弃 {removeCount} 个无法形成 MBAP 头的字节";
            _buffer.RemoveRange(0, removeCount);
        }

        return false;
    }

    public void Clear() => _buffer.Clear();
}
