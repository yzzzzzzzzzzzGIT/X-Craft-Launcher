using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace XCraft.Core
{
    internal enum NbtType : byte { End, Byte, Short, Int, Long, Float, Double, Bytes, String, List, Compound, Ints, Longs }

    internal sealed class NbtTag
    {
        internal NbtType Type;
        internal NbtType ElementType;
        internal string Name;
        internal object Value;
        internal List<NbtTag> Children => Value as List<NbtTag>;
        internal NbtTag Child(string name) => Children?.FirstOrDefault(tag => tag.Name == name);
        internal bool Editable => Children == null;
        internal string Display => (Name ?? "") + "  ·  " + Type +
            (Children == null ? "" : " (" + Children.Count + ")");

        internal string ScalarText()
        {
            if (Value is sbyte[] bytes) return string.Join(", ", bytes);
            if (Value is int[] ints) return string.Join(", ", ints);
            if (Value is long[] longs) return string.Join(", ", longs);
            if (Value is float single) return single.ToString("R", CultureInfo.InvariantCulture);
            if (Value is double number) return number.ToString("R", CultureInfo.InvariantCulture);
            return Convert.ToString(Value, CultureInfo.InvariantCulture);
        }

        internal void Edit(string text)
        {
            var culture = CultureInfo.InvariantCulture;
            string[] Parts() => text.Split(new[] { ',', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            switch (Type)
            {
                case NbtType.Byte: Value = sbyte.Parse(text, culture); break;
                case NbtType.Short: Value = short.Parse(text, culture); break;
                case NbtType.Int: Value = int.Parse(text, culture); break;
                case NbtType.Long: Value = long.Parse(text, culture); break;
                case NbtType.Float: Value = float.Parse(text, culture); break;
                case NbtType.Double: Value = double.Parse(text, culture); break;
                case NbtType.String:
                    if (NbtDocument.EncodeString(text).Length > ushort.MaxValue) throw new FormatException("NBT 字符串过长。");
                    Value = text;
                    break;
                case NbtType.Bytes: Value = Parts().Select(part => sbyte.Parse(part, culture)).ToArray(); break;
                case NbtType.Ints: Value = Parts().Select(part => int.Parse(part, culture)).ToArray(); break;
                case NbtType.Longs: Value = Parts().Select(part => long.Parse(part, culture)).ToArray(); break;
                default: throw new InvalidOperationException("请在列表或复合标签中选择一个值。");
            }
        }

        internal NbtTag AddChild(NbtType type, string name)
        {
            if (Children == null || type == NbtType.End) throw new InvalidOperationException("请选择复合标签或列表。");
            if (Type == NbtType.Compound) ValidateName(name);
            else if (ElementType != NbtType.End && ElementType != type)
                throw new InvalidOperationException("列表中的所有标签必须使用同一类型。");
            else ElementType = type;
            var tag = new NbtTag { Name = name, Type = type };
            switch (type)
            {
                case NbtType.Compound:
                case NbtType.List: tag.Value = new List<NbtTag>(); break;
                case NbtType.String:
                case NbtType.Bytes:
                case NbtType.Ints:
                case NbtType.Longs: tag.Edit(""); break;
                default: tag.Edit("0"); break;
            }
            Children.Add(tag);
            RenumberList();
            return tag;
        }

        internal void RenameChild(NbtTag child, string name)
        {
            if (Type != NbtType.Compound || !Children.Contains(child))
                throw new InvalidOperationException("只能重命名复合标签中的子标签。");
            if (name == child.Name) return;
            ValidateName(name);
            child.Name = name;
        }

        internal void RemoveChild(NbtTag child)
        {
            Children.Remove(child);
            RenumberList();
        }

        internal NbtTag ParentOf(NbtTag child)
        {
            if (Children == null) return null;
            foreach (var item in Children)
            {
                if (ReferenceEquals(item, child)) return this;
                var found = item.ParentOf(child);
                if (found != null) return found;
            }
            return null;
        }

        private void ValidateName(string name)
        {
            if (string.IsNullOrWhiteSpace(name) || NbtDocument.EncodeString(name).Length > ushort.MaxValue ||
                Children.Any(item => item.Name == name))
                throw new ArgumentException("标签名不能为空、超长或与同级标签重复。");
        }

        private void RenumberList()
        {
            if (Type != NbtType.List) return;
            for (int i = 0; i < Children.Count; i++) Children[i].Name = "[" + i + "]";
        }
    }

    internal sealed class NbtDocument
    {
        private const int MaxBytes = 32 * 1024 * 1024;
        private readonly byte[] _original;
        private readonly bool _gzip;
        internal NbtTag Root { get; }
        internal string Path { get; }

        internal NbtDocument(string path)
        {
            Path = path;
            _original = ReadBoundedFile(path);
            _gzip = _original.Length > 1 && _original[0] == 0x1f && _original[1] == 0x8b;
            using (var bytes = new MemoryStream(_original, writable: false))
            {
                if (_gzip)
                {
                    using (var compressed = new GZipStream(bytes, CompressionMode.Decompress)) Root = ReadTree(compressed);
                }
                else Root = ReadTree(bytes);
            }
        }

        internal string SaveCopy(string destination)
        {
            bool replacing = string.Equals(System.IO.Path.GetFullPath(destination), System.IO.Path.GetFullPath(Path),
                StringComparison.OrdinalIgnoreCase);
            string staging = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            string backup = replacing ? destination + "." + Guid.NewGuid().ToString("N") + ".xcl-backup" : null;
            try
            {
                using (var stream = new FileStream(staging, FileMode.CreateNew))
                {
                    if (_gzip)
                    {
                        using (var compressed = new GZipStream(stream, CompressionMode.Compress)) WriteTree(compressed, Root);
                    }
                    else WriteTree(stream, Root);
                }
                if (replacing)
                {
                    if (!ReadBoundedFile(destination).SequenceEqual(_original))
                        throw new IOException("存档文件已发生变化。请重新打开后再保存。");
                    File.Replace(staging, destination, backup);
                }
                else File.Move(staging, destination);
                return backup;
            }
            finally { if (File.Exists(staging)) File.Delete(staging); }
        }

        private static byte[] ReadBoundedFile(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (stream.Length > MaxBytes) throw new InvalidDataException("NBT 文件超过 32 MB。");
                using (var reader = new BinaryReader(stream)) return reader.ReadBytes((int)stream.Length);
            }
        }

        internal static NbtTag ReadTree(Stream stream)
        {
            var reader = new NbtReader(stream);
            if (reader.ReadType() != NbtType.Compound) throw new InvalidDataException("Java NBT 的根标签必须是复合标签。");
            return reader.Read(NbtType.Compound, reader.ReadString(), 0);
        }

        private sealed class NbtReader
        {
            private readonly Stream _stream;
            private int _remaining = MaxBytes;
            private int _tags = 300000;

            internal NbtReader(Stream stream) { _stream = stream; }
            private int ReadByte()
            {
                if (--_remaining < 0) throw new InvalidDataException("解压后的 NBT 超过 32 MB。");
                int value = _stream.ReadByte();
                if (value < 0) throw new EndOfStreamException("NBT 文件提前结束。");
                return value;
            }

            internal NbtType ReadType()
            {
                int id = ReadByte();
                if (id > (int)NbtType.Longs) throw new InvalidDataException("未知 NBT 标签类型 " + id);
                return (NbtType)id;
            }

            private long Number(int size)
            {
                long value = 0;
                for (int i = 0; i < size; i++) value = (value << 8) | (uint)ReadByte();
                return value;
            }

            internal string ReadString()
            {
                int size = (int)Number(2);
                var bytes = new byte[size];
                for (int i = 0; i < size; i++) bytes[i] = (byte)ReadByte();
                return DecodeString(bytes);
            }

            private int Count(int bytesPerItem, int limit)
            {
                int count = (int)Number(4);
                if (count < 0 || count > limit || (long)count * bytesPerItem > _remaining)
                    throw new InvalidDataException("无效或过长的 NBT 数组或列表。");
                return count;
            }

            internal NbtTag Read(NbtType type, string name, int depth)
            {
                if (depth > 128 || --_tags < 0) throw new InvalidDataException("NBT 结构超出可读取范围。");
                var tag = new NbtTag { Type = type, Name = name };
                switch (type)
                {
                    case NbtType.Byte: tag.Value = unchecked((sbyte)ReadByte()); break;
                    case NbtType.Short: tag.Value = unchecked((short)Number(2)); break;
                    case NbtType.Int: tag.Value = unchecked((int)Number(4)); break;
                    case NbtType.Long: tag.Value = Number(8); break;
                    case NbtType.Float: tag.Value = BitConverter.ToSingle(BitConverter.GetBytes((int)Number(4)), 0); break;
                    case NbtType.Double: tag.Value = BitConverter.Int64BitsToDouble(Number(8)); break;
                    case NbtType.String: tag.Value = ReadString(); break;
                    case NbtType.Bytes:
                        var bytes = new sbyte[Count(1, MaxBytes)];
                        for (int i = 0; i < bytes.Length; i++) bytes[i] = unchecked((sbyte)ReadByte());
                        tag.Value = bytes;
                        break;
                    case NbtType.Ints:
                        var ints = new int[Count(4, MaxBytes / 4)];
                        for (int i = 0; i < ints.Length; i++) ints[i] = (int)Number(4);
                        tag.Value = ints;
                        break;
                    case NbtType.Longs:
                        var longs = new long[Count(8, MaxBytes / 8)];
                        for (int i = 0; i < longs.Length; i++) longs[i] = Number(8);
                        tag.Value = longs;
                        break;
                    case NbtType.List:
                        tag.ElementType = ReadType();
                        int count = Count(1, _tags);
                        if (tag.ElementType == NbtType.End && count != 0) throw new InvalidDataException("无效的 NBT 列表类型。");
                        var items = new List<NbtTag>(count);
                        for (int i = 0; i < count; i++) items.Add(Read(tag.ElementType, "[" + i + "]", depth + 1));
                        tag.Value = items;
                        break;
                    case NbtType.Compound:
                        var entries = new List<NbtTag>();
                        for (NbtType child = ReadType(); child != NbtType.End; child = ReadType())
                            entries.Add(Read(child, ReadString(), depth + 1));
                        tag.Value = entries;
                        break;
                    default: throw new InvalidDataException("未预期的结束标签。");
                }
                return tag;
            }
        }

        internal static void WriteTree(Stream output, NbtTag tag)
        {
            void Number(long value, int length)
            {
                for (int index = length - 1; index >= 0; index--) output.WriteByte((byte)(value >> (index * 8)));
            }
            void String(string value)
            {
                byte[] bytes = EncodeString(value);
                if (bytes.Length > ushort.MaxValue) throw new InvalidDataException("NBT 字符串过长。");
                Number(bytes.Length, 2);
                output.Write(bytes, 0, bytes.Length);
            }
            void Write(NbtTag item, bool named)
            {
                if (named)
                {
                    output.WriteByte((byte)item.Type);
                    String(item.Name);
                }
                switch (item.Type)
                {
                    case NbtType.Byte: output.WriteByte((byte)(sbyte)item.Value); break;
                    case NbtType.Short: Number((short)item.Value, 2); break;
                    case NbtType.Int: Number((int)item.Value, 4); break;
                    case NbtType.Long: Number((long)item.Value, 8); break;
                    case NbtType.Float: Number(BitConverter.ToInt32(BitConverter.GetBytes((float)item.Value), 0), 4); break;
                    case NbtType.Double: Number(BitConverter.DoubleToInt64Bits((double)item.Value), 8); break;
                    case NbtType.String: String((string)item.Value); break;
                    case NbtType.Bytes:
                        var bytes = (sbyte[])item.Value;
                        Number(bytes.Length, 4);
                        foreach (var value in bytes) output.WriteByte((byte)value);
                        break;
                    case NbtType.Ints:
                        var ints = (int[])item.Value;
                        Number(ints.Length, 4);
                        foreach (var value in ints) Number(value, 4);
                        break;
                    case NbtType.Longs:
                        var longs = (long[])item.Value;
                        Number(longs.Length, 4);
                        foreach (var value in longs) Number(value, 8);
                        break;
                    case NbtType.List:
                        output.WriteByte((byte)item.ElementType);
                        Number(item.Children.Count, 4);
                        foreach (var child in item.Children) Write(child, false);
                        break;
                    case NbtType.Compound:
                        foreach (var child in item.Children) Write(child, true);
                        output.WriteByte(0);
                        break;
                }
            }
            Write(tag, true);
        }

        // Java DataInput stores strings in modified UTF-8, including individual UTF-16 surrogates.
        internal static byte[] EncodeString(string value)
        {
            using (var output = new MemoryStream())
            {
                foreach (char c in value ?? "")
                {
                    if (c > 0 && c < 0x80) output.WriteByte((byte)c);
                    else if (c < 0x800)
                    {
                        output.WriteByte((byte)(0xc0 | c >> 6));
                        output.WriteByte((byte)(0x80 | c & 0x3f));
                    }
                    else
                    {
                        output.WriteByte((byte)(0xe0 | c >> 12));
                        output.WriteByte((byte)(0x80 | c >> 6 & 0x3f));
                        output.WriteByte((byte)(0x80 | c & 0x3f));
                    }
                }
                return output.ToArray();
            }
        }

        private static string DecodeString(byte[] bytes)
        {
            var result = new StringBuilder();
            for (int i = 0; i < bytes.Length;)
            {
                int Continuation()
                {
                    if (i >= bytes.Length || (bytes[i] & 0xc0) != 0x80) throw new InvalidDataException("无效的 NBT 字符串。");
                    return bytes[i++] & 0x3f;
                }
                int initial = bytes[i++];
                if (initial < 0x80) result.Append((char)initial);
                else if ((initial & 0xe0) == 0xc0) result.Append((char)((initial & 0x1f) << 6 | Continuation()));
                else if ((initial & 0xf0) == 0xe0) result.Append((char)((initial & 0x0f) << 12 | Continuation() << 6 | Continuation()));
                else if ((initial & 0xf8) == 0xf0)
                {
                    int scalar = (initial & 7) << 18 | Continuation() << 12 | Continuation() << 6 | Continuation();
                    if (scalar < 0x10000 || scalar > 0x10ffff) throw new InvalidDataException("无效的 NBT Unicode 字符。");
                    result.Append(char.ConvertFromUtf32(scalar));
                }
                else throw new InvalidDataException("无效的 NBT 字符串。");
            }
            return result.ToString();
        }
    }
}
