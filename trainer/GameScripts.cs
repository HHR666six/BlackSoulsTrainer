using System.IO.Compression;
using System.Text;

namespace BlackSoulsTrainer;

internal static class GameScripts
{
    internal static void PrepareArchive(string original, string destination, string script)
    {
        File.Copy(original, destination);
        using var file = File.Open(destination, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using var reader = new BinaryReader(file, Encoding.UTF8, leaveOpen: true);
        using var writer = new BinaryWriter(file, Encoding.UTF8, leaveOpen: true);
        if (!reader.ReadBytes(8).SequenceEqual("RGSSAD\0\u0003"u8.ToArray()))
            throw new InvalidDataException("游戏资源包格式不兼容");
        uint key = unchecked(reader.ReadUInt32() * 9 + 3);
        while (true)
        {
            long entry = file.Position;
            uint offset = reader.ReadUInt32() ^ key;
            if (offset == 0) throw new InvalidDataException("游戏资源包里没有脚本");
            uint size = reader.ReadUInt32() ^ key;
            uint fileKey = reader.ReadUInt32() ^ key;
            uint length = reader.ReadUInt32() ^ key;
            if (length is 0 or > 1024 || (long)offset + size > file.Length)
                throw new InvalidDataException("游戏资源包目录损坏");
            var name = reader.ReadBytes((int)length);
            Xor(name, key, rolling: false);
            if (!Encoding.UTF8.GetString(name).Equals(@"Data\Scripts.rvdata2", StringComparison.OrdinalIgnoreCase))
                continue;
            if (size > 32 * 1024 * 1024) throw new InvalidDataException("游戏脚本大小超出支持范围");
            file.Position = offset;
            byte[] scripts = reader.ReadBytes((int)size);
            Xor(scripts, fileKey, rolling: true);
            byte[] updated = Insert(scripts, script);
            Xor(updated, fileKey, rolling: true);

            file.Position = file.Length;
            uint newOffset = checked((uint)file.Position);
            writer.Write(updated);
            file.Position = entry;
            writer.Write(newOffset ^ key);
            writer.Write((uint)updated.Length ^ key);
            return;
        }
    }

    private static void Xor(byte[] data, uint key, bool rolling)
    {
        for (int i = 0; i < data.Length; i++)
        {
            data[i] ^= (byte)(key >> (8 * (i % 4)));
            if (rolling && i % 4 == 3) key = unchecked(key * 7 + 3);
        }
    }

    private static byte[] Insert(byte[] scripts, string script)
    {
        using var input = new MemoryStream(scripts);
        using var reader = new BinaryReader(input);
        Expect(reader, 4);
        Expect(reader, 8);
        Expect(reader, (byte)'[');
        int count = ReadInteger(reader);
        if (count is <= 0 or > 5000) throw new InvalidDataException("游戏脚本列表无效");
        int start = (int)input.Position;
        int main = -1;
        for (int i = 0; i < count; i++)
        {
            int entry = (int)input.Position;
            Expect(reader, (byte)'[');
            if (ReadInteger(reader) != 3) throw new InvalidDataException("游戏脚本列表无效");
            Expect(reader, (byte)'i');
            ReadInteger(reader);
            string name = Encoding.UTF8.GetString(ReadString(reader));
            ReadString(reader);
            if (name == "Main") main = entry;
        }
        if (main < start || input.Position != input.Length) throw new InvalidDataException("游戏启动脚本格式不兼容");

        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        writer.Write(scripts, 0, 3);
        WriteInteger(writer, count + 2);
        WriteEntry(writer, 20_000_001, "Trainer game directory",
            "Dir.chdir(ENV.fetch('BS1_TRAINER_GAME_DIRECTORY'))");
        writer.Write(scripts, start, main - start);
        WriteEntry(writer, 20_000_002, "Trainer inventory", script);
        writer.Write(scripts, main, scripts.Length - main);
        return output.ToArray();
    }

    // Script titles may have Ruby String encoding metadata.
    private static byte[] ReadString(BinaryReader reader)
    {
        byte marker = reader.ReadByte();
        bool metadata = marker == 'I';
        if (metadata) Expect(reader, (byte)'"');
        else if (marker != '"') throw new InvalidDataException("游戏脚本字符串格式不兼容");
        byte[] value = ReadBytes(reader);
        if (!metadata) return value;
        int count = ReadInteger(reader);
        if (count is < 0 or > 8) throw new InvalidDataException("游戏脚本编码格式不兼容");
        for (int i = 0; i < count; i++)
        {
            switch (reader.ReadByte())
            {
                case (byte)':': ReadBytes(reader); break;
                case (byte)';': ReadInteger(reader); break;
                default: throw new InvalidDataException("游戏脚本编码格式不兼容");
            }
            if (reader.ReadByte() is not ((byte)'T' or (byte)'F'))
                throw new InvalidDataException("游戏脚本编码格式不兼容");
        }
        return value;
    }

    private static byte[] ReadBytes(BinaryReader reader)
    {
        int length = ReadInteger(reader);
        if (length < 0 || length > reader.BaseStream.Length - reader.BaseStream.Position)
            throw new InvalidDataException("游戏脚本数据损坏");
        return reader.ReadBytes(length);
    }

    private static void Expect(BinaryReader reader, byte value)
    {
        if (reader.ReadByte() != value) throw new InvalidDataException("游戏脚本格式不兼容");
    }

    private static int ReadInteger(BinaryReader reader)
    {
        int prefix = reader.ReadSByte();
        if (prefix == 0) return 0;
        if (prefix > 4) return prefix - 5;
        if (prefix < -4) return prefix + 5;
        int value = prefix < 0 ? -1 : 0;
        for (int i = 0; i < Math.Abs(prefix); i++)
            value = (value & ~(255 << (8 * i))) | (reader.ReadByte() << (8 * i));
        return value;
    }

    private static void WriteInteger(BinaryWriter writer, int value)
    {
        if (value == 0) { writer.Write((byte)0); return; }
        if (value < 123) { writer.Write((byte)(value + 5)); return; }
        int size = value <= byte.MaxValue ? 1 : value <= ushort.MaxValue ? 2 : value <= 0xFFFFFF ? 3 : 4;
        writer.Write((byte)size);
        for (int i = 0; i < size; i++) writer.Write((byte)(value >> (8 * i)));
    }

    private static void WriteEntry(BinaryWriter writer, int id, string name, string script)
    {
        writer.Write("[\u0008i"u8);
        WriteInteger(writer, id);
        WriteString(writer, Encoding.UTF8.GetBytes(name));
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
            zlib.Write(Encoding.UTF8.GetBytes(script));
        WriteString(writer, compressed.ToArray());
    }

    private static void WriteString(BinaryWriter writer, byte[] value)
    {
        writer.Write((byte)'"');
        WriteInteger(writer, value.Length);
        writer.Write(value);
    }
}
