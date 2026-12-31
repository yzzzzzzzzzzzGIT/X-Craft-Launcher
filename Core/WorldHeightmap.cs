using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace XCraft.Core
{
    internal sealed class WorldHeightmap
    {
        internal BitmapSource Image { get; private set; }
        internal int OriginX { get; private set; }
        internal int OriginZ { get; private set; }
        internal int Chunks { get; private set; }
        internal int Unreadable { get; private set; }
        internal short[] Elevation { get; private set; }

        internal static WorldHeightmap Render(string world, string dimensionPath, int x, int z, int range,
            CancellationToken token, bool surfaceColors = false)
        {
            if (range < 1 || range > 16 || Math.Abs((long)x) > 30_000_000 || Math.Abs((long)z) > 30_000_000)
                throw new ArgumentException("坐标超出范围，或区块半径不在 1–16 之间。");
            if (dimensionPath != "" && dimensionPath != "DIM-1" && dimensionPath != "DIM1")
                throw new ArgumentException("无效的维度。");
            string directory = Path.Combine(world, dimensionPath, "region");
            int minX = (x >> 4) - range, minZ = (z >> 4) - range;
            int diameter = range * 2 + 1, side = diameter * 16;
            var result = new WorldHeightmap { OriginX = minX * 16, OriginZ = minZ * 16, Elevation = new short[side * side] };
            var colors = surfaceColors ? new int[side * side] : null;
            for (int i = 0; i < result.Elevation.Length; i++) result.Elevation[i] = short.MinValue;
            var regions = new Dictionary<(int X, int Z), BinaryReader>();
            try
            {
                for (int dz = 0; dz < diameter; dz++)
                {
                    for (int dx = 0; dx < diameter; dx++)
                    {
                        token.ThrowIfCancellationRequested();
                        int chunkX = minX + dx, chunkZ = minZ + dz;
                        var region = (X: chunkX >> 5, Z: chunkZ >> 5);
                        try
                        {
                            if (!regions.TryGetValue(region, out var reader))
                            {
                                string path = Path.Combine(directory, FormattableString.Invariant($"r.{region.X}.{region.Z}.mca"));
                                reader = File.Exists(path) ? new BinaryReader(
                                    new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) : null;
                                regions.Add(region, reader);
                            }
                            if (reader == null) continue;
                            var chunk = ReadChunk(reader, directory, chunkX, chunkZ);
                            if (chunk == null) continue;
                            int[] heights = ReadElevation(chunk, dimensionPath.Length == 0);
                            if (heights == null) { result.Unreadable++; continue; }
                            int[] chunkColors = surfaceColors ? ReadSurfaceColors(chunk, heights) : null;
                            result.Chunks++;
                            for (int row = 0; row < 16; row++)
                                for (int column = 0; column < 16; column++)
                                {
                                    int index = (dz * 16 + row) * side + dx * 16 + column;
                                    int position = row * 16 + column;
                                    result.Elevation[index] = (short)heights[position];
                                    if (chunkColors != null) colors[index] = chunkColors[position];
                                }
                        }
                        catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException)
                        {
                            result.Unreadable++;
                        }
                    }
                }
            }
            finally { foreach (var reader in regions.Values) reader?.Dispose(); }
            var pixels = new byte[side * side * 4];
            for (int i = 0; i < result.Elevation.Length; i++)
            {
                int height = result.Elevation[i];
                int previous = i >= side ? result.Elevation[i - side] : height;
                int relief = previous == short.MinValue ? 0 : Math.Max(-32, Math.Min(32, (height - previous) * 8));
                int light = Math.Max(0, Math.Min(130, (height + 64) / 2 + relief));
                if (height != short.MinValue)
                {
                    int color = colors?[i] ?? 0;
                    byte Shade(int shift, int fallback) => color == 0 ? (byte)(fallback + light)
                        : (byte)Math.Max(0, Math.Min(255, ((color >> shift) & 255) + relief));
                    pixels[i * 4] = Shade(0, 48);
                    pixels[i * 4 + 1] = Shade(8, 83);
                    pixels[i * 4 + 2] = Shade(16, 32);
                    pixels[i * 4 + 3] = 255;
                }
            }
            result.Image = BitmapSource.Create(side, side, 96, 96, PixelFormats.Bgra32, null, pixels, side * 4);
            result.Image.Freeze();
            return result;
        }

        private static int[] ReadSurfaceColors(NbtTag root, int[] heights)
        {
            var sections = root.Child("sections")?.Children;
            if (sections == null) return null;
            var lookup = new Dictionary<int, (int[] Palette, long[] Packed, int Bits)>();
            foreach (var section in sections)
            {
                var states = section.Child("block_states");
                var palette = states?.Child("palette")?.Children;
                if (!(section.Child("Y")?.Value is sbyte layer) || palette == null || palette.Count == 0) continue;
                int bits = 4;
                while ((1 << bits) < palette.Count && bits < 16) bits++;
                var colors = new int[palette.Count];
                for (int i = 0; i < palette.Count; i++)
                    colors[i] = SurfaceColor(palette[i].Child("Name")?.Value as string);
                lookup[layer] = (colors, states.Child("data")?.Value as long[], bits);
            }
            var result = new int[256];
            for (int index = 0; index < result.Length; index++)
            {
                int height = heights[index];
                if (!lookup.TryGetValue(height >> 4, out var layer)) continue;
                if (layer.Palette.Length == 1) { result[index] = layer.Palette[0]; continue; }
                int position = (height & 15) * 256 + index, perWord = 64 / layer.Bits;
                int word = position / perWord;
                if (layer.Packed == null || word >= layer.Packed.Length) continue;
                int shift = (position % perWord) * layer.Bits;
                int paletteIndex = (int)(((ulong)layer.Packed[word] >> shift) & ((1UL << layer.Bits) - 1));
                if (paletteIndex < layer.Palette.Length) result[index] = layer.Palette[paletteIndex];
            }
            return result;
        }

        private static int SurfaceColor(string block)
        {
            if (block == null) return 0;
            if (block.Contains("water") || block.Contains("kelp") || block.Contains("seagrass")) return 0x3965AD;
            if (block.Contains("lava")) return 0xEF681F;
            if (block.Contains("snow") || block.Contains("quartz")) return 0xE3EAF0;
            if (block.Contains("ice")) return 0x89B4DA;
            if (block.Contains("sand") || block.Contains("end_stone")) return 0xD5C08A;
            if (block.Contains("grass") || block.Contains("leaves") || block.Contains("moss") ||
                block.Contains("vine") || block.Contains("crop")) return 0x649447;
            if (block.Contains("dirt") || block.Contains("log") || block.Contains("wood") ||
                block.Contains("podzol") || block.Contains("planks")) return 0x8E6546;
            if (block.Contains("netherrack") || block.Contains("crimson") || block.Contains("terracotta")) return 0x8E4744;
            if (block.Contains("air")) return 0;
            return 0x8A8581;
        }

        private static NbtTag ReadChunk(BinaryReader reader, string directory, int x, int z)
        {
            if (reader.BaseStream.Length < 8192) throw new InvalidDataException("区块文件头不完整。");
            reader.BaseStream.Position = ((x & 31) + (z & 31) * 32) * 4;
            int location = ReadInt(reader);
            if (location == 0) return null;
            long position = (long)((uint)location >> 8) * 4096;
            int sectors = location & 255;
            if (position < 8192 || sectors == 0 || position + 5 > reader.BaseStream.Length)
                throw new InvalidDataException("区块位置无效。");
            reader.BaseStream.Position = position;
            int length = ReadInt(reader);
            int type = reader.ReadByte();
            if (length < 1 || length > sectors * 4096 - 4 || position + 4 + length > reader.BaseStream.Length)
                throw new InvalidDataException("区块长度无效。");
            byte[] bytes;
            if ((type & 128) != 0)
            {
                type &= 127;
                string path = Path.Combine(directory, FormattableString.Invariant($"c.{x}.{z}.mcc"));
                if (new FileInfo(path).Length > 16 * 1024 * 1024) throw new InvalidDataException("外置区块文件过大。");
                bytes = File.ReadAllBytes(path);
            }
            else bytes = reader.ReadBytes(length - 1);
            switch (type)
            {
                case 1:
                    using (var gzip = new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress)) return NbtDocument.ReadTree(gzip);
                case 2:
                    if (bytes.Length < 6 || (bytes[0] & 15) != 8 || (bytes[1] & 32) != 0)
                        throw new InvalidDataException("区块 zlib 头无效。");
                    using (var deflate = new DeflateStream(new MemoryStream(bytes, 2, bytes.Length - 6), CompressionMode.Decompress))
                        return NbtDocument.ReadTree(deflate);
                case 3:
                    using (var plain = new MemoryStream(bytes)) return NbtDocument.ReadTree(plain);
                default: throw new InvalidDataException("此区块使用目前不支持的压缩方式。");
            }
        }

        private static int ReadInt(BinaryReader reader) =>
            reader.ReadByte() << 24 | reader.ReadByte() << 16 | reader.ReadByte() << 8 | reader.ReadByte();

        internal static int[] ReadElevation(NbtTag root, bool overworld)
        {
            var level = root.Child("Level") ?? root;
            var tags = level.Child("Heightmaps");
            var packed = (tags?.Child("WORLD_SURFACE") ?? tags?.Child("MOTION_BLOCKING"))?.Value as long[];
            if (packed == null)
            {
                var old = level.Child("HeightMap")?.Value as int[];
                if (old?.Length != 256) return null;
                var heights = new int[256];
                for (int i = 0; i < heights.Length; i++) heights[i] = Math.Max(0, Math.Min(4096, old[i])) - 1;
                return heights;
            }

            const int bits = 9;
            const int entriesPerLong = 64 / bits;
            const int paddedLength = (256 + entriesPerLong - 1) / entriesPerLong;
            const int compactLength = (256 * bits + 63) / 64;
            if (packed.Length != paddedLength && packed.Length != compactLength) return null;
            int dataVersion = root.Child("DataVersion")?.Value is int version ? version : 0;
            int minimum = overworld && dataVersion >= 2825 ? -64 : 0;
            var result = new int[256];
            for (int i = 0; i < result.Length; i++)
            {
                ulong value;
                if (packed.Length == paddedLength)
                    value = (ulong)packed[i / entriesPerLong] >> (i % entriesPerLong * bits);
                else
                {
                    int bit = i * bits, shift = bit % 64, word = bit / 64;
                    value = (ulong)packed[word] >> shift;
                    if (shift + bits > 64) value |= (ulong)packed[word + 1] << (64 - shift);
                }
                result[i] = (int)(value & 511) + minimum - 1;
            }
            return result;
        }
    }
}
