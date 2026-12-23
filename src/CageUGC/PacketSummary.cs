using System.Buffers.Binary;

namespace CageUGC;

internal static class PacketSummary
{
    internal static object Read(string path, CancellationToken stop)
    {
        using var file = File.OpenRead(path);
        Span<byte> header = stackalloc byte[24];
        file.ReadExactly(header[..4]);
        file.Position = 0;
        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(header);
        bool pcapNg = magic == 0x0a0d0d0a;
        bool big = magic is 0xd4c3b2a1 or 0x4d3cb2a1;
        if (!pcapNg && !big && magic is not (0xa1b2c3d4 or 0xa1b23c4d))
            throw new CageException("CG702", "文件头不是 PCAP 或 PCAPNG。");
        int interfaces = 0;
        int packets = 0;
        long capturedBytes = 0;
        var sizes = new uint[3];
        if (!pcapNg) { file.ReadExactly(header); interfaces = 1; }
        int records = 0;
        while (file.Position < file.Length && records < 200_000)
        {
            if ((records++ & 127) == 0) stop.ThrowIfCancellationRequested();
            long start = file.Position;
            uint? bytes = null;
            uint captured = 0;
            if (pcapNg)
            {
                file.ReadExactly(header[..12]);
                if (BinaryPrimitives.ReadUInt32LittleEndian(header) == 0x0a0d0d0a)
                {
                    uint order = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
                    if (order is not (0x1a2b3c4d or 0x4d3c2b1a))
                        throw new CageException("CG702", "PCAPNG 字节顺序标记无效。");
                    big = order == 0x4d3c2b1a;
                }
                uint type = Number(header, big);
                uint size = Number(header[4..], big);
                if (size < 12 || (size & 3) != 0 || size > file.Length - start)
                    throw new CageException("CG702", "PCAPNG 块长度无效或文件不完整。");
                if (type == 1) interfaces++;
                if (type == 3 && size >= 16)
                {
                    bytes = Number(header[8..], big);
                    captured = Math.Min(bytes.Value, size - 16);
                }
                if (type is 2 or 6 && size >= 32)
                {
                    file.ReadExactly(header[..16]);
                    captured = Number(header[8..], big);
                    bytes = Number(header[12..], big);
                    if (captured > size - 32 || captured > bytes.Value)
                        throw new CageException("CG702", "PCAPNG 数据包长度无效。");
                }
                file.Position = start + size - 4;
                file.ReadExactly(header[..4]);
                if (Number(header, big) != size) throw new CageException("CG702", "PCAPNG 块尾长度不一致。");
            }
            else
            {
                file.ReadExactly(header[..16]);
                captured = Number(header[8..], big);
                bytes = Number(header[12..], big);
                if (captured > file.Length - file.Position || captured > bytes.Value)
                    throw new CageException("CG702", "PCAP 数据包长度无效。");
                file.Position += captured;
            }
            if (bytes is not uint wire) continue;
            packets++;
            capturedBytes += captured;
            sizes[wire <= 128 ? 0 : wire <= 1024 ? 1 : 2]++;
        }
        return new { format = pcapNg ? "pcapng" : "pcap", interfaces, packets, capturedBytes,
            sizes = new { upTo128 = sizes[0], upTo1024 = sizes[1], over1024 = sizes[2] }, limited = file.Position < file.Length };
    }

    private static uint Number(ReadOnlySpan<byte> bytes, bool big) => big ?
        BinaryPrimitives.ReadUInt32BigEndian(bytes) : BinaryPrimitives.ReadUInt32LittleEndian(bytes);
}
