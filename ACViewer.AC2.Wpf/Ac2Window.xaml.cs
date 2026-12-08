using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using Microsoft.Win32;

namespace ACViewer.AC2.Wpf;

public partial class Ac2Window : Window
{
    private readonly List<DatArchive> opened = new();
    private IReadOnlyList<ModelPart>? currentModel;
    private ModelTextures? currentTextures;
    private bool busy;
    private bool closing;
    private Point? dragPoint;
    private bool panning;
    private Point3D target;
    private double yaw = -0.9, pitch = 0.35, distance = 10, radius = 1;
    private DatArchive? SelectedArchive => Archives.SelectedItem as DatArchive;

    public Ac2Window(IEnumerable<string>? paths = null)
    {
        InitializeComponent();
        Archives.ItemsSource = opened;
        UpdateCamera();
        var initialPaths = paths?.ToArray() ?? Array.Empty<string>();
        Loaded += async (_, _) => { if (initialPaths.Length > 0) await OpenPaths(initialPaths); };
        Closing += (_, e) =>
        {
            // Do not dispose a stream while the worker owns it; finish the short read first.
            if (busy) { e.Cancel = true; closing = true; return; }
            foreach (var archive in opened) archive.Dispose();
        };
    }

    private async void OpenFiles_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "DAT files (*.dat)|*.dat|All files (*.*)|*.*", Multiselect = true, Title = "Open Asheron's Call 2 archives" };
        if (dialog.ShowDialog(this) == true) await OpenPaths(dialog.FileNames);
    }

    private async void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Choose an AC2 DAT folder" };
        if (dialog.ShowDialog(this) == true) await OpenPaths(new[] { dialog.FolderName });
    }

    public async Task OpenPaths(IEnumerable<string> paths)
    {
        if (busy) return;
        SetBusy(true);
        Status.Text = "Reading archive indexes…";
        var errors = new List<string>();
        var added = new List<DatArchive>();
        try
        {
            // Enumerate DATs without assuming a release, language, file name, or installation path.
            var files = paths.SelectMany(p => Directory.Exists(p)
                ? Directory.EnumerateFiles(p).Where(f => Path.GetExtension(f).Equals(".dat", StringComparison.OrdinalIgnoreCase))
                : new[] { p }).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            foreach (var path in files)
            {
                var existing = opened.FirstOrDefault(a => a.FilePath.Equals(path, StringComparison.OrdinalIgnoreCase));
                if (existing != null) continue;
                try
                {
                    var archive = await Task.Run(() => new DatArchive(path));
                    opened.Add(archive);
                    added.Add(archive);
                }
                catch (Exception ex) when (Expected(ex)) { errors.Add(ex.Message); }
            }
            Archives.Items.Refresh();
            Archives.SelectedItem = added.FirstOrDefault(a => a.Entries.Values.Any(e => e.IsModel))
                ?? added.FirstOrDefault() ?? SelectedArchive ?? opened.FirstOrDefault();
            ApplyFilter();
            Status.Text = $"Opened {added.Count} archive(s). {ArchiveDescription()}";
            if (files.Length == 0) Status.Text = "No DAT files were found in this folder.";
            if (errors.Count > 0) Status.Text += "\nSkipped files: " + string.Join("\n", errors);
        }
        catch (Exception ex) when (Expected(ex)) { Status.Text = ex.Message; }
        finally { SetBusy(false); }
    }

    private void SetBusy(bool value)
    {
        busy = value;
        OpenControls.IsEnabled = Archives.IsEnabled = Records.IsEnabled = Search.IsEnabled = RecordFilter.IsEnabled = !value;
        ExportModel.IsEnabled = !value && currentModel != null;
        ExportRecord.IsEnabled = !value && Records.SelectedItem is DatEntry;
        UseHighres.IsEnabled = ShowTextures.IsEnabled = !value;
        SaveTexture.IsEnabled = !value && TextureSelector.SelectedItem is TexturePreview;
        if (!value && closing) Close();
    }

    private string ArchiveDescription() => SelectedArchive is { } a
        ? $"{a.FilePath}\n{a.Entries.Count:N0} records · Dataset {a.DataSet}, subset {a.Subset} · Engine {a.EngineVersion}, game {a.GameVersion}"
        : "Select an archive to begin.";

    private void Archive_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (Records == null) return;
        ClearPreview();
        ApplyFilter();
        Status.Text = ArchiveDescription();
    }

    private void Filter_Changed(object sender, RoutedEventArgs e)
    {
        if (Records == null) return;
        ApplyFilter();
        Status.Text = ArchiveDescription();
    }

    private void ApplyFilter()
    {
        ClearPreview();
        var filter = Search.Text.Trim();
        if (filter.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) filter = filter[2..];
        var mode = RecordFilter.SelectedIndex;
        var entries = SelectedArchive?.Entries.Values.Where(e => mode switch
        {
            0 => e.IsModel, 1 => e.IsModel && e.Id >> 24 == 6, 2 => e.IsModel && e.Id >> 24 == 4,
            3 => e.DataSet == 1 && e.Id >> 24 is 0x40 or 0x41, _ => true
        }).Where(e => e.HexId.Contains(filter, StringComparison.OrdinalIgnoreCase)).OrderBy(e => e.Id).ToArray() ?? Array.Empty<DatEntry>();
        Records.ItemsSource = entries;
        RecordCount.Text = $"{entries.Length:N0} records";
        if (entries.Length == 0)
            EmptyPreview.Text = mode < 3 && SelectedArchive != null
                ? "No matching models. Select All records to inspect this archive."
                : "No matching records";
        ExportRecord.IsEnabled = false;
    }

    private void CloseArchive_Click(object sender, RoutedEventArgs e)
    {
        if (busy || SelectedArchive is not { } archive) return;
        opened.Remove(archive);
        archive.Dispose();
        Archives.Items.Refresh();
        Archives.SelectedItem = opened.FirstOrDefault();
        ApplyFilter();
        Status.Text = ArchiveDescription();
    }

    private async void Record_Changed(object sender, SelectionChangedEventArgs e)
        => await LoadSelectedRecord();

    private async Task LoadSelectedRecord()
    {
        if (busy || SelectedArchive is not { } archive || Records.SelectedItem is not DatEntry entry) return;
        ClearPreview();
        SetBusy(true);
        Status.Text = $"Loading {entry.HexId}…";
        try
        {
            var highres = UseHighres.IsChecked == true;
            if (entry.IsModel)
            {
                var parts = await Task.Run(() => ModelLoader.Load(archive, entry.Id));
                if (parts.Count == 0 || !parts.Any(p => p.Mesh.Fragments.Any(f => f.Indices.Length > 0)))
                    throw new NotSupportedException("This record contains no renderable triangles.");
                currentTextures = await Task.Run(() => ModelTextures.Load(archive, parts, entry.Id, highres));
                SetTextureList();
                PreviewTabs.SelectedIndex = 0;
                ShowModel(parts);
                currentModel = parts;
                var triangles = parts.Sum(p => p.Mesh.Fragments.Where(f => f.Detail == p.Mesh.HighestDetail).Sum(f => f.Indices.Length / 3));
                Status.Text = $"{entry.HexId} · {entry.Kind} · {parts.Count:N0} mesh parts · {triangles:N0} triangles · {currentTextures.Textures.Count} textures\nStatic bind pose with base-color textures. Animation and additional material effects are not rendered.";
                if (currentTextures.Warnings.Count > 0) Status.Text += "\n" + string.Join("\n", currentTextures.Warnings.Distinct());
            }
            else if (archive.DataSet == 1 && entry.Id >> 24 is 0x40 or 0x41)
            {
                currentTextures = await Task.Run(() => ModelTextures.Load(archive, null, entry.Id, highres));
                SetTextureList();
                PreviewTabs.SelectedIndex = 1;
                Status.Text = currentTextures.Textures.Count > 0 ? $"{entry.HexId} · {entry.Kind} · Texture preview ready." : "Texture could not be decoded.";
                if (currentTextures.Warnings.Count > 0) Status.Text += "\n" + string.Join("\n", currentTextures.Warnings);
            }
            else
            {
                var bytes = await Task.Run(() => archive.Read(entry.Id));
                EmptyPreview.Text = "No 3D decoder for this record type";
                Status.Text = $"{entry}\nFirst {Math.Min(64, bytes.Length)} bytes: {Convert.ToHexString(bytes.AsSpan(0, Math.Min(64, bytes.Length)))}\nUse Export raw to inspect the complete record.";
            }
        }
        catch (Exception ex) when (Expected(ex))
        {
            ClearPreview();
            EmptyPreview.Text = "This record could not be previewed";
            Status.Text = $"{entry.HexId}: {ex.Message}";
        }
        finally { SetBusy(false); }
    }

    private static bool Expected(Exception e) => e is IOException or InvalidDataException or UnauthorizedAccessException or
        NotSupportedException or KeyNotFoundException or ArgumentException or FormatException or OverflowException;

    private void ClearPreview()
    {
        currentModel = null;
        currentTextures = null;
        TextureSelector.ItemsSource = null;
        TextureImage.Source = null;
        TextureInfo.Text = "Select a model to see its referenced textures, or browse a texture record directly.";
        TexturesTab.Header = "Textures (0)";
        SaveTexture.IsEnabled = false;
        ModelVisual.Content = null;
        EmptyPreview.Text = "Select a mesh or setup to preview";
        EmptyPreview.Visibility = Visibility.Visible;
        ExportModel.IsEnabled = false;
    }

    private void ShowModel(IReadOnlyList<ModelPart> parts, bool fit = true)
    {
        var group = new Model3DGroup();
        var renderedMaterials = new Dictionary<uint, DiffuseMaterial>();
        var colors = new[] { "#B9CFDC", "#A8BDC9", "#D8C8AF", "#92B3B5", "#BBB4CF" };
        foreach (var part in parts)
        {
            var points = new Point3DCollection(part.Mesh.Vertices.Select(v =>
            {
                var p = Vector3.Transform(v.Position, part.Transform);
                return new Point3D(p.X, p.Y, p.Z);
            }));
            Vector3DCollection? normals = null;
            if (Matrix4x4.Invert(part.Transform, out var inverse) && part.Mesh.Vertices.All(v => v.Normal.LengthSquared() > 0))
            {
                var normalMatrix = Matrix4x4.Transpose(inverse);
                normals = new Vector3DCollection(part.Mesh.Vertices.Select(v =>
                {
                    var n = Vector3.Normalize(Vector3.TransformNormal(v.Normal, normalMatrix));
                    return new Vector3D(n.X, n.Y, n.Z);
                }));
                normals.Freeze();
            }
            points.Freeze();
            foreach (var fragment in part.Mesh.Fragments.Where(f => f.Detail == part.Mesh.HighestDetail && f.Indices.Length > 0))
            {
                var geometry = new MeshGeometry3D { Positions = points, TriangleIndices = new Int32Collection(fragment.Indices) };
                if (normals != null) geometry.Normals = normals;
                var material = new DiffuseMaterial(new SolidColorBrush((Color)ColorConverter.ConvertFromString(colors[fragment.Material % colors.Length])));
                if (ShowTextures.IsChecked == true && fragment.Material < part.Mesh.Materials.Length && currentTextures != null &&
                    currentTextures.Materials.TryGetValue(part.Mesh.Materials[fragment.Material], out var source) && source.BaseStage() is { } pass &&
                    currentTextures.Textures.TryGetValue(pass.Stage.TextureId, out var texture))
                {
                    var set = pass.Stage.CoordinateSet;
                    if (!pass.Stage.Projected && set < part.Mesh.TextureCoordinates.Length)
                    {
                        geometry.TextureCoordinates = new PointCollection(part.Mesh.TextureCoordinates[set].Select(uv => new Point(uv.X, uv.Y)));
                        if (!renderedMaterials.TryGetValue(source.Id, out var texturedMaterial))
                        {
                            var brush = new ImageBrush(texture.ForMaterial(pass.Layer, pass.Stage))
                            {
                                ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, 1, 1),
                                TileMode = pass.Stage.AddressU == 1 || pass.Stage.AddressV == 1 ? TileMode.Tile : TileMode.None,
                                Stretch = Stretch.Fill
                            };
                            texturedMaterial = new DiffuseMaterial(brush);
                            texturedMaterial.Freeze();
                            renderedMaterials.Add(source.Id, texturedMaterial);
                        }
                        material = texturedMaterial;
                    }
                    else currentTextures.Warnings.Add($"Material {source.Id:X8}: unsupported texture coordinates; using neutral shading.");
                }
                var model = new GeometryModel3D(geometry, material) { BackMaterial = material };
                model.Freeze();
                group.Children.Add(model);
            }
        }
        group.Freeze();
        ModelVisual.Content = group;
        EmptyPreview.Visibility = Visibility.Collapsed;
        if (fit) FitModel();
    }

    private void SetTextureList()
    {
        var textures = currentTextures?.Textures.Values.OrderBy(t => t.Asset.Id).ToArray() ?? Array.Empty<TexturePreview>();
        TextureSelector.ItemsSource = textures;
        TexturesTab.Header = $"Textures ({textures.Length})";
        if (textures.Length > 0) TextureSelector.SelectedIndex = 0;
    }

    private void Texture_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (TextureImage == null) return;
        var texture = TextureSelector.SelectedItem as TexturePreview;
        TextureImage.Source = texture?.Image;
        TextureInfo.Text = texture?.Description ?? "No decoded textures for this selection.";
        SaveTexture.IsEnabled = !busy && texture != null;
    }

    private void Shading_Changed(object sender, RoutedEventArgs e)
    {
        if (!busy && currentModel != null) ShowModel(currentModel, false);
    }

    private async void Highres_Changed(object sender, RoutedEventArgs e)
    {
        if (Records == null || PreviewTabs == null || busy) return;
        var tab = PreviewTabs.SelectedIndex;
        await LoadSelectedRecord();
        PreviewTabs.SelectedIndex = tab;
    }

    private void SaveTexture_Click(object sender, RoutedEventArgs e)
    {
        if (TextureSelector.SelectedItem is not TexturePreview texture) return;
        var dialog = new SaveFileDialog { Filter = "PNG image (*.png)|*.png", FileName = $"{texture.Asset.Id:X8}.png" };
        if (dialog.ShowDialog(this) != true) return;
        try { texture.SavePng(dialog.FileName); Status.Text = $"Saved texture to {dialog.FileName}."; }
        catch (Exception ex) when (Expected(ex)) { Status.Text = ex.Message; }
    }

    private void Fit_Click(object sender, RoutedEventArgs e) => FitModel();
    private void FitModel()
    {
        if (ModelVisual.Content is not { } model || model.Bounds.IsEmpty) return;
        var b = model.Bounds;
        target = new Point3D(b.X + b.SizeX / 2, b.Y + b.SizeY / 2, b.Z + b.SizeZ / 2);
        radius = Math.Max(0.01, new Vector3D(b.SizeX, b.SizeY, b.SizeZ).Length / 2);
        var aspect = Math.Max(0.1, Preview.ActualWidth / Math.Max(1, Preview.ActualHeight));
        var horizontal = Camera.FieldOfView * Math.PI / 360;
        var vertical = Math.Atan(Math.Tan(horizontal) / aspect);
        distance = radius / Math.Sin(Math.Min(horizontal, vertical)) * 1.15;
        yaw = -0.9; pitch = 0.35;
        UpdateCamera();
    }

    private void UpdateCamera()
    {
        var offset = new Vector3D(Math.Cos(yaw) * Math.Cos(pitch), Math.Sin(yaw) * Math.Cos(pitch), Math.Sin(pitch)) * distance;
        Camera.Position = target + offset;
        Camera.LookDirection = -offset;
        Camera.NearPlaneDistance = Math.Max(0.0001, Math.Min(radius * 0.001, distance * 0.01));
        Camera.FarPlaneDistance = Math.Max(100, distance + radius * 10);
    }

    private void Preview_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton is not (MouseButton.Left or MouseButton.Right)) return;
        dragPoint = e.GetPosition(Preview);
        panning = e.ChangedButton == MouseButton.Right;
        Preview.CaptureMouse();
        e.Handled = true;
    }
    private void Preview_MouseMove(object sender, MouseEventArgs e)
    {
        if (dragPoint is not { } last) return;
        var next = e.GetPosition(Preview);
        var delta = next - last;
        dragPoint = next;
        if (panning)
        {
            var forward = Camera.LookDirection; forward.Normalize();
            var right = Vector3D.CrossProduct(forward, Camera.UpDirection); right.Normalize();
            var up = Vector3D.CrossProduct(right, forward);
            target += (-right * delta.X + up * delta.Y) * (distance / Math.Max(100, Preview.ActualWidth));
        }
        else { yaw -= delta.X * 0.01; pitch = Math.Clamp(pitch + delta.Y * 0.01, -1.5, 1.5); }
        UpdateCamera();
    }
    private void Preview_MouseUp(object sender, MouseButtonEventArgs e) { dragPoint = null; Preview.ReleaseMouseCapture(); }
    private void Preview_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        distance = Math.Clamp(distance * Math.Exp(-e.Delta / 900.0), radius * 0.02, radius * 1000);
        UpdateCamera();
    }

    private async void ExportModel_Click(object sender, RoutedEventArgs e)
    {
        if (busy || currentModel == null || currentTextures == null || Records.SelectedItem is not DatEntry entry) return;
        var dialog = new SaveFileDialog { Filter = "Wavefront OBJ (*.obj)|*.obj", DefaultExt = ".obj", FileName = $"{entry.HexId}.obj" };
        if (dialog.ShowDialog(this) != true) return;
        SetBusy(true);
        Status.Text = "Exporting OBJ, materials, and textures…";
        try
        {
            var result = await Task.Run(() => ObjPackage.Export(currentModel, currentTextures, dialog.FileName));
            Status.Text = $"Exported {dialog.FileName}\nMaterials: {result.MaterialPath}\n{result.ImageCount} PNGs: {result.TextureDirectory}";
            if (result.Warnings.Length > 0) Status.Text += "\n" + string.Join("\n", result.Warnings);
        }
        catch (Exception ex) when (Expected(ex)) { Status.Text = ex.Message; }
        finally { SetBusy(false); }
    }

    private void ExportRecord_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedArchive is not { } archive || Records.SelectedItem is not DatEntry entry) return;
        var dialog = new SaveFileDialog { Filter = "Raw record (*.raw)|*.raw", FileName = $"{entry.HexId}.raw" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            if (opened.Any(a => a.FilePath.Equals(Path.GetFullPath(dialog.FileName), StringComparison.OrdinalIgnoreCase)))
                throw new IOException("Choose an output file other than an open DAT archive.");
            File.WriteAllBytes(dialog.FileName, archive.Read(entry.Id));
            Status.Text = $"Exported {entry.HexId} to {dialog.FileName}.";
        }
        catch (Exception ex) when (Expected(ex)) { Status.Text = ex.Message; }
    }
}
