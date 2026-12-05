/* v2.6.2.10: Delete shortcut uses existing editor removal action. */
/* v2.6.2.7: Select and Place designer snapshot Undo/Redo. */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.Win32;

namespace CertExamStudio_V2._0
{
    public sealed class SelectPlaceData
    {
        public byte[] Background { get; set; } = Array.Empty<byte>();
        public double Width { get; set; } = 900;
        public double Height { get; set; } = 550;
        public List<SelectPlaceObject> Objects { get; set; } = new();
    }
    public sealed class SelectPlaceObject
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Label { get; set; } = "New object";
        public bool IsTarget { get; set; }
        public double X { get; set; } = 40;
        public double Y { get; set; } = 40;
        public double Width { get; set; } = 160;
        public double Height { get; set; } = 48;
        public string? CorrectSourceId { get; set; }
    }

    public sealed class SelectPlaceEditor : Window
    {
        private enum ToolMode { Select, DrawSource, DrawTarget }
        private readonly SelectPlaceData _data;
        private readonly Canvas _canvas = new() { Background = Brushes.WhiteSmoke }; 
        private readonly TabControl _tabs = new();
        private readonly TabItem _solutionTab = new() { Header = "2. Solution" };
        private TextBox? _widthBox;
        private TextBox? _heightBox;
        private bool _imageResizeMode;
        private readonly ScrollViewer _scroller = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        private readonly ListBox _objects = new() { DisplayMemberPath = "Label", MinHeight = 120, MaxHeight = 230 };
        private readonly TextBox _label = new();
        private readonly TextBlock _scale = new() { VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _instructions = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 12) };
        private double _zoom = 1;
        private bool _refreshing;
        private SelectPlaceObject? _selected;
        private ToolMode _mode = ToolMode.Select;
        private Point? _drawStart;
        private Rectangle? _drawing;
        
        private readonly Stack<string> _undoHistory = new();
        private readonly Stack<string> _redoHistory = new();
        private Button? _undoButton, _redoButton;
        private bool _restoringHistory;
        private string Capture() => JsonSerializer.Serialize(_data);
        private void UpdateHistoryButtons()
        {
            if (_undoButton != null) _undoButton.IsEnabled = _undoHistory.Count > 0;
            if (_redoButton != null) _redoButton.IsEnabled = _redoHistory.Count > 0;
        }
        private void Remember()
        {
            if (_restoringHistory) return;
            if (_undoHistory.Count >= 50)
            {
                var retained = _undoHistory.Reverse().Skip(1).ToArray(); _undoHistory.Clear();
                foreach (var snapshot in retained) _undoHistory.Push(snapshot);
            }
            _undoHistory.Push(Capture()); _redoHistory.Clear(); UpdateHistoryButtons();
        }
        private void Restore(string json)
        {
            var saved = JsonSerializer.Deserialize<SelectPlaceData>(json);
            if (saved == null) return;
            _restoringHistory = true;
            try
            {
                _data.Background = saved.Background;
                _data.Width = saved.Width; _data.Height = saved.Height;
                _data.Objects = saved.Objects;
                _selected = null;
                if (_widthBox != null) _widthBox.Text = saved.Width.ToString("0");
                if (_heightBox != null) _heightBox.Text = saved.Height.ToString("0");
                RefreshObjectList(); RefreshProperties(); Redraw();
                RefreshSolutionTab();
            }
            finally { _restoringHistory = false; }
        }
        // v2.6.3.2: Aggregate an entire move/resize gesture into one history action.
        private string? _pendingGeometry;
        private void BeginGeometryDrag() => _pendingGeometry = Capture();
        private void EndGeometryDrag()
        {
            var before = _pendingGeometry; _pendingGeometry = null;
            if (before == null || before == Capture()) return;
            if (_undoHistory.Count >= 50)
            {
                var retained = _undoHistory.Reverse().Skip(1).ToArray(); _undoHistory.Clear();
                foreach (var snapshot in retained) _undoHistory.Push(snapshot);
            }
            _undoHistory.Push(before); _redoHistory.Clear(); UpdateHistoryButtons();
        }
        private void UndoStep()
        {
            if (_undoHistory.Count == 0) return;
            _redoHistory.Push(Capture()); Restore(_undoHistory.Pop()); UpdateHistoryButtons();
        }
        private void RedoStep()
        {
            if (_redoHistory.Count == 0) return;
            _undoHistory.Push(Capture()); Restore(_redoHistory.Pop()); UpdateHistoryButtons();
        }
        public SelectPlaceData Result => _data;

        public SelectPlaceEditor(SelectPlaceData? original)
        {
            _data = original == null ? new SelectPlaceData() : JsonSerializer.Deserialize<SelectPlaceData>(JsonSerializer.Serialize(original))!;
            Title = "Select and Place — PBQ Designer v2.5.2";
            Width = 1290; Height = 840; MinWidth = 850; MinHeight = 570;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            // v2.6.2.11: Select and Place keyboard undo/redo.
            // Leave focused text controls in charge of their native undo history.
            PreviewKeyDown += (_, e) =>
            {
                if (System.Windows.Input.Keyboard.Modifiers != System.Windows.Input.ModifierKeys.Control ||
                    System.Windows.Input.Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase ||
                    System.Windows.Input.Keyboard.FocusedElement is System.Windows.Controls.ComboBox) return;
                if (e.Key == System.Windows.Input.Key.Z)
                {
                    if (_undoHistory.Count > 0) { UndoStep(); e.Handled = true; }
                }
                else if (e.Key == System.Windows.Input.Key.Y)
                {
                    if (_redoHistory.Count > 0) { RedoStep(); e.Handled = true; }
                }
            };

            var host = new DockPanel(); Content = host;
            var bottom = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8) };
            DockPanel.SetDock(bottom, Dock.Bottom); host.Children.Add(bottom);
            AddButton(bottom, "Save PBQ", () => { if (MessageBox.Show(this, "Save these Select and Place PBQ changes?", "Confirm Save PBQ", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes) DialogResult = true; });
            AddButton(bottom, "Cancel", () => { DialogResult = false; Close(); });
            host.Children.Add(_tabs);
            var designTab = new TabItem { Header = "1. Question Design" };
            _tabs.Items.Add(designTab);
            _tabs.Items.Add(_solutionTab);
            var root = new DockPanel(); designTab.Content = root;
            _tabs.SelectionChanged += (_, e) =>
            {
                if (!ReferenceEquals(e.Source, _tabs)) return;
                if (_tabs.SelectedItem == _solutionTab) RefreshSolutionTab();
            };
            var toolbar = new WrapPanel { Margin = new Thickness(8) };
            DockPanel.SetDock(toolbar, Dock.Top); root.Children.Add(toolbar);
            _undoButton = new Button { Content = "Undo", Margin = new Thickness(3), Padding = new Thickness(9, 5, 9, 5) };
            _redoButton = new Button { Content = "Redo", Margin = new Thickness(3), Padding = new Thickness(9, 5, 9, 5) };
            _undoButton.Click += (_, _) => UndoStep();
            _redoButton.Click += (_, _) => RedoStep();
            toolbar.Children.Add(_undoButton); toolbar.Children.Add(_redoButton);
            UpdateHistoryButtons();
            AddButton(toolbar, "Import background", ImportBackground);
            AddButton(toolbar, "Select / Move", () => { _imageResizeMode = false; SetMode(ToolMode.Select); Redraw(); });
            AddButton(toolbar, "Resize image", () => { _imageResizeMode = true; SetMode(ToolMode.Select); _selected = null; _objects.SelectedItem = null; Redraw(); });
            AddButton(toolbar, "Draw source (blue)", () => SetMode(ToolMode.DrawSource));
            AddButton(toolbar, "Draw target (red)", () => SetMode(ToolMode.DrawTarget));
            var deleteRegionButton = new Button { Content = "Delete selected", Margin = new Thickness(3), Padding = new Thickness(9, 5, 9, 5) };
            deleteRegionButton.Click += (_, _) => RemoveSelected();
            toolbar.Children.Add(deleteRegionButton);
            PreviewKeyDown += (_, e) =>
            {
                if (e.Key != System.Windows.Input.Key.Delete ||
                    System.Windows.Input.Keyboard.Modifiers != System.Windows.Input.ModifierKeys.None ||
                    System.Windows.Input.Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase ||
                    System.Windows.Input.Keyboard.FocusedElement is System.Windows.Controls.ComboBox) return;
                if (_selected != null)
                {
                    deleteRegionButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    e.Handled = true;
                }
            };
            AddButton(toolbar, "Student preview", OpenStudentPreview);
            AddButton(toolbar, "−", () => SetZoom(_zoom - .25));
            AddButton(toolbar, "+", () => SetZoom(_zoom + .25));
            AddButton(toolbar, "100%", () => SetZoom(1));
            AddButton(toolbar, "Fit", FitToViewport);
            toolbar.Children.Add(_scale);
            var layout = new Grid(); layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(285) }); root.Children.Add(layout);
            _scroller.Content = _canvas; layout.Children.Add(_scroller);
            var side = new StackPanel { Margin = new Thickness(12) }; Grid.SetColumn(side, 1); layout.Children.Add(side);
            side.Children.Add(new TextBlock { Text = "Source and target regions", FontSize = 18, FontWeight = FontWeights.SemiBold });
            side.Children.Add(_instructions); side.Children.Add(_objects);
            _objects.SelectionChanged += (_, _) => { _selected = _objects.SelectedItem as SelectPlaceObject; RefreshProperties(); Redraw(); };
            _objects.PreviewMouseRightButtonUp += (_, e) =>
            {
                if (e.OriginalSource is not DependencyObject source ||
                    ItemsControl.ContainerFromElement(_objects, source) is not ListBoxItem { Content: SelectPlaceObject region } row)
                    return;
                var menu = CreateRegionMenu(region);
                menu.PlacementTarget = row;
                menu.Placement = PlacementMode.MousePoint;
                menu.IsOpen = true;
                e.Handled = true;
            };
            side.Children.Add(new TextBlock { Text = "Region label", Margin = new Thickness(0, 12, 0, 3) }); side.Children.Add(_label);
            _label.TextChanged += (_, _) => { if (_refreshing || _selected == null) return; _selected.Label = _label.Text; _objects.Items.Refresh(); };
            side.Children.Add(new TextBlock { Text = "Canvas dimensions (pixels)", Margin = new Thickness(0, 14, 0, 4) });
            var dimensions = new WrapPanel(); side.Children.Add(dimensions);
            var width = new TextBox { Text = _data.Width.ToString("0"), Width = 90, Margin = new Thickness(0,0,5,0) }; _widthBox = width;
            var height = new TextBox { Text = _data.Height.ToString("0"), Width = 90 }; _heightBox = height; dimensions.Children.Add(width); dimensions.Children.Add(height);
            AddButton(side, "Apply canvas size", () =>
            {
                if (!double.TryParse(width.Text, out var w) || !double.TryParse(height.Text, out var h) || w < 200 || h < 150 || w > 5000 || h > 5000)
                { MessageBox.Show("Enter a width and height between 200×150 and 5000×5000."); return; }
                ResizeImage(w, h);
            });
            side.Children.Add(new TextBlock { Text = "Use Resize image for Word-style proportional corner handles. Resizing scales source and target coordinates together. The Solution tab lets you drag answers into targets.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,12,0,0), Foreground = Brushes.DimGray });
            side.Children.Add(new TextBlock { Text = "Source rectangles capture pixels from the original image. Sources can be reused at multiple targets. Select a region to move or resize it with its corner handles.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,15,0,0), Foreground = Brushes.DimGray });
            _canvas.MouseLeftButtonDown += CanvasDown;
            _canvas.MouseMove += CanvasMove;
            _canvas.MouseLeftButtonUp += CanvasUp;
            SetMode(ToolMode.Select); RefreshObjectList(); Redraw();
        }
        private static void AddButton(Panel panel, string caption, Action callback)
        {
            var button = new Button { Content = caption, Padding = new Thickness(9,5,9,5), Margin = new Thickness(2) };
            button.Click += (_, _) => callback(); panel.Children.Add(button);
        }
        private void SetMode(ToolMode mode)
        {
            if (mode != ToolMode.Select) _imageResizeMode = false;
            _mode = mode;
            _canvas.Cursor = mode == ToolMode.Select ? Cursors.Arrow : Cursors.Cross;
            _instructions.Text = mode == ToolMode.Select
                ? (_imageResizeMode ? "RESIZE IMAGE: drag a corner handle to resize the entire image proportionally; region coordinates scale with it." : "SELECT / MOVE: click a region and drag it. Drag one of its eight handles to resize.")
                : mode == ToolMode.DrawSource
                ? "DRAW SOURCE: click and drag a rectangle around the image content students will drag (blue). Release to create the source."
                : "DRAW TARGET: click and drag a rectangle over the destination area (red). Release to create the target.";
        }
        private void CanvasDown(object sender, MouseButtonEventArgs e)
        {
            if (_mode == ToolMode.Select || e.OriginalSource != _canvas && e.OriginalSource is not Image) return;
            _drawStart = e.GetPosition(_canvas);
            _drawing = new Rectangle { Stroke = _mode == ToolMode.DrawSource ? Brushes.DodgerBlue : Brushes.Red, StrokeThickness = 2, StrokeDashArray = new DoubleCollection { 5, 3 }, Fill = Brushes.Transparent, IsHitTestVisible = false };
            Canvas.SetLeft(_drawing, _drawStart.Value.X); Canvas.SetTop(_drawing, _drawStart.Value.Y);
            _canvas.Children.Add(_drawing); _canvas.CaptureMouse(); e.Handled = true;
        }
        private void CanvasMove(object sender, MouseEventArgs e)
        {
            if (_drawStart == null || _drawing == null) return;
            var now = e.GetPosition(_canvas); var a = _drawStart.Value;
            Canvas.SetLeft(_drawing, Math.Max(0, Math.Min(a.X, now.X)));
            Canvas.SetTop(_drawing, Math.Max(0, Math.Min(a.Y, now.Y)));
            _drawing.Width = Math.Abs(now.X - a.X); _drawing.Height = Math.Abs(now.Y - a.Y);
        }
        private void CanvasUp(object sender, MouseButtonEventArgs e)
        {
            if (_drawStart == null) return;
            var now = e.GetPosition(_canvas); var a = _drawStart.Value;
            _drawStart = null; _drawing = null; _canvas.ReleaseMouseCapture();
            var x = Math.Clamp(Math.Min(a.X, now.X) / _zoom, 0, _data.Width);
            var y = Math.Clamp(Math.Min(a.Y, now.Y) / _zoom, 0, _data.Height);
            var w = Math.Min(Math.Abs(now.X - a.X) / _zoom, _data.Width - x);
            var h = Math.Min(Math.Abs(now.Y - a.Y) / _zoom, _data.Height - y);
            if (w >= 12 && h >= 12)
            {
                var target = _mode == ToolMode.DrawTarget;
                var item = new SelectPlaceObject { IsTarget = target, Label = (target ? "Target " : "Source ") + (_data.Objects.Count(o => o.IsTarget == target) + 1), X = x, Y = y, Width = w, Height = h };
                Remember(); _data.Objects.Add(item); RefreshObjectList(); _objects.SelectedItem = item;
            }
            SetMode(ToolMode.Select); Redraw(); e.Handled = true;
        }
        private ContextMenu CreateRegionMenu(SelectPlaceObject region)
        {
            var menu = new ContextMenu();
            var delete = new MenuItem { Header = "Delete" };
            delete.Click += (_, _) => RemoveRegion(region);
            menu.Items.Add(delete);
            return menu;
        }
        private void RemoveSelected()
        {
            if (_selected is { } region) RemoveRegion(region);
        }
        private void RemoveRegion(SelectPlaceObject region)
        {
            if (!_data.Objects.Contains(region)) return;
            Remember();
            _data.Objects.Remove(region);
            foreach (var target in _data.Objects.Where(item => item.CorrectSourceId == region.Id))
                target.CorrectSourceId = null;
            _selected = null; RefreshObjectList(); Redraw();
        }
        private void RefreshObjectList() { _objects.ItemsSource = null; _objects.ItemsSource = _data.Objects; }
        private void RefreshProperties()
        {
            _refreshing = true; _label.Text = _selected?.Label ?? "";
            _label.IsEnabled = _selected != null;
            _refreshing = false;
        }
        private void ResizeImage(double newWidth, double newHeight)
        {
            if (_data.Width <= 0 || _data.Height <= 0) return;
            double sx = newWidth / _data.Width, sy = newHeight / _data.Height;
            foreach (var obj in _data.Objects)
            {
                obj.X *= sx; obj.Y *= sy; obj.Width *= sx; obj.Height *= sy;
            }
            _data.Width = newWidth; _data.Height = newHeight;
            if (_widthBox != null) _widthBox.Text = newWidth.ToString("0");
            if (_heightBox != null) _heightBox.Text = newHeight.ToString("0");
            Redraw();
        }

        private void RefreshSolutionTab()
        {
            _solutionTab.Content = _data.Background.Length == 0
                ? new TextBlock { Text = "Import a background image and define source/target regions in Question Design first.", Margin = new Thickness(20) }
                : new SelectPlacePlacementView(_data, authoring: true);
        }

        private void SetZoom(double amount) { _zoom = Math.Clamp(amount, .25, 4); Redraw(); }
        private void FitToViewport() => SetZoom(Math.Clamp(Math.Min((_scroller.ViewportWidth - 20) / _data.Width, (_scroller.ViewportHeight - 20) / _data.Height), .25, 4));
        private void ImportBackground()
        {
            var dlg = new OpenFileDialog { Filter = "Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif", CheckFileExists = true };
            if (dlg.ShowDialog(this) != true) return;
            if (new FileInfo(dlg.FileName).Length > 10 * 1024 * 1024) { MessageBox.Show("Maximum image size is 10 MB."); return; }
            var bytes = File.ReadAllBytes(dlg.FileName);
            try
            {
                var bitmap = Decode(bytes);
                if (_data.Objects.Count > 0 && MessageBox.Show(this, "Clear existing source and target regions for the new background?", "Replace background", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
                Remember(); _data.Objects.Clear(); _selected = null; RefreshObjectList();
                _data.Background = bytes; _data.Width = bitmap.PixelWidth; _data.Height = bitmap.PixelHeight;
                if (_widthBox != null) _widthBox.Text = _data.Width.ToString("0");
                if (_heightBox != null) _heightBox.Text = _data.Height.ToString("0");
                SetZoom(1);
            }
            catch (Exception ex) { MessageBox.Show("Unable to decode image: " + ex.Message); }
        }
        internal static BitmapImage Decode(byte[] bytes)
        {
            var bitmap = new BitmapImage(); using var stream = new MemoryStream(bytes);
            bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad; bitmap.StreamSource = stream; bitmap.EndInit(); bitmap.Freeze(); return bitmap;
        }
        private void Redraw()
        {
            _canvas.Children.Clear(); _canvas.Width = _data.Width * _zoom; _canvas.Height = _data.Height * _zoom;
            _scale.Text = $"  {Math.Round(_zoom * 100)}%  |  {_data.Width:0} × {_data.Height:0}";
            if (_data.Background.Length > 0)
            {
                var picture = new Image { Source = Decode(_data.Background), Width = _canvas.Width, Height = _canvas.Height, Stretch = Stretch.Fill, IsHitTestVisible = false };
                _canvas.Children.Add(picture);
            }
            if (_imageResizeMode && _data.Background.Length > 0)
            {
                // Word-style four-corner resize handles, aspect ratio locked.
                foreach (var (horizontal, vertical) in new[] { (0,0), (1,0), (0,1), (1,1) })
                {
                    var thumb = new Thumb { Width = 13, Height = 13, Background = Brushes.White,
                        BorderBrush = Brushes.SteelBlue, BorderThickness = new Thickness(2),
                        Cursor = horizontal == vertical ? Cursors.SizeNWSE : Cursors.SizeNESW };
                    Canvas.SetLeft(thumb, horizontal * _canvas.Width - 6.5);
                    Canvas.SetTop(thumb, vertical * _canvas.Height - 6.5);
                    _canvas.Children.Add(thumb);
                    double startingWidth = _data.Width, startingHeight = _data.Height;
                    double accumulated = 0;
                    thumb.DragStarted += (_, _) => { BeginGeometryDrag(); startingWidth = _data.Width; startingHeight = _data.Height; accumulated = 0; };
                    thumb.DragDelta += (_, e) =>
                    {
                        accumulated += (horizontal == 1 ? 1 : -1) * e.HorizontalChange / _zoom;
                        double targetWidth = Math.Clamp(startingWidth + accumulated, 200, 5000);
                        double targetHeight = targetWidth * startingHeight / startingWidth;
                        if (targetHeight < 150 || targetHeight > 5000) return;
                        // Repaint after drag completed so the active Thumb is not destroyed mid-drag.
                        _data.Width = targetWidth; _data.Height = targetHeight;
                        _scale.Text = $"  {_zoom * 100:0}%  |  {_data.Width:0} × {_data.Height:0}";
                        _canvas.Width = targetWidth * _zoom; _canvas.Height = targetHeight * _zoom;
                        var image = _canvas.Children.OfType<Image>().FirstOrDefault();
                        if (image != null) { image.Width = _canvas.Width; image.Height = _canvas.Height; }
                        Canvas.SetLeft(thumb, horizontal * _canvas.Width - 6.5);
                        Canvas.SetTop(thumb, vertical * _canvas.Height - 6.5);
                    };
                    thumb.DragCompleted += (_, _) =>
                    {
                        var finalWidth = _data.Width;
                        var finalHeight = _data.Height;
                        // Restore previous dimensions before scaling all rectangles once.
                        _data.Width = startingWidth; _data.Height = startingHeight;
                        ResizeImage(finalWidth, finalHeight);
                        EndGeometryDrag();
                    };
                }
                return;
            }
            foreach (var obj in _data.Objects)
            {
                // Transparent fill preserves visibility of the underlying source image.
                var stroke = obj.IsTarget ? Brushes.Red : Brushes.DodgerBlue;
                var box = new Border { Width = obj.Width * _zoom, Height = obj.Height * _zoom, Background = Brushes.Transparent,
                    BorderBrush = stroke, BorderThickness = new Thickness(obj == _selected ? 3 : 2), Cursor = _mode == ToolMode.Select ? Cursors.SizeAll : Cursors.Cross };
                box.ContextMenu = CreateRegionMenu(obj);
                Canvas.SetLeft(box, obj.X * _zoom); Canvas.SetTop(box, obj.Y * _zoom); _canvas.Children.Add(box);
                Point start = default; double x = 0, y = 0; bool moving = false;
                box.MouseLeftButtonDown += (_, e) =>
                {
                    if (_mode != ToolMode.Select) return;
                    _objects.SelectedItem = obj; start = e.GetPosition(_canvas); x = obj.X; y = obj.Y;
                    moving = true; BeginGeometryDrag(); box.CaptureMouse(); e.Handled = true;
                };
                box.MouseMove += (_, e) =>
                {
                    if (!moving) return;
                    var here = e.GetPosition(_canvas);
                    obj.X = Math.Clamp(x + (here.X - start.X) / _zoom, 0, Math.Max(0, _data.Width - obj.Width));
                    obj.Y = Math.Clamp(y + (here.Y - start.Y) / _zoom, 0, Math.Max(0, _data.Height - obj.Height));
                    Canvas.SetLeft(box, obj.X * _zoom); Canvas.SetTop(box, obj.Y * _zoom);
                };
                box.MouseLeftButtonUp += (_, e) => { moving = false; EndGeometryDrag(); box.ReleaseMouseCapture(); e.Handled = true; };
                if (_selected != obj || _mode != ToolMode.Select) continue;
                // Eight resize handles: corners plus side midpoints, operating in original-image coordinates.
                foreach (var (hx, hy) in new[] { (0d, 0d), (.5, 0d), (1d, 0d), (0d, .5), (1d, .5), (0d, 1d), (.5, 1d), (1d, 1d) })
                {
                    var thumb = new Thumb { Width = 9, Height = 9, Background = Brushes.White, BorderBrush = stroke, BorderThickness = new Thickness(1), Cursor = hx == .5 ? Cursors.SizeNS : hy == .5 ? Cursors.SizeWE : hx == hy ? Cursors.SizeNWSE : Cursors.SizeNESW };
                    thumb.ContextMenu = CreateRegionMenu(obj);
                    Canvas.SetLeft(thumb, (obj.X + hx * obj.Width) * _zoom - 4.5);
                    Canvas.SetTop(thumb, (obj.Y + hy * obj.Height) * _zoom - 4.5);
                    _canvas.Children.Add(thumb);
                    thumb.DragStarted += (_, _) => BeginGeometryDrag();
                    thumb.DragCompleted += (_, _) => EndGeometryDrag();
                    thumb.DragDelta += (_, e) =>
                    {
                        var dx = e.HorizontalChange / _zoom; var dy = e.VerticalChange / _zoom;
                        if (hx == 0) { var right = obj.X + obj.Width; obj.X = Math.Clamp(obj.X + dx, 0, right - 12); obj.Width = right - obj.X; }
                        if (hx == 1) obj.Width = Math.Clamp(obj.Width + dx, 12, _data.Width - obj.X);
                        if (hy == 0) { var bottom = obj.Y + obj.Height; obj.Y = Math.Clamp(obj.Y + dy, 0, bottom - 12); obj.Height = bottom - obj.Y; }
                        if (hy == 1) obj.Height = Math.Clamp(obj.Height + dy, 12, _data.Height - obj.Y);
                        // Position and size updates without recreating the active Thumb mid-drag.
                        box.Width = obj.Width * _zoom; box.Height = obj.Height * _zoom;
                        Canvas.SetLeft(box, obj.X * _zoom); Canvas.SetTop(box, obj.Y * _zoom);
                        foreach (var child in _canvas.Children.OfType<Thumb>().ToArray())
                        {
                            if (child.Tag is ValueTuple<double, double> pos)
                            { Canvas.SetLeft(child, (obj.X + pos.Item1 * obj.Width) * _zoom - 4.5); Canvas.SetTop(child, (obj.Y + pos.Item2 * obj.Height) * _zoom - 4.5); }
                        }
                    };
                    thumb.Tag = (hx, hy);
                }
            }
        }
        private void OpenStudentPreview()
        {
            if (_data.Background.Length == 0) { MessageBox.Show(this, "Import a background image first."); return; }
            new SelectPlaceStudentPreview(_data) { Owner = this }.ShowDialog();
        }
    }

    // Shared interaction, but only Solution mode writes authoring mappings.
    public sealed class SelectPlacePlacementView : UserControl
    {
        private readonly SelectPlaceData _data;
        private readonly Canvas _canvas = new() { Background = Brushes.White };
        private readonly Dictionary<string, string> _placements = new();
        private readonly BitmapImage _bitmap;
        private readonly bool _authoring;
        private readonly bool _readOnly;
        public Dictionary<string,string> Placements => new(_placements);
        private double _scale = 1;
        public SelectPlacePlacementView(SelectPlaceData data, bool authoring, Dictionary<string,string>? initialPlacements = null, bool readOnly = false)
        {
            _data = data; _authoring = authoring; _readOnly = readOnly;
            _bitmap = SelectPlaceEditor.Decode(data.Background);
            if (authoring)
                foreach (var target in data.Objects.Where(o => o.IsTarget && o.CorrectSourceId != null))
                    _placements[target.Id] = target.CorrectSourceId!;
            if (initialPlacements != null)
            {
                _placements.Clear();
                foreach (var entry in initialPlacements) _placements[entry.Key] = entry.Value;
            }
            var root = new DockPanel(); Content = root;
            var bar = new WrapPanel { Margin = new Thickness(7) };
            DockPanel.SetDock(bar, Dock.Top); root.Children.Add(bar);
            var clear = new Button { Content = authoring ? "Clear solution" : "Reset", Padding = new Thickness(12,5,12,5) };
            clear.Click += (_, _) =>
            {
                if (_placements.Count > 0 && MessageBox.Show("Clear all placements?", "Confirm", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
                _placements.Clear();
                if (_authoring)
                    foreach (var target in _data.Objects.Where(x => x.IsTarget)) target.CorrectSourceId = null;
                Draw();
            };
            if (!_readOnly) bar.Children.Add(clear);
            bar.Children.Add(new TextBlock
            {
                Text = authoring
                    ? "  Drag a reusable blue source into each target to define the solution. Saved with the PBQ."
                    : "  Drag the answer images into targets. Sources remain reusable. This preview does not grade.",
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            });
            var scroller = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            root.Children.Add(scroller); scroller.Content = _canvas;
            Loaded += (_, _) =>
            {
                if (scroller.ViewportWidth > 0 && scroller.ViewportHeight > 0)
                    _scale = Math.Clamp(Math.Min((scroller.ViewportWidth - 25) / _data.Width, (scroller.ViewportHeight - 25) / _data.Height), .25, 1);
                Draw();
            };
        }
        private ImageBrush Crop(SelectPlaceObject source) => new(_bitmap)
        {
            Stretch = Stretch.Fill,
            ViewboxUnits = BrushMappingMode.RelativeToBoundingBox,
            Viewbox = new Rect(source.X / _data.Width, source.Y / _data.Height, source.Width / _data.Width, source.Height / _data.Height)
        };
        private void Draw()
        {
            _canvas.Children.Clear(); _canvas.Width = _data.Width * _scale; _canvas.Height = _data.Height * _scale;
            _canvas.Children.Add(new Image { Source = _bitmap, Width = _canvas.Width, Height = _canvas.Height, Stretch = Stretch.Fill, IsHitTestVisible = false });
            foreach (var source in _data.Objects.Where(x => !x.IsTarget))
            {
                if (_readOnly) continue;
                var hit = new Border { Width = source.Width * _scale, Height = source.Height * _scale, Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = "Drag " + source.Label };
                Canvas.SetLeft(hit, source.X * _scale); Canvas.SetTop(hit, source.Y * _scale); _canvas.Children.Add(hit);
                Point? start = null;
                hit.PreviewMouseLeftButtonDown += (_, e) => { start = e.GetPosition(hit); hit.CaptureMouse(); e.Handled = true; };
                hit.PreviewMouseMove += (_, e) =>
                {
                    if (start == null || e.LeftButton != MouseButtonState.Pressed) return;
                    var now = e.GetPosition(hit);
                    if (Math.Abs(now.X - start.Value.X) + Math.Abs(now.Y - start.Value.Y) < 8) return;
                    start = null; hit.ReleaseMouseCapture();
                    DragDrop.DoDragDrop(hit, new DataObject("CertExamStudio.SourceId", source.Id), DragDropEffects.Copy);
                };
                hit.PreviewMouseLeftButtonUp += (_, _) => { start = null; hit.ReleaseMouseCapture(); };
            }
            foreach (var target in _data.Objects.Where(x => x.IsTarget))
            {
                _placements.TryGetValue(target.Id, out var assigned);
                var src = _data.Objects.FirstOrDefault(x => !x.IsTarget && x.Id == assigned);
                var drop = new Border
                {
                    Width = target.Width * _scale, Height = target.Height * _scale,
                    BorderBrush = _authoring ? Brushes.IndianRed : Brushes.Transparent,
                    BorderThickness = new Thickness(_authoring ? 1.5 : 0),
                    Background = src == null ? Brushes.Transparent : Crop(src),
                    AllowDrop = !_readOnly
                };
                Canvas.SetLeft(drop, target.X * _scale); Canvas.SetTop(drop, target.Y * _scale); _canvas.Children.Add(drop);
                drop.DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent("CertExamStudio.SourceId") ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
                drop.Drop += (_, e) =>
                {
                    if (e.Data.GetData("CertExamStudio.SourceId") is string id && _data.Objects.Any(x => !x.IsTarget && x.Id == id))
                    {
                        _placements[target.Id] = id;
                        if (_authoring) target.CorrectSourceId = id;
                        Draw();
                    }
                    e.Handled = true;
                };
                if (_authoring)
                {
                    drop.MouseRightButtonUp += (_, e) =>
                    {
                        _placements.Remove(target.Id); target.CorrectSourceId = null; Draw(); e.Handled = true;
                    };
                    drop.ToolTip = "Drop a source here. Right-click to clear.";
                }
            }
        }
    }

    // Student preview never changes or reveals the stored correct mappings.
    public sealed class SelectPlaceStudentPreview : Window
    {
        private readonly SelectPlacePlacementView _view;
        public Dictionary<string,string> SavedPlacements { get; private set; } = new();
        public SelectPlaceStudentPreview(SelectPlaceData data, Dictionary<string,string>? existing = null)
        {
            Title = "Interactive Select and Place — Candidate Response";
            Width = 1220; Height = 810; MinWidth = 650; MinHeight = 470;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            var root = new DockPanel(); Content = root;
            var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8) };
            DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
            var ok = new Button { Content = "OK — Save Response", Padding = new Thickness(12,6,12,6), Margin = new Thickness(4) };
            ok.Click += (_, _) => { SavedPlacements = _view.Placements; DialogResult = true; Close(); };
            footer.Children.Add(ok);
            var cancel = new Button { Content = "Cancel", Padding = new Thickness(12,6,12,6), Margin = new Thickness(4) };
            cancel.Click += (_, _) => { DialogResult = false; Close(); };
            footer.Children.Add(cancel);
            _view = new SelectPlacePlacementView(data, authoring: false, initialPlacements: existing);
            root.Children.Add(_view);
        }
    }
}
