using Microsoft.Win32;
using PCL.Core.App;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace PCL;

public partial class WindowSchematicViewer : Window
{
    private bool isInitialized;
    private ModSchematic.SchematicModel? currentModel;

    // 3D 摄像机轨道参数 (Spherical Orbit Coordinates)
    private Point3D targetCenter = new(0, 0, 0);
    private double cameraDistance = 35.0;
    private double cameraYaw = Math.PI / 4.0;      // 水平角 θ (45°)
    private double cameraPitch = Math.PI / 6.0;    // 仰角 φ (30°)
    private Point lastMousePos;
    private bool isLeftDragging;
    private bool isRightDragging;

    // 3D 测距状态
    private Point3D? measurePointA;
    private Point3D? measurePointB;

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
        isInitialized = true;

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

    public async void LoadSchematic(string filePath)
    {
        try
        {
            if (TxtStatus != null) TxtStatus.Text = $"正在读取投影文件: {Path.GetFileName(filePath)}...";
            currentModel = await Task.Run(() => ModSchematic.Load(filePath));

            if (TxtSchematicName != null) TxtSchematicName.Text = currentModel.Name;
            if (TxtFileType != null) TxtFileType.Text = currentModel.FileType;
            if (BadgeFileType != null) BadgeFileType.Visibility = Visibility.Visible;
            if (TxtDimensions != null) TxtDimensions.Text = $"尺寸: {currentModel.Width} × {currentModel.Height} × {currentModel.Length} | 实心方块: {currentModel.SolidBlocks:N0} | 总体积: {currentModel.TotalVolume:N0}";

            if (SliderLayer != null)
            {
                SliderLayer.Minimum = 1;
                SliderLayer.Maximum = Math.Max(1, currentModel.Height);
                SliderLayer.Value = currentModel.Height;
            }
            UpdateLayerDisplay();

            if (PanelEmptyHint != null) PanelEmptyHint.Visibility = Visibility.Collapsed;
            ResetCameraToModel();
            RefreshMaterialsList();
            await Rebuild3DSceneAsync();

            if (TxtStatus != null) TxtStatus.Text = $"已加载: {Path.GetFileName(filePath)} (共 {currentModel.SolidBlocks:N0} 个方块)";
            HintService.Hint($"已成功加载 3D 投影: {currentModel.Name}", HintType.Success);
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, $"加载投影文件失败: {filePath}");
            if (TxtStatus != null) TxtStatus.Text = $"加载失败: {ex.Message}";
            HintService.Hint($"加载投影失败: {ex.Message}", HintType.Error);
        }
    }

    #region 3D 场景与网格烘焙 (3D Meshing & Rendering Pipeline)

    private async Task Rebuild3DSceneAsync()
    {
        if (!isInitialized || currentModel == null || currentModel.Width == 0 || currentModel.Height == 0 || currentModel.Length == 0)
        {
            if (SceneModelVisual != null) SceneModelVisual.Content = null;
            if (SceneBoundsVisual != null) SceneBoundsVisual.Content = null;
            if (SceneGridVisual != null) SceneGridVisual.Content = null;
            return;
        }

        var model = currentModel;
        var isAllLayers = ChkAllLayers?.IsChecked == true;
        var maxLayer = SliderLayer != null ? (int)SliderLayer.Value - 1 : model.Height - 1;
        var isCumulative = ChkCumulative?.IsChecked == true;
        var spacing = SliderSpacing?.Value ?? 0;
        var showFluids = ChkShowFluids?.IsChecked == true;

        int totalVertices = 0;
        int totalFaces = 0;

        try
        {
            var modelGroup = await Task.Run(() =>
            {
                var group = new Model3DGroup();
                var paletteMeshes = new Dictionary<int, MeshGeometry3D>();

                int w = model.Width;
                int h = model.Height;
                int l = model.Length;

                int startY = isAllLayers ? 0 : (isCumulative ? 0 : maxLayer);
                int endY = isAllLayers ? h - 1 : maxLayer;
                if (startY < 0) startY = 0;
                if (endY >= h) endY = h - 1;

                for (int y = startY; y <= endY; y++)
                {
                    double renderY = y * (1.0 + spacing);

                    for (int x = 0; x < w; x++)
                    for (int z = 0; z < l; z++)
                    {
                        int palIdx = model.BlockGrid[x, y, z];
                        if (palIdx < 0 || palIdx >= model.Palette.Count) continue;

                        string blockState = model.Palette[palIdx];
                        string baseName = ModSchematic.GetBaseBlockName(blockState);
                        if (ModSchematic.IsAirBlock(baseName)) continue;

                        bool isFluid = baseName.Contains("water") || baseName.Contains("lava");
                        if (!showFluids && isFluid) continue;

                        // 检查 6 个方向邻居是否遮挡面 (Face Culling & Occlusion)
                        bool up = (y == h - 1) || IsTransparentOrAir(model, x, y + 1, z, showFluids);
                        bool down = (y == 0) || IsTransparentOrAir(model, x, y - 1, z, showFluids);
                        bool north = (z == 0) || IsTransparentOrAir(model, x, y, z - 1, showFluids);
                        bool south = (z == l - 1) || IsTransparentOrAir(model, x, y, z + 1, showFluids);
                        bool west = (x == 0) || IsTransparentOrAir(model, x - 1, y, z, showFluids);
                        bool east = (x == w - 1) || IsTransparentOrAir(model, x + 1, y, z, showFluids);

                        if (!up && !down && !north && !south && !west && !east) continue;

                        if (!paletteMeshes.TryGetValue(palIdx, out var mesh))
                        {
                            mesh = new MeshGeometry3D();
                            paletteMeshes[palIdx] = mesh;
                        }

                        // 烘焙各朝向面
                        if (up) AddQuad(mesh, new Point3D(x, renderY + 1, z), new Point3D(x + 1, renderY + 1, z), new Point3D(x + 1, renderY + 1, z + 1), new Point3D(x, renderY + 1, z + 1), new Vector3D(0, 1, 0));
                        if (down) AddQuad(mesh, new Point3D(x, renderY, z + 1), new Point3D(x + 1, renderY, z + 1), new Point3D(x + 1, renderY, z), new Point3D(x, renderY, z), new Vector3D(0, -1, 0));
                        if (north) AddQuad(mesh, new Point3D(x + 1, renderY, z), new Point3D(x + 1, renderY + 1, z), new Point3D(x, renderY + 1, z), new Point3D(x, renderY, z), new Vector3D(0, 0, -1));
                        if (south) AddQuad(mesh, new Point3D(x, renderY, z + 1), new Point3D(x, renderY + 1, z + 1), new Point3D(x + 1, renderY + 1, z + 1), new Point3D(x + 1, renderY, z + 1), new Vector3D(0, 0, 1));
                        if (west) AddQuad(mesh, new Point3D(x, renderY, z), new Point3D(x, renderY + 1, z), new Point3D(x, renderY + 1, z + 1), new Point3D(x, renderY, z + 1), new Vector3D(-1, 0, 0));
                        if (east) AddQuad(mesh, new Point3D(x + 1, renderY, z + 1), new Point3D(x + 1, renderY + 1, z + 1), new Point3D(x + 1, renderY + 1, z), new Point3D(x + 1, renderY, z), new Vector3D(1, 0, 0));
                    }
                }

                // 生成 GeometryModel3D
                foreach (var kv in paletteMeshes)
                {
                    var mesh = kv.Value;
                    if (mesh.Positions.Count == 0) continue;

                    mesh.Freeze();

                    string blockState = model.Palette[kv.Key];
                    string baseName = ModSchematic.GetBaseBlockName(blockState);
                    Color color = ModSchematic.GetBlockColor(baseName);

                    bool isGlass = baseName.Contains("glass") || baseName.Contains("ice");
                    if (isGlass) color.A = 160;

                    var brush = new SolidColorBrush(color);
                    brush.Freeze();

                    var material = new DiffuseMaterial(brush);
                    material.Freeze();

                    var geoModel = new GeometryModel3D(mesh, material)
                    {
                        BackMaterial = isGlass ? material : null
                    };
                    geoModel.Freeze();
                    group.Children.Add(geoModel);

                    totalVertices += mesh.Positions.Count;
                    totalFaces += mesh.TriangleIndices.Count / 3;
                }

                group.Freeze();
                return group;
            });

            if (SceneModelVisual != null) SceneModelVisual.Content = modelGroup;
            if (TxtRenderStats != null) TxtRenderStats.Text = $"顶点: {totalVertices:N0} | 面数: {totalFaces:N0}";

            RebuildAuxiliaryVisuals();
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "构建 3D 视口网格失败");
        }
    }

    private static bool IsTransparentOrAir(ModSchematic.SchematicModel model, int x, int y, int z, bool showFluids)
    {
        int palIdx = model.BlockGrid[x, y, z];
        if (palIdx < 0 || palIdx >= model.Palette.Count) return true;

        string name = ModSchematic.GetBaseBlockName(model.Palette[palIdx]);
        if (ModSchematic.IsAirBlock(name)) return true;
        if (!showFluids && (name.Contains("water") || name.Contains("lava"))) return true;
        if (name.Contains("glass") || name.Contains("leaves") || name.Contains("slab") || name.Contains("stairs") || name.Contains("fence") || name.Contains("door") || name.Contains("trapdoor")) return true;

        return false;
    }

    private static void AddQuad(MeshGeometry3D mesh, Point3D p0, Point3D p1, Point3D p2, Point3D p3, Vector3D normal)
    {
        int baseIdx = mesh.Positions.Count;
        mesh.Positions.Add(p0);
        mesh.Positions.Add(p1);
        mesh.Positions.Add(p2);
        mesh.Positions.Add(p3);

        mesh.Normals.Add(normal);
        mesh.Normals.Add(normal);
        mesh.Normals.Add(normal);
        mesh.Normals.Add(normal);

        mesh.TriangleIndices.Add(baseIdx);
        mesh.TriangleIndices.Add(baseIdx + 1);
        mesh.TriangleIndices.Add(baseIdx + 2);

        mesh.TriangleIndices.Add(baseIdx);
        mesh.TriangleIndices.Add(baseIdx + 2);
        mesh.TriangleIndices.Add(baseIdx + 3);
    }

    private void RebuildAuxiliaryVisuals()
    {
        if (!isInitialized || currentModel == null) return;

        // 1. 3D 包围盒 (Bounding Box)
        if (ChkShowBounds?.IsChecked == true && SceneBoundsVisual != null)
        {
            var boundsGroup = new Model3DGroup();
            double spacing = SliderSpacing?.Value ?? 0;
            double w = currentModel.Width;
            double h = currentModel.Height * (1.0 + spacing);
            double l = currentModel.Length;

            var boxMesh = new MeshGeometry3D();
            AddWireBox(boxMesh, new Point3D(0, 0, 0), new Point3D(w, h, l), 0.08);
            boxMesh.Freeze();

            var boxMat = new DiffuseMaterial(new SolidColorBrush(Color.FromArgb(180, 255, 255, 255)));
            boxMat.Freeze();
            boundsGroup.Children.Add(new GeometryModel3D(boxMesh, boxMat));
            boundsGroup.Freeze();
            SceneBoundsVisual.Content = boundsGroup;
        }
        else if (SceneBoundsVisual != null)
        {
            SceneBoundsVisual.Content = null;
        }

        // 2. 地面网格 (Ground Grid)
        if (ChkShowGrid?.IsChecked == true && SceneGridVisual != null)
        {
            var gridGroup = new Model3DGroup();
            var gridMesh = new MeshGeometry3D();
            int maxDim = Math.Max(currentModel.Width, currentModel.Length) + 10;

            for (int i = -5; i <= maxDim; i += 2)
            {
                AddLine3D(gridMesh, new Point3D(i, -0.01, -5), new Point3D(i, -0.01, maxDim), 0.04);
                AddLine3D(gridMesh, new Point3D(-5, -0.01, i), new Point3D(maxDim, -0.01, i), 0.04);
            }
            gridMesh.Freeze();
            var gridMat = new DiffuseMaterial(new SolidColorBrush(Color.FromArgb(80, 100, 120, 150)));
            gridMat.Freeze();
            gridGroup.Children.Add(new GeometryModel3D(gridMesh, gridMat));
            gridGroup.Freeze();
            SceneGridVisual.Content = gridGroup;
        }
        else if (SceneGridVisual != null)
        {
            SceneGridVisual.Content = null;
        }

        UpdateMeasureVisual();
    }

    private static void AddWireBox(MeshGeometry3D mesh, Point3D min, Point3D max, double thickness)
    {
        // 底部 4 边
        AddLine3D(mesh, new Point3D(min.X, min.Y, min.Z), new Point3D(max.X, min.Y, min.Z), thickness);
        AddLine3D(mesh, new Point3D(max.X, min.Y, min.Z), new Point3D(max.X, min.Y, max.Z), thickness);
        AddLine3D(mesh, new Point3D(max.X, min.Y, max.Z), new Point3D(min.X, min.Y, max.Z), thickness);
        AddLine3D(mesh, new Point3D(min.X, min.Y, max.Z), new Point3D(min.X, min.Y, min.Z), thickness);

        // 顶部 4 边
        AddLine3D(mesh, new Point3D(min.X, max.Y, min.Z), new Point3D(max.X, max.Y, min.Z), thickness);
        AddLine3D(mesh, new Point3D(max.X, max.Y, min.Z), new Point3D(max.X, max.Y, max.Z), thickness);
        AddLine3D(mesh, new Point3D(max.X, max.Y, max.Z), new Point3D(min.X, max.Y, max.Z), thickness);
        AddLine3D(mesh, new Point3D(min.X, max.Y, max.Z), new Point3D(min.X, max.Y, min.Z), thickness);

        // 垂直 4 边
        AddLine3D(mesh, new Point3D(min.X, min.Y, min.Z), new Point3D(min.X, max.Y, min.Z), thickness);
        AddLine3D(mesh, new Point3D(max.X, min.Y, min.Z), new Point3D(max.X, max.Y, min.Z), thickness);
        AddLine3D(mesh, new Point3D(max.X, min.Y, max.Z), new Point3D(max.X, max.Y, max.Z), thickness);
        AddLine3D(mesh, new Point3D(min.X, min.Y, max.Z), new Point3D(min.X, max.Y, max.Z), thickness);
    }

    private static void AddLine3D(MeshGeometry3D mesh, Point3D p1, Point3D p2, double thickness)
    {
        Vector3D dir = p2 - p1;
        double len = dir.Length;
        if (len < 0.0001) return;

        dir.Normalize();
        Vector3D up = Math.Abs(dir.Y) < 0.9 ? new Vector3D(0, 1, 0) : new Vector3D(1, 0, 0);
        Vector3D side = Vector3D.CrossProduct(dir, up);
        side.Normalize();
        side *= thickness / 2.0;
        up = Vector3D.CrossProduct(side, dir);
        up.Normalize();
        up *= thickness / 2.0;

        Point3D a1 = p1 - side - up;
        Point3D a2 = p1 + side - up;
        Point3D a3 = p1 + side + up;
        Point3D a4 = p1 - side + up;

        Point3D b1 = p2 - side - up;
        Point3D b2 = p2 + side - up;
        Point3D b3 = p2 + side + up;
        Point3D b4 = p2 - side + up;

        AddQuad(mesh, a1, a2, b2, b1, -up);
        AddQuad(mesh, a2, a3, b3, b2, side);
        AddQuad(mesh, a3, a4, b4, b3, up);
        AddQuad(mesh, a4, a1, b1, b4, -side);
    }

    private void UpdateMeasureVisual()
    {
        if (!isInitialized) return;

        if (measurePointA != null && measurePointB != null && SceneMeasureVisual != null)
        {
            var measureGroup = new Model3DGroup();
            var mesh = new MeshGeometry3D();
            AddLine3D(mesh, measurePointA.Value, measurePointB.Value, 0.12);
            mesh.Freeze();

            var mat = new DiffuseMaterial(new SolidColorBrush(Colors.Cyan));
            mat.Freeze();
            measureGroup.Children.Add(new GeometryModel3D(mesh, mat));
            measureGroup.Freeze();
            SceneMeasureVisual.Content = measureGroup;

            // 更新测距信息浮层
            double dx = Math.Abs(measurePointB.Value.X - measurePointA.Value.X);
            double dy = Math.Abs(measurePointB.Value.Y - measurePointA.Value.Y);
            double dz = Math.Abs(measurePointB.Value.Z - measurePointA.Value.Z);
            double dist = Math.Sqrt(dx * dx + dy * dy + dz * dz);

            if (TxtMeasureDistance != null) TxtMeasureDistance.Text = $"直线距离: {dist:F2} 格";
            if (TxtMeasureDelta != null) TxtMeasureDelta.Text = $"跨度: ΔX={dx:F0}, ΔY={dy:F0}, ΔZ={dz:F0}";
            if (CardMeasureInfo != null) CardMeasureInfo.Visibility = Visibility.Visible;
        }
        else if (measurePointA != null)
        {
            if (TxtMeasureDistance != null) TxtMeasureDistance.Text = "已选起点，请点击 3D 方块选择终点...";
            if (TxtMeasureDelta != null) TxtMeasureDelta.Text = $"起点: ({measurePointA.Value.X:F0}, {measurePointA.Value.Y:F0}, {measurePointA.Value.Z:F0})";
            if (CardMeasureInfo != null) CardMeasureInfo.Visibility = Visibility.Visible;
            if (SceneMeasureVisual != null) SceneMeasureVisual.Content = null;
        }
        else
        {
            if (CardMeasureInfo != null) CardMeasureInfo.Visibility = Visibility.Collapsed;
            if (SceneMeasureVisual != null) SceneMeasureVisual.Content = null;
        }
    }

    #endregion

    #region 3D 相机与鼠标轨道交互 (OrbitControls)

    private void UpdateCameraPosition()
    {
        if (MainCamera == null) return;

        double x = targetCenter.X + cameraDistance * Math.Cos(cameraPitch) * Math.Sin(cameraYaw);
        double y = targetCenter.Y + cameraDistance * Math.Sin(cameraPitch);
        double z = targetCenter.Z + cameraDistance * Math.Cos(cameraPitch) * Math.Cos(cameraYaw);

        MainCamera.Position = new Point3D(x, y, z);
        MainCamera.LookDirection = new Vector3D(targetCenter.X - x, targetCenter.Y - y, targetCenter.Z - z);
    }

    private void ResetCameraToModel()
    {
        if (currentModel == null) return;

        targetCenter = new Point3D(currentModel.Width / 2.0, currentModel.Height / 2.0, currentModel.Length / 2.0);
        double maxDim = Math.Max(currentModel.Width, Math.Max(currentModel.Height, currentModel.Length));
        cameraDistance = Math.Max(15.0, maxDim * 1.6);
        cameraYaw = Math.PI / 4.0;
        cameraPitch = Math.PI / 6.0;

        UpdateCameraPosition();
    }

    private void Viewport_MouseDown(object sender, MouseButtonEventArgs e)
    {
        InteractionOverlay.Focus();
        lastMousePos = e.GetPosition(InteractionOverlay);

        if (e.LeftButton == MouseButtonState.Pressed)
        {
            isLeftDragging = true;
            InteractionOverlay.CaptureMouse();

            // 射线探测点击的 3D 方块
            PerformRaycastHitTest(lastMousePos);
        }
        else if (e.RightButton == MouseButtonState.Pressed || e.MiddleButton == MouseButtonState.Pressed)
        {
            isRightDragging = true;
            InteractionOverlay.CaptureMouse();
        }
    }

    private void Viewport_MouseMove(object sender, MouseEventArgs e)
    {
        var currentPos = e.GetPosition(InteractionOverlay);
        double deltaX = currentPos.X - lastMousePos.X;
        double deltaY = currentPos.Y - lastMousePos.Y;
        lastMousePos = currentPos;

        if (isLeftDragging)
        {
            // 3D 旋转 (Orbit Rotate)
            cameraYaw += deltaX * 0.008;
            cameraPitch -= deltaY * 0.008;
            cameraPitch = Math.Clamp(cameraPitch, -Math.PI / 2.05, Math.PI / 2.05);

            UpdateCameraPosition();
        }
        else if (isRightDragging)
        {
            // 3D 平移 (Pan)
            double panFactor = cameraDistance * 0.0015;
            Vector3D right = new(Math.Cos(cameraYaw), 0, -Math.Sin(cameraYaw));
            Vector3D up = new(-Math.Sin(cameraPitch) * Math.Sin(cameraYaw), Math.Cos(cameraPitch), -Math.Sin(cameraPitch) * Math.Cos(cameraYaw));

            targetCenter -= right * deltaX * panFactor;
            targetCenter += up * deltaY * panFactor;

            UpdateCameraPosition();
        }
    }

    private void Viewport_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (isLeftDragging || isRightDragging)
        {
            isLeftDragging = false;
            isRightDragging = false;
            InteractionOverlay.ReleaseMouseCapture();
        }
    }

    private void Viewport_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Delta > 0)
            cameraDistance = Math.Max(2.0, cameraDistance * 0.85);
        else
            cameraDistance = Math.Min(500.0, cameraDistance * 1.15);

        UpdateCameraPosition();
    }

    private void PerformRaycastHitTest(Point mousePt)
    {
        if (!isInitialized || currentModel == null || SchematicViewport == null || MainCamera == null) return;

        try
        {
            HitTestResult hitResult = VisualTreeHelper.HitTest(SchematicViewport, mousePt);

            if (hitResult is RayMeshGeometry3DHitTestResult meshHit && meshHit.MeshHit != null)
            {
                Point3D hitPt = meshHit.PointHit;
                Vector3D normal = new(0, 1, 0);

                if (meshHit.MeshHit.Normals != null &&
                    meshHit.MeshHit.Normals.Count > meshHit.VertexIndex1 &&
                    meshHit.MeshHit.Normals.Count > meshHit.VertexIndex2 &&
                    meshHit.MeshHit.Normals.Count > meshHit.VertexIndex3)
                {
                    normal = meshHit.VertexWeight1 * meshHit.MeshHit.Normals[meshHit.VertexIndex1]
                           + meshHit.VertexWeight2 * meshHit.MeshHit.Normals[meshHit.VertexIndex2]
                           + meshHit.VertexWeight3 * meshHit.MeshHit.Normals[meshHit.VertexIndex3];
                    if (normal.LengthSquared > 0.0001) normal.Normalize();
                }

                // 将命中点回推到方块中心整数坐标
                Point3D insidePt = hitPt - normal * 0.1;
                double spacing = SliderSpacing?.Value ?? 0;
                int bx = (int)Math.Floor(insidePt.X);
                int by = (int)Math.Floor(insidePt.Y / (1.0 + spacing));
                int bz = (int)Math.Floor(insidePt.Z);

                if (bx >= 0 && bx < currentModel.Width && by >= 0 && by < currentModel.Height && bz >= 0 && bz < currentModel.Length)
                {
                    int palIdx = currentModel.BlockGrid[bx, by, bz];
                    string blockState = (palIdx >= 0 && palIdx < currentModel.Palette.Count) ? currentModel.Palette[palIdx] : "minecraft:air";

                    if (TxtStatus != null) TxtStatus.Text = $"🎯 探测到方块: {blockState} | 坐标: ({bx}, {by + 1}, {bz})";

                    if (RadioToolMeasure?.IsChecked == true)
                    {
                        if (measurePointA == null || measurePointB != null)
                        {
                            measurePointA = new Point3D(bx + 0.5, (by + 0.5) * (1.0 + spacing), bz + 0.5);
                            measurePointB = null;
                        }
                        else
                        {
                            measurePointB = new Point3D(bx + 0.5, (by + 0.5) * (1.0 + spacing), bz + 0.5);
                        }
                        UpdateMeasureVisual();
                    }
                }
            }
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "3D 射线探测失败");
        }
    }

    #endregion

    #region 工具栏与控制栏交互

    private void UpdateLayerDisplay()
    {
        if (TxtLayerDisplay == null) return;

        if (ChkAllLayers?.IsChecked == true)
        {
            TxtLayerDisplay.Text = "全部层";
        }
        else if (SliderLayer != null)
        {
            TxtLayerDisplay.Text = $"Y: {(int)SliderLayer.Value} / {SliderLayer.Maximum}";
        }
    }

    private async void LayerControl_Changed(object sender, RoutedEventArgs e)
    {
        if (!isInitialized) return;
        UpdateLayerDisplay();
        await Rebuild3DSceneAsync();
    }

    private async void SliderLayer_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!isInitialized) return;
        UpdateLayerDisplay();
        if (ChkAllLayers != null && ChkAllLayers.IsChecked == false)
        {
            await Rebuild3DSceneAsync();
        }
    }

    private async void SliderSpacing_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!isInitialized) return;
        if (TxtSpacingDisplay != null && SliderSpacing != null)
            TxtSpacingDisplay.Text = $"{SliderSpacing.Value:F1}x";
        await Rebuild3DSceneAsync();
    }

    private void VisualToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (!isInitialized) return;
        RebuildAuxiliaryVisuals();
    }

    private void ToolRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (!isInitialized) return;
        if (RadioToolSelect?.IsChecked == true)
        {
            measurePointA = null;
            measurePointB = null;
            UpdateMeasureVisual();
        }
    }

    private void BtnClearMeasure_Click(object sender, MouseButtonEventArgs e)
    {
        measurePointA = null;
        measurePointB = null;
        UpdateMeasureVisual();
    }

    private void BtnResetView_Click(object sender, MouseButtonEventArgs e)
    {
        ResetCameraToModel();
    }

    private void BtnViewIso_Click(object sender, MouseButtonEventArgs e)
    {
        cameraYaw = Math.PI / 4.0;
        cameraPitch = Math.PI / 6.0;
        UpdateCameraPosition();
    }

    private void BtnViewTop_Click(object sender, MouseButtonEventArgs e)
    {
        cameraYaw = 0;
        cameraPitch = Math.PI / 2.05;
        UpdateCameraPosition();
    }

    private void BtnViewFront_Click(object sender, MouseButtonEventArgs e)
    {
        cameraYaw = 0;
        cameraPitch = 0.05;
        UpdateCameraPosition();
    }

    private void BtnTab_Click(object sender, MouseButtonEventArgs e)
    {
        if (BtnTabMaterials == null || BtnTabEdit == null || PanelTabMaterials == null || PanelTabEdit == null) return;

        if (sender == BtnTabMaterials)
        {
            BtnTabMaterials.ColorType = MyButton.ColorState.Highlight;
            BtnTabEdit.ColorType = MyButton.ColorState.Normal;
            PanelTabMaterials.Visibility = Visibility.Visible;
            PanelTabEdit.Visibility = Visibility.Collapsed;
        }
        else
        {
            BtnTabMaterials.ColorType = MyButton.ColorState.Normal;
            BtnTabEdit.ColorType = MyButton.ColorState.Highlight;
            PanelTabMaterials.Visibility = Visibility.Collapsed;
            PanelTabEdit.Visibility = Visibility.Visible;
        }
    }

    #endregion

    #region 材料清单与编辑变换

    private void RefreshMaterialsList()
    {
        if (ListMaterials == null) return;

        if (currentModel == null)
        {
            ListMaterials.ItemsSource = null;
            if (TxtMaterialKinds != null) TxtMaterialKinds.Text = "种类: 0 种";
            if (TxtMaterialTotal != null) TxtMaterialTotal.Text = "实心方块: 0 个";
            return;
        }

        var filter = TxtSearchMaterial?.Text?.Trim() ?? "";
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
        if (TxtMaterialKinds != null) TxtMaterialKinds.Text = $"种类: {currentModel.MaterialCounts.Count} 种";
        if (TxtMaterialTotal != null) TxtMaterialTotal.Text = $"实心方块: {currentModel.SolidBlocks:N0} 个";
    }

    private void TxtSearchMaterial_TextChanged(object sender, TextChangedEventArgs e)
    {
        RefreshMaterialsList();
    }

    private void BtnOpenFile_Click(object sender, MouseButtonEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择 Minecraft 投影或结构文件",
            Filter = "Minecraft 投影文件 (*.litematic;*.schem;*.schematic;*.nbt)|*.litematic;*.schem;*.schematic;*.nbt|所有文件 (*.*)|*.*"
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

    private async void BtnRotateCW_Click(object sender, MouseButtonEventArgs e)
    {
        if (currentModel == null) return;
        currentModel.RotateClockwise90();
        if (TxtDimensions != null) TxtDimensions.Text = $"尺寸: {currentModel.Width} × {currentModel.Height} × {currentModel.Length} | 实心方块: {currentModel.SolidBlocks:N0} | 总体积: {currentModel.TotalVolume:N0}";
        ResetCameraToModel();
        await Rebuild3DSceneAsync();
        HintService.Hint("3D 投影已顺时针旋转 90°", HintType.Success);
    }

    private async void BtnRotateCCW_Click(object sender, MouseButtonEventArgs e)
    {
        if (currentModel == null) return;
        currentModel.RotateCounterClockwise90();
        if (TxtDimensions != null) TxtDimensions.Text = $"尺寸: {currentModel.Width} × {currentModel.Height} × {currentModel.Length} | 实心方块: {currentModel.SolidBlocks:N0} | 总体积: {currentModel.TotalVolume:N0}";
        ResetCameraToModel();
        await Rebuild3DSceneAsync();
        HintService.Hint("3D 投影已逆时针旋转 90°", HintType.Success);
    }

    private async void BtnMirrorX_Click(object sender, MouseButtonEventArgs e)
    {
        if (currentModel == null) return;
        currentModel.MirrorX();
        await Rebuild3DSceneAsync();
        HintService.Hint("3D 投影已沿 X 轴镜像翻转", HintType.Success);
    }

    private async void BtnMirrorZ_Click(object sender, MouseButtonEventArgs e)
    {
        if (currentModel == null) return;
        currentModel.MirrorZ();
        await Rebuild3DSceneAsync();
        HintService.Hint("3D 投影已沿 Z 轴镜像翻转", HintType.Success);
    }

    private async void BtnReplaceBlock_Click(object sender, MouseButtonEventArgs e)
    {
        if (currentModel == null)
        {
            HintService.Hint("请先打开一个投影文件！", HintType.Error);
            return;
        }

        var oldName = TxtOldBlock?.Text?.Trim();
        var newName = TxtNewBlock?.Text?.Trim();

        if (string.IsNullOrEmpty(oldName) || string.IsNullOrEmpty(newName))
        {
            HintService.Hint("请输入正确的原方块与目标方块名称！", HintType.Error);
            return;
        }

        var count = currentModel.ReplaceBlock(oldName, newName);
        RefreshMaterialsList();
        await Rebuild3DSceneAsync();
        HintService.Hint($"已成功将 {count:N0} 个 {oldName} 替换为 {newName}！", HintType.Success);
    }

    private async void BtnClearFluids_Click(object sender, MouseButtonEventArgs e)
    {
        if (currentModel == null) return;
        var count = currentModel.ReplaceBlock("water", "air");
        count += currentModel.ReplaceBlock("flowing_water", "air");
        count += currentModel.ReplaceBlock("lava", "air");
        count += currentModel.ReplaceBlock("flowing_lava", "air");

        RefreshMaterialsList();
        await Rebuild3DSceneAsync();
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

    #endregion
}
