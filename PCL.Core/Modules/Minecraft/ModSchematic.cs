using fNbt;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace PCL;

/// <summary>
///     Minecraft 投影 / 结构文件模型与解析转换模块
/// </summary>
public static class ModSchematic
{
    /// <summary>
    ///     统一投影结构模型
    /// </summary>
    public class SchematicModel
    {
        public string Name { get; set; } = "未命名投影";
        public string Author { get; set; } = "";
        public string Description { get; set; } = "";
        public string SourcePath { get; set; } = "";
        public string FileType { get; set; } = "Litematica";

        public int Width { get; set; } // X
        public int Height { get; set; } // Y
        public int Length { get; set; } // Z

        public int TotalVolume => Width * Height * Length;
        public int TotalBlocks { get; set; }
        public int SolidBlocks { get; set; }

        /// <summary>
        ///     三维方块网格，存储调色板索引 [x, y, z]
        /// </summary>
        public int[,,] BlockGrid { get; set; } = new int[0, 0, 0];

        /// <summary>
        ///     调色板列表：索引 -> 方块状态完整标识（如 "minecraft:stone" 或 "minecraft:oak_stairs[facing=north]"）
        /// </summary>
        public List<string> Palette { get; set; } = new();

        /// <summary>
        ///     材料统计字典：方块名 -> 数量
        /// </summary>
        public Dictionary<string, int> MaterialCounts { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        ///     重新计算方块统计与材料清单
        /// </summary>
        public void RecalculateMaterials()
        {
            MaterialCounts.Clear();
            var total = 0;
            var solid = 0;

            for (var x = 0; x < Width; x++)
            for (var y = 0; y < Height; y++)
            for (var z = 0; z < Length; z++)
            {
                var idx = BlockGrid[x, y, z];
                if (idx < 0 || idx >= Palette.Count) continue;
                var blockState = Palette[idx];
                var blockName = GetBaseBlockName(blockState);

                if (!IsAirBlock(blockName))
                {
                    solid++;
                    if (MaterialCounts.ContainsKey(blockName))
                        MaterialCounts[blockName]++;
                    else
                        MaterialCounts[blockName] = 1;
                }
                total++;
            }

            TotalBlocks = total;
            SolidBlocks = solid;
        }

        /// <summary>
        ///     批量替换方块
        /// </summary>
        public int ReplaceBlock(string oldBlockName, string newBlockName)
        {
            var replacedCount = 0;
            var oldBase = GetBaseBlockName(oldBlockName);
            var newBase = GetBaseBlockName(newBlockName);

            // 查找或添加新方块到调色板
            var targetIdx = Palette.FindIndex(p => GetBaseBlockName(p).Equals(newBase, StringComparison.OrdinalIgnoreCase));
            if (targetIdx == -1)
            {
                Palette.Add(newBlockName.Contains(':') ? newBlockName : "minecraft:" + newBlockName);
                targetIdx = Palette.Count - 1;
            }

            for (var x = 0; x < Width; x++)
            for (var y = 0; y < Height; y++)
            for (var z = 0; z < Length; z++)
            {
                var currentIdx = BlockGrid[x, y, z];
                if (currentIdx >= 0 && currentIdx < Palette.Count)
                {
                    var currentBase = GetBaseBlockName(Palette[currentIdx]);
                    if (currentBase.Equals(oldBase, StringComparison.OrdinalIgnoreCase))
                    {
                        BlockGrid[x, y, z] = targetIdx;
                        replacedCount++;
                    }
                }
            }

            RecalculateMaterials();
            return replacedCount;
        }

        /// <summary>
        ///     绕 Y 轴顺时针旋转 90 度
        /// </summary>
        public void RotateClockwise90()
        {
            var newWidth = Length;
            var newLength = Width;
            var newGrid = new int[newWidth, Height, newLength];

            for (var x = 0; x < Width; x++)
            for (var y = 0; y < Height; y++)
            for (var z = 0; z < Length; z++)
            {
                var newX = Length - 1 - z;
                var newZ = x;
                newGrid[newX, y, newZ] = BlockGrid[x, y, z];
            }

            Width = newWidth;
            Length = newLength;
            BlockGrid = newGrid;

            // 转换调色板中带有朝向的方向属性
            for (var i = 0; i < Palette.Count; i++)
            {
                Palette[i] = RotateBlockState(Palette[i], 90);
            }

            RecalculateMaterials();
        }

        /// <summary>
        ///     绕 Y 轴逆时针旋转 90 度
        /// </summary>
        public void RotateCounterClockwise90()
        {
            RotateClockwise90();
            RotateClockwise90();
            RotateClockwise90();
        }

        /// <summary>
        ///     水平 X 轴镜像翻转
        /// </summary>
        public void MirrorX()
        {
            var newGrid = new int[Width, Height, Length];
            for (var x = 0; x < Width; x++)
            for (var y = 0; y < Height; y++)
            for (var z = 0; z < Length; z++)
            {
                newGrid[Width - 1 - x, y, z] = BlockGrid[x, y, z];
            }
            BlockGrid = newGrid;
            RecalculateMaterials();
        }

        /// <summary>
        ///     水平 Z 轴镜像翻转
        /// </summary>
        public void MirrorZ()
        {
            var newGrid = new int[Width, Height, Length];
            for (var x = 0; x < Width; x++)
            for (var y = 0; y < Height; y++)
            for (var z = 0; z < Length; z++)
            {
                newGrid[x, y, Length - 1 - z] = BlockGrid[x, y, z];
            }
            BlockGrid = newGrid;
            RecalculateMaterials();
        }

        /// <summary>
        ///     垂直 Y 轴镜像翻转
        /// </summary>
        public void MirrorY()
        {
            var newGrid = new int[Width, Height, Length];
            for (var x = 0; x < Width; x++)
            for (var y = 0; y < Height; y++)
            for (var z = 0; z < Length; z++)
            {
                newGrid[x, Height - 1 - y, z] = BlockGrid[x, y, z];
            }
            BlockGrid = newGrid;
            RecalculateMaterials();
        }

        /// <summary>
        ///     导出材料统计清单文本
        /// </summary>
        public string GenerateMaterialsText()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"=== 投影材料清单: {Name} ===");
            sb.AppendLine($"尺寸: {Width} × {Height} × {Length} (体积: {TotalVolume:N0} 方块)");
            sb.AppendLine($"实心方块总数: {SolidBlocks:N0} 个");
            sb.AppendLine("--------------------------------------------------");
            sb.AppendLine("方块名称\t\t数量\t\t组数换算");

            var sorted = MaterialCounts.OrderByDescending(kv => kv.Value);
            foreach (var kv in sorted)
            {
                var count = kv.Value;
                var stacks = count / 64;
                var remainder = count % 64;
                var stackStr = stacks > 0 ? (remainder > 0 ? $"{stacks}组 + {remainder}个" : $"{stacks}组") : $"{count}个";
                sb.AppendLine($"{kv.Key}\t\t{count:N0}\t\t{stackStr}");
            }
            sb.AppendLine("--------------------------------------------------");
            return sb.ToString();
        }
    }

    /// <summary>
    ///     获取方块的基础名称（统一带有 minecraft: 命名空间并去除属性标签）
    /// </summary>
    public static string GetBaseBlockName(string fullBlockState)
    {
        if (string.IsNullOrWhiteSpace(fullBlockState)) return "minecraft:air";
        var name = fullBlockState;
        var bracketIdx = name.IndexOf('[');
        if (bracketIdx != -1) name = name.Substring(0, bracketIdx);
        name = name.Trim();
        if (!name.Contains(':')) name = "minecraft:" + name;
        return name;
    }

    /// <summary>
    ///     获取去除命名空间的简短方块名（如 "stone"）
    /// </summary>
    public static string GetShortBlockName(string fullBlockState)
    {
        var baseName = GetBaseBlockName(fullBlockState);
        var colonIdx = baseName.IndexOf(':');
        return colonIdx != -1 ? baseName.Substring(colonIdx + 1) : baseName;
    }

    /// <summary>
    ///     判断是否为空气方块
    /// </summary>
    public static bool IsAirBlock(string blockName)
    {
        if (string.IsNullOrEmpty(blockName)) return true;
        var lower = blockName.ToLowerInvariant();
        return lower.EndsWith(":air") || lower == "air" || lower.EndsWith(":cave_air") || lower.EndsWith(":void_air");
    }

    /// <summary>
    ///     旋转方块状态中的朝向属性
    /// </summary>
    private static string RotateBlockState(string blockState, int angleDeg)
    {
        if (!blockState.Contains("facing=") && !blockState.Contains("axis=")) return blockState;
        var baseName = GetBaseBlockName(blockState);
        var propStart = blockState.IndexOf('[');
        if (propStart == -1) return blockState;
        var propStr = blockState.Substring(propStart + 1, blockState.Length - propStart - 2);
        var props = propStr.Split(',').Select(p => p.Trim()).ToList();

        for (var i = 0; i < props.Count; i++)
        {
            if (props[i].StartsWith("facing="))
            {
                var dir = props[i].Substring("facing=".Length);
                if (angleDeg == 90)
                {
                    dir = dir switch
                    {
                        "north" => "east",
                        "east" => "south",
                        "south" => "west",
                        "west" => "north",
                        _ => dir
                    };
                }
                props[i] = $"facing={dir}";
            }
            else if (props[i].StartsWith("axis="))
            {
                var axis = props[i].Substring("axis=".Length);
                if (angleDeg == 90 || angleDeg == 270)
                {
                    axis = axis switch
                    {
                        "x" => "z",
                        "z" => "x",
                        _ => axis
                    };
                }
                props[i] = $"axis={axis}";
            }
        }

        return $"{baseName}[{string.Join(",", props)}]";
    }

    /// <summary>
    ///     从文件加载并解析投影模型
    /// </summary>
    public static SchematicModel Load(string filePath)
    {
        if (!File.Exists(filePath)) throw new FileNotFoundException("未找到投影文件", filePath);

        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var nbt = new NbtFile();
        nbt.LoadFromStream(fs, NbtCompression.AutoDetect);

        var model = ext switch
        {
            ".litematic" => LoadLitematic(nbt, filePath),
            ".schem" => LoadSchem(nbt, filePath),
            ".schematic" => LoadLegacySchematic(nbt, filePath),
            ".nbt" => LoadStructureNbt(nbt, filePath),
            _ => LoadLitematic(nbt, filePath)
        };

        model.SourcePath = filePath;
        model.RecalculateMaterials();
        return model;
    }

    /// <summary>
    ///     解析 Litematica 格式 (.litematic)
    /// </summary>
    private static SchematicModel LoadLitematic(NbtFile nbt, string filePath)
    {
        var model = new SchematicModel
        {
            FileType = "Litematica",
            Name = Path.GetFileNameWithoutExtension(filePath)
        };

        var root = nbt.RootTag;
        if (root.TryGet<NbtCompound>("Metadata", out var meta))
        {
            if (meta.TryGet<NbtString>("Name", out var nameTag) && !string.IsNullOrWhiteSpace(nameTag.Value))
                model.Name = nameTag.Value;
            if (meta.TryGet<NbtString>("Author", out var authorTag))
                model.Author = authorTag.Value;
            if (meta.TryGet<NbtString>("Description", out var descTag))
                model.Description = descTag.Value;
        }

        if (!root.TryGet<NbtCompound>("Regions", out var regionsTag) || regionsTag.Count == 0)
            throw new InvalidDataException("Litematic 文件中未找到有效的 Regions 区域数据");

        // 读取第一个/主要区域
        NbtCompound? mainRegion = null;
        foreach (var tag in regionsTag)
        {
            if (tag is NbtCompound comp)
            {
                mainRegion = comp;
                break;
            }
        }

        if (mainRegion is null) throw new InvalidDataException("无法解析 Litematic 区域节点");

        var sizeTag = mainRegion.Get<NbtCompound>("Size");
        if (sizeTag is null) throw new InvalidDataException("Litematic 区域缺少 Size 尺寸信息");

        var rawX = sizeTag.Get<NbtInt>("x")?.Value ?? 1;
        var rawY = sizeTag.Get<NbtInt>("y")?.Value ?? 1;
        var rawZ = sizeTag.Get<NbtInt>("z")?.Value ?? 1;

        model.Width = Math.Abs(rawX);
        model.Height = Math.Abs(rawY);
        model.Length = Math.Abs(rawZ);

        model.BlockGrid = new int[model.Width, model.Height, model.Length];

        // 解析调色板
        var paletteTag = mainRegion.Get<NbtList>("BlockStatePalette");
        if (paletteTag is not null)
        {
            foreach (var item in paletteTag)
            {
                if (item is NbtCompound blockCompound)
                {
                    var blockName = blockCompound.Get<NbtString>("Name")?.Value ?? "minecraft:air";
                    if (blockCompound.TryGet<NbtCompound>("Properties", out var propComp) && propComp.Count > 0)
                    {
                        var props = propComp.Select(p => $"{p.Name}={p.StringValue}");
                        model.Palette.Add($"{blockName}[{string.Join(",", props)}]");
                    }
                    else
                    {
                        model.Palette.Add(blockName);
                    }
                }
            }
        }

        if (model.Palette.Count == 0) model.Palette.Add("minecraft:air");

        // 解析 Bit-packed BlockStates 数组
        var blockStatesTag = mainRegion.Get<NbtLongArray>("BlockStates");
        if (blockStatesTag is not null && blockStatesTag.Value.Length > 0)
        {
            var paletteSize = model.Palette.Count;
            var bitsPerBlock = Math.Max(2, (int)Math.Ceiling(Math.Log(paletteSize, 2)));
            var rawLongs = blockStatesTag.Value;
            var mask = (1L << bitsPerBlock) - 1L;

            for (var y = 0; y < model.Height; y++)
            for (var z = 0; z < model.Length; z++)
            for (var x = 0; x < model.Width; x++)
            {
                var blockIndex = (y * model.Length + z) * model.Width + x;
                var bitIndex = (long)blockIndex * bitsPerBlock;
                var startLong = (int)(bitIndex / 64);
                var startOffset = (int)(bitIndex % 64);

                if (startLong >= rawLongs.Length) continue;

                var val = (rawLongs[startLong] >> startOffset) & mask;
                if (startOffset + bitsPerBlock > 64 && startLong + 1 < rawLongs.Length)
                {
                    var remainingBits = startOffset + bitsPerBlock - 64;
                    var nextVal = rawLongs[startLong + 1] & ((1L << remainingBits) - 1L);
                    val |= nextVal << (64 - startOffset);
                }

                model.BlockGrid[x, y, z] = (int)val;
            }
        }

        return model;
    }

    /// <summary>
    ///     解析 Sponge Schem 格式 (.schem)
    /// </summary>
    private static SchematicModel LoadSchem(NbtFile nbt, string filePath)
    {
        var model = new SchematicModel
        {
            FileType = "Sponge Schem",
            Name = Path.GetFileNameWithoutExtension(filePath)
        };

        var root = nbt.RootTag;
        model.Width = root.Get<NbtShort>("Width")?.Value ?? 1;
        model.Height = root.Get<NbtShort>("Height")?.Value ?? 1;
        model.Length = root.Get<NbtShort>("Length")?.Value ?? 1;

        if (root.TryGet<NbtCompound>("Metadata", out var meta))
        {
            if (meta.TryGet<NbtString>("Name", out var nameTag)) model.Name = nameTag.Value;
            if (meta.TryGet<NbtString>("Author", out var authorTag)) model.Author = authorTag.Value;
        }

        model.BlockGrid = new int[model.Width, model.Height, model.Length];

        // 解析调色板
        if (root.TryGet<NbtCompound>("Palette", out var paletteComp))
        {
            var sortedPalette = paletteComp.OrderBy(kv => kv is NbtInt i ? i.Value : 0).ToList();
            var maxIdx = sortedPalette.Select(kv => kv is NbtInt i ? i.Value : 0).DefaultIfEmpty(0).Max();
            while (model.Palette.Count <= maxIdx) model.Palette.Add("minecraft:air");

            foreach (var tag in sortedPalette)
            {
                if (tag is NbtInt idxTag)
                {
                    var idx = idxTag.Value;
                    if (idx >= 0 && idx < model.Palette.Count)
                    {
                        model.Palette[idx] = tag.Name;
                    }
                }
            }
        }
        else
        {
            model.Palette.Add("minecraft:air");
        }

        // 解析 BlockData (VarInt 字节流)
        if (root.TryGet<NbtByteArray>("BlockData", out var blockDataTag))
        {
            var bytes = blockDataTag.Value;
            var ptr = 0;

            for (var y = 0; y < model.Height; y++)
            for (var z = 0; z < model.Length; z++)
            for (var x = 0; x < model.Width; x++)
            {
                if (ptr >= bytes.Length) break;
                // 读取 VarInt
                var val = 0;
                var shift = 0;
                while (ptr < bytes.Length)
                {
                    var b = bytes[ptr++];
                    val |= (b & 0x7F) << shift;
                    if ((b & 0x80) == 0) break;
                    shift += 7;
                }
                model.BlockGrid[x, y, z] = val;
            }
        }

        return model;
    }

    /// <summary>
    ///     解析经典 MCEdit Schematic 格式 (.schematic)
    /// </summary>
    private static SchematicModel LoadLegacySchematic(NbtFile nbt, string filePath)
    {
        var model = new SchematicModel
        {
            FileType = "Legacy Schematic",
            Name = Path.GetFileNameWithoutExtension(filePath)
        };

        var root = nbt.RootTag;
        model.Width = root.Get<NbtShort>("Width")?.Value ?? 1;
        model.Height = root.Get<NbtShort>("Height")?.Value ?? 1;
        model.Length = root.Get<NbtShort>("Length")?.Value ?? 1;

        model.BlockGrid = new int[model.Width, model.Height, model.Length];
        model.Palette.Add("minecraft:air"); // 0

        var blocks = root.Get<NbtByteArray>("Blocks")?.Value;
        if (blocks is not null)
        {
            // 构建经典方块 ID 映射
            var idToPalette = new Dictionary<byte, int>();
            idToPalette[0] = 0; // air

            for (var y = 0; y < model.Height; y++)
            for (var z = 0; z < model.Length; z++)
            for (var x = 0; x < model.Width; x++)
            {
                var index = (y * model.Length + z) * model.Width + x;
                if (index < blocks.Length)
                {
                    var id = blocks[index];
                    if (!idToPalette.TryGetValue(id, out var palIdx))
                    {
                        var blockName = ConvertLegacyIdToName(id);
                        model.Palette.Add(blockName);
                        palIdx = model.Palette.Count - 1;
                        idToPalette[id] = palIdx;
                    }
                    model.BlockGrid[x, y, z] = palIdx;
                }
            }
        }

        return model;
    }

    /// <summary>
    ///     解析原版 Structure NBT 格式 (.nbt)
    /// </summary>
    private static SchematicModel LoadStructureNbt(NbtFile nbt, string filePath)
    {
        var model = new SchematicModel
        {
            FileType = "Structure NBT",
            Name = Path.GetFileNameWithoutExtension(filePath)
        };

        var root = nbt.RootTag;
        if (root.TryGet<NbtList>("size", out var sizeList) && sizeList.Count >= 3)
        {
            model.Width = (sizeList[0] as NbtInt)?.Value ?? 1;
            model.Height = (sizeList[1] as NbtInt)?.Value ?? 1;
            model.Length = (sizeList[2] as NbtInt)?.Value ?? 1;
        }

        model.BlockGrid = new int[model.Width, model.Height, model.Length];

        // 调色板
        if (root.TryGet<NbtList>("palette", out var paletteList))
        {
            foreach (var tag in paletteList)
            {
                if (tag is NbtCompound comp)
                {
                    var name = comp.Get<NbtString>("Name")?.Value ?? "minecraft:air";
                    model.Palette.Add(name);
                }
            }
        }
        if (model.Palette.Count == 0) model.Palette.Add("minecraft:air");

        // 方块列表
        if (root.TryGet<NbtList>("blocks", out var blocksList))
        {
            foreach (var tag in blocksList)
            {
                if (tag is NbtCompound comp)
                {
                    var pos = comp.Get<NbtList>("pos");
                    var state = comp.Get<NbtInt>("state")?.Value ?? 0;
                    if (pos is not null && pos.Count >= 3)
                    {
                        var x = (pos[0] as NbtInt)?.Value ?? 0;
                        var y = (pos[1] as NbtInt)?.Value ?? 0;
                        var z = (pos[2] as NbtInt)?.Value ?? 0;
                        if (x >= 0 && x < model.Width && y >= 0 && y < model.Height && z >= 0 && z < model.Length)
                        {
                            model.BlockGrid[x, y, z] = state;
                        }
                    }
                }
            }
        }

        return model;
    }

    /// <summary>
    ///     将模型导出为 Litematica 格式 (.litematic)
    /// </summary>
    public static void ExportToLitematic(SchematicModel model, string outputPath)
    {
        var root = new NbtCompound("");
        root.Add(new NbtInt("Version", 6));
        root.Add(new NbtInt("MinecraftDataVersion", 3953));

        // Metadata
        var meta = new NbtCompound("Metadata");
        meta.Add(new NbtString("Name", model.Name));
        meta.Add(new NbtString("Author", string.IsNullOrEmpty(model.Author) ? "PCL CE" : model.Author));
        meta.Add(new NbtString("Description", model.Description));
        meta.Add(new NbtLong("TimeCreated", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        meta.Add(new NbtLong("TimeModified", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        meta.Add(new NbtInt("RegionCount", 1));
        meta.Add(new NbtInt("TotalBlocks", model.TotalBlocks));
        meta.Add(new NbtInt("TotalVolume", model.TotalVolume));

        var enclosing = new NbtCompound("EnclosingSize");
        enclosing.Add(new NbtInt("x", model.Width));
        enclosing.Add(new NbtInt("y", model.Height));
        enclosing.Add(new NbtInt("z", model.Length));
        meta.Add(enclosing);
        root.Add(meta);

        // Regions
        var regions = new NbtCompound("Regions");
        var mainReg = new NbtCompound(model.Name);

        var regPos = new NbtCompound("Position");
        regPos.Add(new NbtInt("x", 0));
        regPos.Add(new NbtInt("y", 0));
        regPos.Add(new NbtInt("z", 0));
        mainReg.Add(regPos);

        var regSize = new NbtCompound("Size");
        regSize.Add(new NbtInt("x", model.Width));
        regSize.Add(new NbtInt("y", model.Height));
        regSize.Add(new NbtInt("z", model.Length));
        mainReg.Add(regSize);

        // BlockStatePalette
        var paletteList = new NbtList("BlockStatePalette", NbtTagType.Compound);
        foreach (var stateStr in model.Palette)
        {
            var blockComp = new NbtCompound();
            var baseName = GetBaseBlockName(stateStr);
            blockComp.Add(new NbtString("Name", baseName));

            var propStart = stateStr.IndexOf('[');
            if (propStart != -1)
            {
                var propComp = new NbtCompound("Properties");
                var propStr = stateStr.Substring(propStart + 1, stateStr.Length - propStart - 2);
                foreach (var pair in propStr.Split(','))
                {
                    var kv = pair.Split('=');
                    if (kv.Length == 2) propComp.Add(new NbtString(kv[0].Trim(), kv[1].Trim()));
                }
                blockComp.Add(propComp);
            }

            paletteList.Add(blockComp);
        }
        mainReg.Add(paletteList);

        // Bit-pack BlockStates
        var paletteSize = model.Palette.Count;
        var bitsPerBlock = Math.Max(2, (int)Math.Ceiling(Math.Log(paletteSize, 2)));
        var totalBlocks = model.Width * model.Height * model.Length;
        var totalBits = (long)totalBlocks * bitsPerBlock;
        var numLongs = (int)Math.Ceiling((double)totalBits / 64.0);
        var packedLongs = new long[numLongs];
        var mask = (1L << bitsPerBlock) - 1L;

        for (var y = 0; y < model.Height; y++)
        for (var z = 0; z < model.Length; z++)
        for (var x = 0; x < model.Width; x++)
        {
            var blockIndex = (y * model.Length + z) * model.Width + x;
            var bitIndex = (long)blockIndex * bitsPerBlock;
            var startLong = (int)(bitIndex / 64);
            var startOffset = (int)(bitIndex % 64);
            var val = (long)model.BlockGrid[x, y, z] & mask;

            packedLongs[startLong] |= val << startOffset;
            if (startOffset + bitsPerBlock > 64 && startLong + 1 < numLongs)
            {
                var remaining = startOffset + bitsPerBlock - 64;
                packedLongs[startLong + 1] |= val >> (64 - startOffset);
            }
        }

        mainReg.Add(new NbtLongArray("BlockStates", packedLongs));
        mainReg.Add(new NbtList("Entities", NbtTagType.Compound));
        mainReg.Add(new NbtList("TileEntities", NbtTagType.Compound));
        mainReg.Add(new NbtList("PendingBlockTicks", NbtTagType.Compound));

        regions.Add(mainReg);
        root.Add(regions);

        var file = new NbtFile(root);
        file.SaveToFile(outputPath, NbtCompression.GZip);
    }

    /// <summary>
    ///     将模型导出为 Sponge Schem 格式 (.schem)
    /// </summary>
    public static void ExportToSchem(SchematicModel model, string outputPath)
    {
        var root = new NbtCompound("Schematic");
        root.Add(new NbtInt("Version", 2));
        root.Add(new NbtInt("DataVersion", 3953));
        root.Add(new NbtShort("Width", (short)model.Width));
        root.Add(new NbtShort("Height", (short)model.Height));
        root.Add(new NbtShort("Length", (short)model.Length));

        // Metadata
        var meta = new NbtCompound("Metadata");
        meta.Add(new NbtString("Name", model.Name));
        meta.Add(new NbtString("Author", string.IsNullOrEmpty(model.Author) ? "PCL CE" : model.Author));
        root.Add(meta);

        // Palette
        var palette = new NbtCompound("Palette");
        for (var i = 0; i < model.Palette.Count; i++)
        {
            palette.Add(new NbtInt(model.Palette[i], i));
        }
        root.Add(palette);

        // VarInt BlockData
        using var ms = new MemoryStream();
        for (var y = 0; y < model.Height; y++)
        for (var z = 0; z < model.Length; z++)
        for (var x = 0; x < model.Width; x++)
        {
            var val = model.BlockGrid[x, y, z];
            while ((val & -128) != 0)
            {
                ms.WriteByte((byte)((val & 127) | 128));
                val = (int)((uint)val >> 7);
            }
            ms.WriteByte((byte)val);
        }

        root.Add(new NbtByteArray("BlockData", ms.ToArray()));

        var file = new NbtFile(root);
        file.SaveToFile(outputPath, NbtCompression.GZip);
    }

    /// <summary>
    ///     经典数字 ID 到现代方块标识转换
    /// </summary>
    private static string ConvertLegacyIdToName(byte id)
    {
        return id switch
        {
            0 => "minecraft:air",
            1 => "minecraft:stone",
            2 => "minecraft:grass_block",
            3 => "minecraft:dirt",
            4 => "minecraft:cobblestone",
            5 => "minecraft:oak_planks",
            7 => "minecraft:bedrock",
            8 or 9 => "minecraft:water",
            10 or 11 => "minecraft:lava",
            12 => "minecraft:sand",
            13 => "minecraft:gravel",
            14 => "minecraft:gold_ore",
            15 => "minecraft:iron_ore",
            16 => "minecraft:coal_ore",
            17 => "minecraft:oak_log",
            18 => "minecraft:oak_leaves",
            19 => "minecraft:sponge",
            20 => "minecraft:glass",
            21 => "minecraft:lapis_ore",
            22 => "minecraft:lapis_block",
            24 => "minecraft:sandstone",
            35 => "minecraft:white_wool",
            41 => "minecraft:gold_block",
            42 => "minecraft:iron_block",
            45 => "minecraft:bricks",
            46 => "minecraft:tnt",
            47 => "minecraft:bookshelf",
            48 => "minecraft:mossy_cobblestone",
            49 => "minecraft:obsidian",
            50 => "minecraft:torch",
            53 => "minecraft:oak_stairs",
            54 => "minecraft:chest",
            56 => "minecraft:diamond_ore",
            57 => "minecraft:diamond_block",
            58 => "minecraft:crafting_table",
            61 or 62 => "minecraft:furnace",
            73 or 74 => "minecraft:redstone_ore",
            89 => "minecraft:glowstone",
            98 => "minecraft:stone_bricks",
            _ => $"minecraft:block_{id}"
        };
    }

    /// <summary>
    ///     获取方块渲染颜色
    /// </summary>
    public static System.Windows.Media.Color GetBlockColor(string blockName)
    {
        var baseName = GetBaseBlockName(blockName).ToLowerInvariant();
        if (baseName.StartsWith("minecraft:")) baseName = baseName.Substring("minecraft:".Length);

        if (baseName.Contains("air")) return System.Windows.Media.Colors.Transparent;
        if (baseName.Contains("grass")) return System.Windows.Media.Color.FromRgb(91, 135, 49);
        if (baseName.Contains("dirt") || baseName.Contains("podzol")) return System.Windows.Media.Color.FromRgb(134, 96, 67);
        if (baseName.Contains("stone") || baseName.Contains("andesite") || baseName.Contains("cobble")) return System.Windows.Media.Color.FromRgb(128, 128, 128);
        if (baseName.Contains("oak") || baseName.Contains("wood") || baseName.Contains("plank") || baseName.Contains("log")) return System.Windows.Media.Color.FromRgb(161, 116, 73);
        if (baseName.Contains("leaf") || baseName.Contains("leaves")) return System.Windows.Media.Color.FromRgb(59, 114, 41);
        if (baseName.Contains("glass")) return System.Windows.Media.Color.FromArgb(160, 155, 208, 224);
        if (baseName.Contains("water")) return System.Windows.Media.Color.FromArgb(180, 63, 118, 228);
        if (baseName.Contains("lava") || baseName.Contains("fire")) return System.Windows.Media.Color.FromRgb(217, 96, 26);
        if (baseName.Contains("sand")) return System.Windows.Media.Color.FromRgb(219, 207, 163);
        if (baseName.Contains("brick")) return System.Windows.Media.Color.FromRgb(155, 59, 59);
        if (baseName.Contains("gold")) return System.Windows.Media.Color.FromRgb(244, 196, 48);
        if (baseName.Contains("iron")) return System.Windows.Media.Color.FromRgb(216, 216, 216);
        if (baseName.Contains("diamond")) return System.Windows.Media.Color.FromRgb(93, 236, 245);
        if (baseName.Contains("emerald")) return System.Windows.Media.Color.FromRgb(46, 204, 113);
        if (baseName.Contains("redstone")) return System.Windows.Media.Color.FromRgb(230, 25, 25);
        if (baseName.Contains("lapis")) return System.Windows.Media.Color.FromRgb(30, 80, 160);
        if (baseName.Contains("quartz")) return System.Windows.Media.Color.FromRgb(234, 229, 222);
        if (baseName.Contains("obsidian") || baseName.Contains("netherite") || baseName.Contains("bedrock")) return System.Windows.Media.Color.FromRgb(40, 38, 45);
        if (baseName.Contains("wool") || baseName.Contains("concrete") || baseName.Contains("terracotta"))
        {
            if (baseName.Contains("white")) return System.Windows.Media.Color.FromRgb(240, 240, 240);
            if (baseName.Contains("orange")) return System.Windows.Media.Color.FromRgb(220, 100, 30);
            if (baseName.Contains("magenta")) return System.Windows.Media.Color.FromRgb(180, 60, 160);
            if (baseName.Contains("light_blue")) return System.Windows.Media.Color.FromRgb(100, 160, 230);
            if (baseName.Contains("yellow")) return System.Windows.Media.Color.FromRgb(230, 200, 40);
            if (baseName.Contains("lime")) return System.Windows.Media.Color.FromRgb(110, 190, 30);
            if (baseName.Contains("pink")) return System.Windows.Media.Color.FromRgb(230, 130, 160);
            if (baseName.Contains("gray")) return System.Windows.Media.Color.FromRgb(70, 70, 70);
            if (baseName.Contains("cyan")) return System.Windows.Media.Color.FromRgb(30, 130, 140);
            if (baseName.Contains("purple")) return System.Windows.Media.Color.FromRgb(120, 40, 170);
            if (baseName.Contains("blue")) return System.Windows.Media.Color.FromRgb(40, 60, 160);
            if (baseName.Contains("brown")) return System.Windows.Media.Color.FromRgb(110, 70, 40);
            if (baseName.Contains("green")) return System.Windows.Media.Color.FromRgb(60, 90, 30);
            if (baseName.Contains("red")) return System.Windows.Media.Color.FromRgb(160, 40, 40);
            if (baseName.Contains("black")) return System.Windows.Media.Color.FromRgb(25, 25, 25);
        }

        // 根据名称 hash 生成稳定的柔和颜色
        var hash = (uint)baseName.GetHashCode();
        var r = (byte)(80 + (hash & 0x7F));
        var g = (byte)(80 + ((hash >> 7) & 0x7F));
        var b = (byte)(80 + ((hash >> 14) & 0x7F));
        return System.Windows.Media.Color.FromRgb(r, g, b);
    }
}
