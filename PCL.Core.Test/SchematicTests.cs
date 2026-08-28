using Microsoft.VisualStudio.TestTools.UnitTesting;
using PCL;
using System;
using System.IO;

namespace PCL.Core.Test;

[TestClass]
public class SchematicTests
{
    [TestMethod]
    public void TestMaterialCalculation()
    {
        var model = new ModSchematic.SchematicModel
        {
            Width = 2,
            Height = 2,
            Length = 2,
            Palette = new() { "minecraft:air", "minecraft:stone", "minecraft:oak_planks" },
            BlockGrid = new int[2, 2, 2]
        };

        // 填充方块
        model.BlockGrid[0, 0, 0] = 1; // stone
        model.BlockGrid[0, 0, 1] = 1; // stone
        model.BlockGrid[0, 1, 0] = 2; // oak_planks
        model.BlockGrid[0, 1, 1] = 0; // air
        model.BlockGrid[1, 0, 0] = 1; // stone
        model.BlockGrid[1, 0, 1] = 2; // oak_planks
        model.BlockGrid[1, 1, 0] = 0; // air
        model.BlockGrid[1, 1, 1] = 0; // air

        model.RecalculateMaterials();

        Assert.AreEqual(8, model.TotalBlocks);
        Assert.AreEqual(5, model.SolidBlocks);
        Assert.AreEqual(3, model.MaterialCounts["minecraft:stone"]);
        Assert.AreEqual(2, model.MaterialCounts["minecraft:oak_planks"]);

        var summary = model.GenerateMaterialsText();
        Assert.IsTrue(summary.Contains("minecraft:stone"));
        Assert.IsTrue(summary.Contains("minecraft:oak_planks"));
    }

    [TestMethod]
    public void TestBlockReplacement()
    {
        var model = new ModSchematic.SchematicModel
        {
            Width = 2,
            Height = 1,
            Length = 2,
            Palette = new() { "minecraft:air", "minecraft:dirt" },
            BlockGrid = new int[2, 1, 2]
        };

        model.BlockGrid[0, 0, 0] = 1;
        model.BlockGrid[0, 0, 1] = 1;
        model.BlockGrid[1, 0, 0] = 1;
        model.BlockGrid[1, 0, 1] = 0;

        int replaced = model.ReplaceBlock("dirt", "glass");
        Assert.AreEqual(3, replaced);

        model.RecalculateMaterials();
        Assert.IsFalse(model.MaterialCounts.ContainsKey("minecraft:dirt"));
        Assert.IsTrue(model.MaterialCounts.ContainsKey("minecraft:glass"));
        Assert.AreEqual(3, model.MaterialCounts["minecraft:glass"]);
    }

    [TestMethod]
    public void TestRotateAndMirror()
    {
        var model = new ModSchematic.SchematicModel
        {
            Width = 3,
            Height = 1,
            Length = 2,
            Palette = new() { "minecraft:air", "minecraft:stone", "minecraft:oak_stairs[facing=north]" },
            BlockGrid = new int[3, 1, 2]
        };

        // 原尺寸 3 x 1 x 2
        model.BlockGrid[0, 0, 0] = 2; // oak_stairs facing north
        model.BlockGrid[2, 0, 1] = 1; // stone

        // 顺时针旋转 90 度后，尺寸变为 2 x 1 x 3
        model.RotateClockwise90();

        Assert.AreEqual(2, model.Width);
        Assert.AreEqual(1, model.Height);
        Assert.AreEqual(3, model.Length);

        // 旋转后楼梯朝向应变为 east
        var stairState = model.Palette[model.BlockGrid[1, 0, 0]];
        Assert.IsTrue(stairState.Contains("facing=east"));

        // 镜像翻转
        model.MirrorX();
        Assert.AreEqual(2, model.Width);
    }

    [TestMethod]
    public void TestRealWorldLitematicFilesIfExist()
    {
        string schemDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            ".minecraft", "versions", "1.21.11-Fabric", "schematics");

        if (Directory.Exists(schemDir))
        {
            var files = Directory.GetFiles(schemDir, "*.litematic");
            foreach (var file in files)
            {
                var model = ModSchematic.Load(file);
                Assert.IsNotNull(model);
                Assert.IsTrue(model.Width > 0);
                Assert.IsTrue(model.Height > 0);
                Assert.IsTrue(model.Length > 0);
                Assert.IsTrue(model.Palette.Count > 0);

                // 测试导出为 .litematic
                string tempOut = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.litematic");
                try
                {
                    ModSchematic.ExportToLitematic(model, tempOut);
                    Assert.IsTrue(File.Exists(tempOut));

                    // 重新读回导出的文件，验证数据一致性
                    var reloaded = ModSchematic.Load(tempOut);
                    Assert.AreEqual(model.Width, reloaded.Width);
                    Assert.AreEqual(model.Height, reloaded.Height);
                    Assert.AreEqual(model.Length, reloaded.Length);
                    Assert.AreEqual(model.SolidBlocks, reloaded.SolidBlocks);
                }
                finally
                {
                    if (File.Exists(tempOut)) File.Delete(tempOut);
                }
            }
        }
    }
}
