using Microsoft.Win32;
using PCL.Core.App;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PCL;

public partial class WindowSchematicViewer : Window
{
    private ModSchematic.SchematicModel? currentModel;
    private double zoom = 1.0;
    private Point panOffset = new(0, 0);
    private Point lastMousePos;
    private bool isDragging;

    public class MaterialItemViewModel
    {
        public string Name { get; set; } = "";
        public int Count { get; set; }
        public string CountStr => Count.ToString("N0");
        public string StackInfo { get; set; } = "";
        public SolidColorBrush ColorBrush { get; set; } = Brushes.Gray;
    }

    public WindowSchematicViewer(string? initialFilePath = null)
    {
        InitializeComponent();
        AllowDrop = true;
        Drop += WindowSchematicViewer_Drop;
        DragEnter += WindowSchematicViewer_DragEnter;

        if (!string.IsNullOrEmpty(initialFilePath) && File.Exists(initialFilePath))
        {
            LoadSchematic(initialFilePath);
        }
    }

    private void WindowSchematicViewer_DragEnter(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
            e.Effects = DragDropEffects.Copy;
        else
            e.Effects = DragDropEffects.None;
    }

    private void WindowSchematicViewer_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            var files = (string[])e.Data.GetData(DataFormats.FileDrop);
            if (files != null && files.Length > 0 && File.Exists(files[0]))
            {
                LoadSchematic(files[0]);
            }
        }
    }

    public void LoadSchematic(string filePath)
    {
        try
        {
            TxtStatus.Text = $"正在读取投影文件: {Path.GetFileName(filePath)}...";
            currentModel = ModSchematic.Load(filePath);

            TxtSchematicName.Text = currentModel.Name;
            TxtFileType.Text = currentModel.FileType;
            BadgeFileType.Visibility = Visibility.Visible;
            TxtDimensions.Text = $"尺寸: {currentModel.Width} × {currentModel.Height} × {currentModel.Length} | 实心方块: {currentModel.SolidBlocks:N0} | 总体积: {currentModel.TotalVolume:N0}";

            SliderLayer.Minimum = 1;
            SliderLayer.Maximum = Math.Max(1, currentModel.Height);
            SliderLayer.Value = Math.Max(1, currentModel.Height / 2);
            TxtLayerDisplay.Text = $"Y: {SliderLayer.Value} / {currentModel.Height}";

            TxtEmptyHint.Visibility = Visibility.Collapsed;
            ResetCanvasView();
            RefreshMaterialsList();
            RenderCurrentLayer();

            TxtStatus.Text = $"加载完成: {Path.GetFileName(filePath)} (共 {currentModel.SolidBlocks:N0} 个方块)";
            HintService.Hint($"已成功加载投影: {currentModel.Name}", HintType.Success);
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, $"加载投影文件失败: {filePath}");
            TxtStatus.Text = $"加载失败: {ex.Message}";
            HintService.Hint($"加载投影失败: {ex.Message}", HintType.Error);
        }
    }

    private void RefreshMaterialsList()
    {
        if (currentModel == null)
        {
            ListMaterials.ItemsSource = null;
            TxtMaterialKinds.Text = "种类: 0 种";
            TxtMaterialTotal.Text = "实心方块: 0 个";
            return;
        }

        var filter = TxtSearchMaterial.Text?.Trim() ?? "";
        var items = new List<MaterialItemViewModel>();

        var sorted = currentModel.MaterialCounts
            .Where(kv => string.IsNullOrEmpty(filter) || kv.Key.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(kv => kv.Value);

        foreach (var kv in sorted)
        {
            var count = kv.Value;
            var stacks = count / 64;
            var rem = count % 64;
            var stackStr = stacks > 0 ? (rem > 0 ? $"{stacks}组 + {rem}个" : $"{stacks}组") : $"{count}个";
            var color = ModSchematic.GetBlockColor(kv.Key);

            items.Add(new MaterialItemViewModel
            {
                Name = kv.Key,
                Count = count,
                StackInfo = stackStr,
                ColorBrush = new SolidColorBrush(color)
            });
        }

        ListMaterials.ItemsSource = items;
        TxtMaterialKinds.Text = $"种类: {currentModel.MaterialCounts.Count} 种";
        TxtMaterialTotal.Text = $"实心方块: {currentModel.SolidBlocks:N0} 个";
    }

    private void RenderCurrentLayer()
    {
        if (currentModel == null || currentModel.Width == 0 || currentModel.Height == 0 || currentModel.Length == 0)
        {
            SchematicCanvas.Children.Clear();
            return;
        }

        SchematicCanvas.Children.Clear();

        var layerIndex = (int)SliderLayer.Value - 1;
        if (layerIndex < 0) layerIndex = 0;
        if (layerIndex >= currentModel.Height) layerIndex = currentModel.Height - 1;

        var isCumulative = ChkCumulative.IsChecked == true;

        // 计算方块基础像素大小
        var blockSize = 16.0 * zoom;
        var canvasW = currentModel.Width * blockSize;
        var canvasH = currentModel.Length * blockSize;

        SchematicCanvas.Width = canvasW;
        SchematicCanvas.Height = canvasH;
        SchematicCanvas.Margin = new Thickness(panOffset.X, panOffset.Y, 0, 0);

        // 绘制背景网格边框
        var borderRect = new System.Windows.Shapes.Rectangle
        {
            Width = canvasW,
            Height = canvasH,
            Stroke = new SolidColorBrush(Color.FromArgb(80, 255, 255, 255)),
            StrokeThickness = 1,
            Fill = new SolidColorBrush(Color.FromArgb(30, 0, 0, 0))
        };
        Canvas.SetLeft(borderRect, 0);
        Canvas.SetTop(borderRect, 0);
        SchematicCanvas.Children.Add(borderRect);

        // 逐个渲染方块
        var startY = isCumulative ? 0 : layerIndex;
        var endY = layerIndex;

        for (var y = startY; y <= endY; y++)
        {
            var isCurrentTopLayer = (y == layerIndex);
            var opacity = isCurrentTopLayer ? 1.0 : 0.35;

            for (var x = 0; x < currentModel.Width; x++)
            for (var z = 0; z < currentModel.Length; z++)
            {
                var palIdx = currentModel.BlockGrid[x, y, z];
                if (palIdx < 0 || palIdx >= currentModel.Palette.Count) continue;
                var blockState = currentModel.Palette[palIdx];
                var baseName = ModSchematic.GetBaseBlockName(blockState);

                if (ModSchematic.IsAirBlock(baseName)) continue;

                var blockColor = ModSchematic.GetBlockColor(baseName);
                var rect = new System.Windows.Shapes.Rectangle
                {
                    Width = blockSize,
                    Height = blockSize,
                    Fill = new SolidColorBrush(blockColor) { Opacity = opacity },
                    Stroke = blockSize > 6 ? new SolidColorBrush(Color.FromArgb(40, 0, 0, 0)) : null,
                    StrokeThickness = 0.5,
                    Tag = new Tuple<int, int, int, string>(x, y, z, blockState)
                };

                Canvas.SetLeft(rect, x * blockSize);
                Canvas.SetTop(rect, z * blockSize);
                SchematicCanvas.Children.Add(rect);
            }
        }
    }

    private void ResetCanvasView()
    {
        zoom = 1.0;
        panOffset = new Point(0, 0);
        RenderCurrentLayer();
    }

    private void SliderLayer_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (currentModel != null)
        {
            TxtLayerDisplay.Text = $"Y: {(int)SliderLayer.Value} / {currentModel.Height}";
            RenderCurrentLayer();
        }
    }

    private void ChkCumulative_Changed(object sender, RoutedEventArgs e)
    {
        RenderCurrentLayer();
    }

    private void BtnResetView_Click(object sender, MouseButtonEventArgs e)
    {
        ResetCanvasView();
    }

    private void TxtSearchMaterial_TextChanged(object sender, TextChangedEventArgs e)
    {
        RefreshMaterialsList();
    }

    private void CanvasContainer_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (currentModel == null) return;
        if (e.Delta > 0)
            zoom = Math.Min(5.0, zoom * 1.15);
        else
            zoom = Math.Max(0.15, zoom / 1.15);

        RenderCurrentLayer();
    }

    private void CanvasContainer_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed || e.MiddleButton == MouseButtonState.Pressed)
        {
            isDragging = true;
            lastMousePos = e.GetPosition(CanvasContainer);
            CanvasContainer.CaptureMouse();
        }
    }

    private void CanvasContainer_MouseMove(object sender, MouseEventArgs e)
    {
        var currentPos = e.GetPosition(CanvasContainer);

        if (isDragging)
        {
            var deltaX = currentPos.X - lastMousePos.X;
            var deltaY = currentPos.Y - lastMousePos.Y;
            panOffset = new Point(panOffset.X + deltaX, panOffset.Y + deltaY);
            lastMousePos = currentPos;
            SchematicCanvas.Margin = new Thickness(panOffset.X, panOffset.Y, 0, 0);
        }

        // 方块悬停探测
        if (currentModel != null && e.Source is System.Windows.Shapes.Rectangle rect && rect.Tag is Tuple<int, int, int, string> info)
        {
            TxtStatus.Text = $"📍 坐标: X={info.Item1}, Y={info.Item2 + 1}, Z={info.Item3} | 方块: {info.Item4}";
        }
    }

    private void CanvasContainer_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (isDragging)
        {
            isDragging = false;
            CanvasContainer.ReleaseMouseCapture();
        }
    }

    private void BtnOpenFile_Click(object sender, MouseButtonEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择 Minecraft 投影或结构文件",
            Filter = "Minecraft 投影文件 (*.litematic;*.schem;*.schematic;*.nbt)|*.litematic;*.schem;*.schematic;*.nbt|Litematica 投影 (*.litematic)|*.litematic|Sponge 结构 (*.schem)|*.schem|经典 Schematic (*.schematic)|*.schematic|原版结构文件 (*.nbt)|*.nbt|所有文件 (*.*)|*.*"
        };

        if (dialog.ShowDialog() == true)
        {
            LoadSchematic(dialog.FileName);
        }
    }

    private void BtnSaveLitematic_Click(object sender, MouseButtonEventArgs e)
    {
        if (currentModel == null)
        {
            HintService.Hint("请先打开一个投影文件！", HintType.Error);
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "导出为 Litematica 投影文件",
            Filter = "Litematica 投影 (*.litematic)|*.litematic",
            FileName = $"{currentModel.Name}.litematic"
        };

        if (dialog.ShowDialog() == true)
        {
            try
            {
                ModSchematic.ExportToLitematic(currentModel, dialog.FileName);
                HintService.Hint($"成功导出 Litematica 投影: {Path.GetFileName(dialog.FileName)}", HintType.Success);
            }
            catch (Exception ex)
            {
                ModBase.Log(ex, "导出 Litematic 失败");
                HintService.Hint($"导出失败: {ex.Message}", HintType.Error);
            }
        }
    }

    private void BtnSaveSchem_Click(object sender, MouseButtonEventArgs e)
    {
        if (currentModel == null)
        {
            HintService.Hint("请先打开一个投影文件！", HintType.Error);
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "导出为 Sponge Schem 文件",
            Filter = "Sponge 结构 (*.schem)|*.schem",
            FileName = $"{currentModel.Name}.schem"
        };

        if (dialog.ShowDialog() == true)
        {
            try
            {
                ModSchematic.ExportToSchem(currentModel, dialog.FileName);
                HintService.Hint($"成功导出 Sponge Schem: {Path.GetFileName(dialog.FileName)}", HintType.Success);
            }
            catch (Exception ex)
            {
                ModBase.Log(ex, "导出 Schem 失败");
                HintService.Hint($"导出失败: {ex.Message}", HintType.Error);
            }
        }
    }

    private void BtnRotateCW_Click(object sender, MouseButtonEventArgs e)
    {
        if (currentModel == null) return;
        currentModel.RotateClockwise90();
        TxtDimensions.Text = $"尺寸: {currentModel.Width} × {currentModel.Height} × {currentModel.Length} | 实心方块: {currentModel.SolidBlocks:N0} | 总体积: {currentModel.TotalVolume:N0}";
        RenderCurrentLayer();
        HintService.Hint("投影已顺时针旋转 90°", HintType.Success);
    }

    private void BtnRotateCCW_Click(object sender, MouseButtonEventArgs e)
    {
        if (currentModel == null) return;
        currentModel.RotateCounterClockwise90();
        TxtDimensions.Text = $"尺寸: {currentModel.Width} × {currentModel.Height} × {currentModel.Length} | 实心方块: {currentModel.SolidBlocks:N0} | 总体积: {currentModel.TotalVolume:N0}";
        RenderCurrentLayer();
        HintService.Hint("投影已逆时针旋转 90°", HintType.Success);
    }

    private void BtnMirrorX_Click(object sender, MouseButtonEventArgs e)
    {
        if (currentModel == null) return;
        currentModel.MirrorX();
        RenderCurrentLayer();
        HintService.Hint("投影已沿 X 轴水平镜像翻转", HintType.Success);
    }

    private void BtnMirrorZ_Click(object sender, MouseButtonEventArgs e)
    {
        if (currentModel == null) return;
        currentModel.MirrorZ();
        RenderCurrentLayer();
        HintService.Hint("投影已沿 Z 轴镜像翻转", HintType.Success);
    }

    private void BtnReplaceBlock_Click(object sender, MouseButtonEventArgs e)
    {
        if (currentModel == null)
        {
            HintService.Hint("请先打开一个投影文件！", HintType.Error);
            return;
        }

        var oldName = TxtOldBlock.Text?.Trim();
        var newName = TxtNewBlock.Text?.Trim();

        if (string.IsNullOrEmpty(oldName) || string.IsNullOrEmpty(newName))
        {
            HintService.Hint("请输入正确的原方块与目标方块名称！", HintType.Error);
            return;
        }

        var count = currentModel.ReplaceBlock(oldName, newName);
        RefreshMaterialsList();
        RenderCurrentLayer();
        HintService.Hint($"已成功将 {count:N0} 个 {oldName} 替换为 {newName}！", HintType.Success);
    }

    private void BtnClearFluids_Click(object sender, MouseButtonEventArgs e)
    {
        if (currentModel == null) return;
        var count = currentModel.ReplaceBlock("water", "air");
        count += currentModel.ReplaceBlock("flowing_water", "air");
        count += currentModel.ReplaceBlock("lava", "air");
        count += currentModel.ReplaceBlock("flowing_lava", "air");

        RefreshMaterialsList();
        RenderCurrentLayer();
        HintService.Hint($"已清除 {count:N0} 个流体方块！", HintType.Success);
    }

    private void BtnExportToInstance_Click(object sender, MouseButtonEventArgs e)
    {
        if (currentModel == null)
        {
            HintService.Hint("请先打开一个投影文件！", HintType.Error);
            return;
        }

        try
        {
            var mcPath = PageInstanceLeft.McInstance?.PathIndie ?? ModInstanceList.McMcInstanceSelected?.PathIndie ?? ModBase.exePath;
            var schemDir = Path.Combine(mcPath, "schematics");
            if (!Directory.Exists(schemDir)) Directory.CreateDirectory(schemDir);

            var targetPath = Path.Combine(schemDir, $"{currentModel.Name}.litematic");
            ModSchematic.ExportToLitematic(currentModel, targetPath);

            HintService.Hint($"已成功同步保存至当前实例投影文件夹:\n{targetPath}", HintType.Success);
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "同步至实例目录失败");
            HintService.Hint($"同步失败: {ex.Message}", HintType.Error);
        }
    }

    private void BtnCopyMaterials_Click(object sender, MouseButtonEventArgs e)
    {
        if (currentModel == null)
        {
            HintService.Hint("请先打开一个投影文件！", HintType.Error);
            return;
        }

        var text = currentModel.GenerateMaterialsText();
        ModBase.ClipboardSet(text, false);
        HintService.Hint("材料清单已复制到剪贴板！", HintType.Success);
    }

    private void BtnExportTxt_Click(object sender, MouseButtonEventArgs e)
    {
        if (currentModel == null)
        {
            HintService.Hint("请先打开一个投影文件！", HintType.Error);
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "导出材料统计清单",
            Filter = "文本文件 (*.txt)|*.txt",
            FileName = $"{currentModel.Name}_材料清单.txt"
        };

        if (dialog.ShowDialog() == true)
        {
            File.WriteAllText(dialog.FileName, currentModel.GenerateMaterialsText(), System.Text.Encoding.UTF8);
            HintService.Hint($"材料清单已导出至: {Path.GetFileName(dialog.FileName)}", HintType.Success);
        }
    }
}
