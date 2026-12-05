// Ported from CertExam Studio Alpha commit 2d3fa16 (HotAreaEditor.cs).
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
    public sealed class HotAreaData
    {
        public byte[] Background { get; set; } = Array.Empty<byte>();
        public double Width { get; set; } = 900;
        public double Height { get; set; } = 550;
        public bool MultipleTargets { get; set; }
        public List<HotAreaRegion> Regions { get; set; } = new();
    }
    public sealed class HotAreaRegion
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Label { get; set; } = "Area";
        public double X { get; set; }
        public double Y { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public bool IsCorrect { get; set; }
        public override string ToString() => Label;
    }
    public static class HotAreaBitmap
    {
        public static BitmapImage Decode(byte[] bytes)
        {
            using var ms = new MemoryStream(bytes);
            var image = new BitmapImage(); image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = ms; image.EndInit(); image.Freeze(); return image;
        }
    }
    public sealed class HotAreaEditor : Window
    {
        private readonly HotAreaData _data;
        private readonly TabControl _tabs = new();
        private readonly Canvas _canvas = new() { Background = Brushes.WhiteSmoke };
        private readonly ScrollViewer _scroller = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        private readonly Canvas _solutionCanvas = new() { Background = Brushes.White };
        private readonly ListBox _regions = new() { MinHeight = 150 };
        private readonly TextBlock _status = new() { Margin = new Thickness(6), TextWrapping = TextWrapping.Wrap };
        private readonly CheckBox _multiple = new() { Content = "Allow multiple correct areas", Margin = new Thickness(6) };
        private HotAreaRegion? _selected;
        private Point? _start;
        private Rectangle? _drawing;
        private double _zoom = 1;
        private bool _drawingMode;
        private bool _backgroundResizeMode;
        private TextBox? _widthEditor, _heightEditor;

        private readonly Stack<string> _undoHistory = new();
        private readonly Stack<string> _redoHistory = new();
        private Button? _undoButton, _redoButton;
        private string Capture() => JsonSerializer.Serialize(_data);
        private void UpdateHistoryButtons()
        {
            if (_undoButton != null) _undoButton.IsEnabled = _undoHistory.Count > 0;
            if (_redoButton != null) _redoButton.IsEnabled = _redoHistory.Count > 0;
        }
        private void Remember()
        {
            if (_undoHistory.Count >= 50)
            {
                var retained = _undoHistory.Reverse().Skip(1).ToArray(); _undoHistory.Clear();
                foreach (var snapshot in retained) _undoHistory.Push(snapshot);
            }
            if (_restoringHistory) return;
            _undoHistory.Push(Capture()); _redoHistory.Clear(); UpdateHistoryButtons();
        }
        private bool _restoringHistory;
        private void Restore(string json)
        {
            var saved = JsonSerializer.Deserialize<HotAreaData>(json);
            if (saved == null) return;
            _data.Background = saved.Background;
            _data.Width = saved.Width; _data.Height = saved.Height;
            _data.MultipleTargets = saved.MultipleTargets;
            _data.Regions = saved.Regions;
            _selected = null;
            if (_widthEditor != null) _widthEditor.Text = _data.Width.ToString("0");
            if (_heightEditor != null) _heightEditor.Text = _data.Height.ToString("0");
            _restoringHistory = true;
            _multiple.IsChecked = saved.MultipleTargets;
            _restoringHistory = false;
            Refresh();
            DrawSolution();
        }
        // v2.6.3.2: Remember one completed graphical drag as one undo action.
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
        public HotAreaData Result => _data;
        public HotAreaEditor(HotAreaData? original)
        {
            _data = original == null ? new HotAreaData() : JsonSerializer.Deserialize<HotAreaData>(JsonSerializer.Serialize(original))!;
            Title = "Hotspot / Hot Area — PBQ Designer"; Width = 1240; Height = 840; MinWidth = 740; MinHeight = 490;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            var host = new DockPanel(); Content = host;
            var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8) };
            DockPanel.SetDock(buttons, Dock.Bottom); host.Children.Add(buttons);
            Button(buttons, "Save PBQ", () => { if (_data.Background.Length == 0) { MessageBox.Show(this, "Import an image first."); return; } if (MessageBox.Show(this, "Save these Hot Area PBQ changes?", "Confirm Save PBQ", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes) DialogResult = true; });
            Button(buttons, "Cancel", () => DialogResult = false);
            host.Children.Add(_tabs);
            var design = new TabItem { Header = "1. Question Design" }; var solution = new TabItem { Header = "2. Solution" };
            _tabs.Items.Add(design); _tabs.Items.Add(solution);
            var root = new DockPanel(); design.Content = root;
            var toolbar = new WrapPanel { Margin = new Thickness(8) }; DockPanel.SetDock(toolbar, Dock.Top); root.Children.Add(toolbar);
            _undoButton = Button(toolbar, "Undo", UndoStep);
            _redoButton = Button(toolbar, "Redo", RedoStep);
            UpdateHistoryButtons();
            Button(toolbar, "Import image", Import);
            Button(toolbar, "Draw hot area", () => { _drawingMode = true; _backgroundResizeMode = false; _status.Text = "Drag across the image to draw a clickable region."; Redraw(); });
            // v2.6.3.2: Image resize is separate from editing the red hotspot rectangles.
            Button(toolbar, "Resize background", () =>
            {
                _drawingMode = false; _backgroundResizeMode = true; _selected = null;
                _regions.SelectedItem = null;
                _status.Text = "Drag a corner of the full background image to resize proportionally. Hot areas scale with it.";
                Redraw();
            });
            Button(toolbar, "Select / edit hot area", () =>
            {
                _drawingMode = false; _backgroundResizeMode = false;
                var selected = _regions.SelectedItem as HotAreaRegion;
                if (selected == null || !_data.Regions.Contains(selected)) selected = _data.Regions.FirstOrDefault();
                _selected = selected;
                if (selected != null) _regions.SelectedItem = selected;
                _status.Text = selected == null ? "No hot areas available." : "Drag the red center handle to move or an edge handle to resize this hot area.";
                Redraw();
            });
            Button(toolbar, "Delete selected", DeleteSelectedRegion);
            Button(toolbar, "−", () => SetZoom(_zoom - .25)); Button(toolbar, "+", () => SetZoom(_zoom + .25));
            Button(toolbar, "100%", () => SetZoom(1));
            var split = new Grid(); split.ColumnDefinitions.Add(new ColumnDefinition()); split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) }); root.Children.Add(split);
            split.Children.Add(_scroller); _scroller.Content = _canvas;
            var side = new StackPanel { Margin = new Thickness(10) }; Grid.SetColumn(side, 1); split.Children.Add(side);
            side.Children.Add(new TextBlock { Text = "Hot areas", FontSize = 17, FontWeight = FontWeights.SemiBold }); side.Children.Add(_regions);
            _regions.SelectionChanged += (_, _) =>
            {
                var selected = _regions.SelectedItem as HotAreaRegion;
                if (selected == null) return;
                _drawingMode = false;
                _backgroundResizeMode = false;
                _selected = selected;
                Redraw();
            };
            side.Children.Add(_status);
            side.Children.Add(new TextBlock { Text = "Resize background (image pixels)", Margin = new Thickness(0,14,0,3) });
            var width = new TextBox { Text = _data.Width.ToString("0"), Margin = new Thickness(0,0,0,4) };
            var height = new TextBox { Text = _data.Height.ToString("0") }; _widthEditor = width; _heightEditor = height; side.Children.Add(width); side.Children.Add(height);
            Button(side, "Apply image dimensions", () =>
            {
                if (!double.TryParse(width.Text, out var w) || !double.TryParse(height.Text, out var h) || !double.IsFinite(w) || !double.IsFinite(h) || w < 150 || h < 150 || w > 5000 || h > 5000)
                { MessageBox.Show("Dimensions must be 150 to 5000 pixels."); return; }
                Remember();
                foreach (var r in _data.Regions) { r.X *= w / _data.Width; r.Width *= w / _data.Width; r.Y *= h / _data.Height; r.Height *= h / _data.Height; }
                _data.Width = w; _data.Height = h; Redraw();
            });
            side.Children.Add(new TextBlock { Text = "Drag-to-draw a region. Select its outline, then drag it or use the eight resize handles. Coordinates are stored relative to the background image.", TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray, Margin = new Thickness(0,12,0,0) });
            var solutionRoot = new DockPanel();
            solution.Content = solutionRoot;
            var solutionControls = new StackPanel();
            var solutionSidebar = new Border
            {
                Width = 270,
                Padding = new Thickness(12),
                BorderBrush = SystemColors.ControlDarkBrush,
                BorderThickness = new Thickness(1, 0, 0, 0),
                Child = solutionControls
            };
            DockPanel.SetDock(solutionSidebar, Dock.Right);
            solutionRoot.Children.Add(solutionSidebar);
            solutionRoot.Children.Add(new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = _solutionCanvas
            });
            solutionControls.Children.Add(new TextBlock
            {
                Text = "Hot areas", FontSize = 17, FontWeight = FontWeights.SemiBold
            });
            solutionControls.Children.Add(new TextBlock
            {
                Text = "Click a hot area to toggle whether it is correct.",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 6)
            });
            _multiple.IsChecked = _data.MultipleTargets;
            _multiple.Checked += (_, _) => { if (_data.MultipleTargets == false) Remember(); _data.MultipleTargets = true; DrawSolution(); };
            _multiple.Unchecked += (_, _) => { if (_data.MultipleTargets == true) Remember(); _data.MultipleTargets = false; var first = _data.Regions.FirstOrDefault(r => r.IsCorrect); foreach (var r in _data.Regions) r.IsCorrect = ReferenceEquals(r, first); DrawSolution(); };
            solutionControls.Children.Add(_multiple);
            var clearSolution = Button(solutionControls, "Clear solution", () =>
            {
                Remember();
                foreach (var region in _data.Regions) region.IsCorrect = false;
                DrawSolution();
            });
            clearSolution.HorizontalAlignment = HorizontalAlignment.Left;
            _tabs.SelectionChanged += (_, e) => { if (ReferenceEquals(e.Source, _tabs) && _tabs.SelectedItem == solution) DrawSolution(); };
            _canvas.MouseLeftButtonDown += OnDown; _canvas.MouseMove += OnMove; _canvas.MouseLeftButtonUp += OnUp;
            // v2.6.2.10: Delete acts only on selected regions in Question Design.
            // Never intercept Delete while editing text or when using modified shortcuts.
            PreviewKeyDown += (_, e) =>
            {
                if (Keyboard.FocusedElement is TextBoxBase) return;
                if (Keyboard.Modifiers == ModifierKeys.Control)
                {
                    if (e.Key == Key.Z) { UndoStep(); e.Handled = true; }
                    else if (e.Key == Key.Y) { RedoStep(); e.Handled = true; }
                    return;
                }
                if (e.Key == Key.Delete && Keyboard.Modifiers == ModifierKeys.None &&
                    _tabs.SelectedItem == design && _selected != null)
                {
                    DeleteSelectedRegion();
                    e.Handled = true;
                }
            };
            Refresh();
        }
        // v2.6.2.10: Shared handler for toolbar deletion and the Delete shortcut.
        // Remember() snapshots the entire region collection for single-step Undo.
        private void DeleteSelectedRegion()
        {
            if (_selected == null || !_data.Regions.Contains(_selected)) return;
            Remember();
            _data.Regions.Remove(_selected);
            _selected = null;
            Refresh();
        }

        private static Button Button(Panel panel, string title, Action click)
        {
            var b = new Button { Content = title, Margin = new Thickness(3), Padding = new Thickness(9,5,9,5) }; b.Click += (_, _) => click(); panel.Children.Add(b); return b;
        }
        private void Import()
        {
            var dialog = new OpenFileDialog { Filter = "Images|*.jpg;*.jpeg;*.png;*.bmp;*.gif" };
            if (dialog.ShowDialog(this) != true) return;
            try
            {
                using var file = File.OpenRead(dialog.FileName);
                if (file.Length is <= 0 or > 10 * 1024 * 1024)
                    throw new InvalidDataException("Choose an image up to 10 MB.");
                var bytes = new byte[(int)file.Length];
                file.ReadExactly(bytes);
                var image = HotAreaBitmap.Decode(bytes);
                if (_data.Regions.Count > 0 &&
                    MessageBox.Show(this, "Replacing the image clears existing hot areas. Continue?",
                        "Replace image", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
                Remember();
                _data.Background = bytes;
                _data.Width = image.PixelWidth;
                _data.Height = image.PixelHeight;
                _data.Regions.Clear();
                _selected = null;
                if (_widthEditor != null) _widthEditor.Text = _data.Width.ToString("0");
                if (_heightEditor != null) _heightEditor.Text = _data.Height.ToString("0");
                Refresh();
            }
            catch (Exception error)
            {
                MessageBox.Show(this, error.Message, "Could Not Open Background Image");
            }
        }
        private void SetZoom(double requested) { _zoom = Math.Clamp(requested,.25,4); Redraw(); }
        private void Refresh() { _regions.ItemsSource = null; _regions.ItemsSource = _data.Regions; Redraw(); }
        private void Redraw()
        {
            _canvas.Children.Clear(); _canvas.Width = _data.Width * _zoom; _canvas.Height = _data.Height * _zoom;
            if (_data.Background.Length != 0) _canvas.Children.Add(new Image { Source = HotAreaBitmap.Decode(_data.Background), Width = _canvas.Width, Height = _canvas.Height, Stretch = Stretch.Fill, IsHitTestVisible = false });
            if (_backgroundResizeMode && _data.Background.Length > 0)
            {
                // Keep authored hotspots visible as overlays when resizing the background.
                var overlays = new List<(Border Border, HotAreaRegion Region)>();
                foreach (var region in _data.Regions)
                {
                    var outline = new Border { BorderBrush = Brushes.Red, BorderThickness = new Thickness(2),
                        Background = Brushes.Transparent, IsHitTestVisible = false,
                        Width = region.Width * _zoom, Height = region.Height * _zoom };
                    Canvas.SetLeft(outline, region.X * _zoom);
                    Canvas.SetTop(outline, region.Y * _zoom);
                    _canvas.Children.Add(outline);
                    overlays.Add((outline, region));
                }
                // Four corners, aspect ratio locked; no region dimensions change until the drag finishes.
                foreach (var (horizontal, vertical) in new[] { (0,0), (1,0), (0,1), (1,1) })
                {
                    var handle = new Thumb { Width = 15, Height = 15, Background = Brushes.White,
                        BorderBrush = Brushes.SteelBlue, BorderThickness = new Thickness(2),
                        Cursor = horizontal == vertical ? Cursors.SizeNWSE : Cursors.SizeNESW };
                    Canvas.SetLeft(handle, horizontal * _canvas.Width - handle.Width / 2);
                    Canvas.SetTop(handle, vertical * _canvas.Height - handle.Height / 2);
                    _canvas.Children.Add(handle);
                    double originalWidth = _data.Width, originalHeight = _data.Height, deltaWidth = 0;
                    handle.DragStarted += (_, _) =>
                    {
                        originalWidth = _data.Width; originalHeight = _data.Height; deltaWidth = 0;
                        BeginGeometryDrag();
                    };
                    handle.DragDelta += (_, e) =>
                    {
                        deltaWidth += (horizontal == 1 ? 1 : -1) * e.HorizontalChange / _zoom;
                        double nextWidth = Math.Clamp(originalWidth + deltaWidth, 200, 5000);
                        double nextHeight = nextWidth * originalHeight / originalWidth;
                        if (nextHeight < 150 || nextHeight > 5000) return;
                        _data.Width = nextWidth; _data.Height = nextHeight;
                        _canvas.Width = nextWidth * _zoom; _canvas.Height = nextHeight * _zoom;
                        var image = _canvas.Children.OfType<Image>().FirstOrDefault();
                        if (image != null) { image.Width = _canvas.Width; image.Height = _canvas.Height; }
                        double sx = nextWidth / originalWidth, sy = nextHeight / originalHeight;
                        foreach (var (outline, region) in overlays)
                        {
                            outline.Width = region.Width * sx * _zoom;
                            outline.Height = region.Height * sy * _zoom;
                            Canvas.SetLeft(outline, region.X * sx * _zoom);
                            Canvas.SetTop(outline, region.Y * sy * _zoom);
                        }
                        Canvas.SetLeft(handle, horizontal * _canvas.Width - handle.Width / 2);
                        Canvas.SetTop(handle, vertical * _canvas.Height - handle.Height / 2);
                    };
                    handle.DragCompleted += (_, _) =>
                    {
                        double newWidth = _data.Width, newHeight = _data.Height;
                        _data.Width = originalWidth; _data.Height = originalHeight;
                        double sx = newWidth / originalWidth, sy = newHeight / originalHeight;
                        foreach (var region in _data.Regions)
                        {
                            region.X *= sx; region.Y *= sy;
                            region.Width *= sx; region.Height *= sy;
                        }
                        _data.Width = newWidth; _data.Height = newHeight;
                        if (_widthEditor != null) _widthEditor.Text = newWidth.ToString("0");
                        if (_heightEditor != null) _heightEditor.Text = newHeight.ToString("0");
                        EndGeometryDrag();
                        Redraw();
                    };
                }
                return;
            }
            foreach (var r in _data.Regions)
            {
                var border = new Border { Width = r.Width * _zoom, Height = r.Height * _zoom, BorderBrush = Brushes.Red, BorderThickness = new Thickness(2), Background = Brushes.Transparent, ToolTip = r.Label };
                Canvas.SetLeft(border,r.X * _zoom); Canvas.SetTop(border,r.Y * _zoom); _canvas.Children.Add(border);
                border.MouseLeftButtonDown += (_,e) => { if (_drawingMode || _backgroundResizeMode) return; _selected = r; _regions.SelectedItem = r; e.Handled = true; Redraw(); };
                if (!ReferenceEquals(r,_selected) || _drawingMode || _backgroundResizeMode) continue;
                // Eight resizing handles: corners, edges, and side midpoints.


                foreach (var (hx, hy) in new (double X, double Y)[]
                {
                    (0, 0), (0.5, 0), (1, 0),
                   (0, 0.5),           (1, 0.5),
                   (0, 1), (0.5, 1), (1, 1)
                })



                {
                    var thumb = new Thumb { Width = 13, Height = 13, Background = Brushes.White, BorderBrush = Brushes.DarkRed, BorderThickness = new Thickness(1), Cursor = Cursors.SizeAll };
                    Canvas.SetLeft(thumb,(r.X + hx*r.Width)*_zoom - 6.5); Canvas.SetTop(thumb,(r.Y + hy*r.Height)*_zoom - 6.5); _canvas.Children.Add(thumb);
                    thumb.Tag = (hx,hy);
                    thumb.DragStarted += (_, _) => BeginGeometryDrag();
                    thumb.DragDelta += (_,e) =>
                    {
                        var dx = e.HorizontalChange/_zoom; var dy=e.VerticalChange/_zoom;
                        if (hx==0) { var end=r.X+r.Width; r.X=Math.Clamp(r.X+dx,0,end-10); r.Width=end-r.X; }
                        else if(hx==1) r.Width=Math.Clamp(r.Width+dx,10,_data.Width-r.X);
                        if (hy==0) { var end=r.Y+r.Height; r.Y=Math.Clamp(r.Y+dy,0,end-10); r.Height=end-r.Y; }
                        else if(hy==1) r.Height=Math.Clamp(r.Height+dy,10,_data.Height-r.Y);
                        border.Width = r.Width * _zoom; border.Height = r.Height * _zoom;
                        Canvas.SetLeft(border, r.X * _zoom); Canvas.SetTop(border, r.Y * _zoom);
                        foreach (var h in _canvas.Children.OfType<Thumb>())
                        {
                            if (h.Tag is ValueTuple<double,double> pos)
                            {
                                Canvas.SetLeft(h, (r.X + pos.Item1*r.Width)*_zoom - h.Width/2);
                                Canvas.SetTop(h, (r.Y + pos.Item2*r.Height)*_zoom - h.Height/2);
                            }
                        }
                    };
                    thumb.DragCompleted += (_,_) => { EndGeometryDrag(); Redraw(); };
                }
                // Drag area by center handle to avoid blocking draw/edit gestures.
                var move = new Thumb { Width = 14, Height = 14, Background = Brushes.DarkRed, Opacity=.8, Cursor = Cursors.SizeAll };
                Canvas.SetLeft(move,(r.X+r.Width/2)*_zoom-7); Canvas.SetTop(move,(r.Y+r.Height/2)*_zoom-7); _canvas.Children.Add(move);
                move.DragStarted += (_, _) => BeginGeometryDrag();
                move.DragDelta += (_,e) =>
                {
                    r.X=Math.Clamp(r.X+e.HorizontalChange/_zoom,0,_data.Width-r.Width);
                    r.Y=Math.Clamp(r.Y+e.VerticalChange/_zoom,0,_data.Height-r.Height);
                    Canvas.SetLeft(border,r.X*_zoom); Canvas.SetTop(border,r.Y*_zoom);
                    foreach (var h in _canvas.Children.OfType<Thumb>())
                    {
                        if (h.Tag is ValueTuple<double,double> pos)
                        {
                            Canvas.SetLeft(h,(r.X+pos.Item1*r.Width)*_zoom-h.Width/2);
                            Canvas.SetTop(h,(r.Y+pos.Item2*r.Height)*_zoom-h.Height/2);
                        }
                    }
                    Canvas.SetLeft(move,(r.X+r.Width/2)*_zoom-move.Width/2);
                    Canvas.SetTop(move,(r.Y+r.Height/2)*_zoom-move.Height/2);
                };
                move.DragCompleted += (_,_) => { EndGeometryDrag(); Redraw(); };
            }
        }
        private void OnDown(object sender, MouseButtonEventArgs e)
        {
            if (!_drawingMode || _backgroundResizeMode || _data.Background.Length == 0) return;
            _start = e.GetPosition(_canvas);
            _drawing = new Rectangle { Stroke = Brushes.Red, StrokeThickness = 2, Fill = Brushes.Transparent };
            Canvas.SetLeft(_drawing,_start.Value.X); Canvas.SetTop(_drawing,_start.Value.Y); _canvas.Children.Add(_drawing); _canvas.CaptureMouse(); e.Handled = true;
        }
        private void OnMove(object sender, MouseEventArgs e)
        {
            if (_start == null || _drawing == null) return;
            var now=e.GetPosition(_canvas); double x=Math.Clamp(Math.Min(_start.Value.X,now.X),0,_canvas.Width);
            double y=Math.Clamp(Math.Min(_start.Value.Y,now.Y),0,_canvas.Height);
            Canvas.SetLeft(_drawing,x); Canvas.SetTop(_drawing,y);
            _drawing.Width=Math.Max(0,Math.Min(_canvas.Width,Math.Max(_start.Value.X,now.X))-x);
            _drawing.Height=Math.Max(0,Math.Min(_canvas.Height,Math.Max(_start.Value.Y,now.Y))-y);
        }
        private void OnUp(object sender, MouseButtonEventArgs e)
        {
            if (_start == null || _drawing == null) return;
            _canvas.ReleaseMouseCapture(); var rect=_drawing; _drawing=null; _start=null;
            if (rect.Width>=10 && rect.Height>=10)
            {
                var r = new HotAreaRegion { Label = $"Area {_data.Regions.Count+1}", X=Canvas.GetLeft(rect)/_zoom,Y=Canvas.GetTop(rect)/_zoom,Width=rect.Width/_zoom,Height=rect.Height/_zoom };
                Remember(); _data.Regions.Add(r); _selected = r; Refresh(); _regions.SelectedItem=r;
            }
            else Redraw();
        }
        private void DrawSolution()
        {
            var canvas = _solutionCanvas;
            canvas.Children.Clear();
            canvas.Width = _data.Width;
            canvas.Height = _data.Height;
            if (_data.Background.Length > 0) canvas.Children.Add(new Image { Source=HotAreaBitmap.Decode(_data.Background), Width=_data.Width, Height=_data.Height, Stretch=Stretch.Fill, IsHitTestVisible=false });
            foreach (var r in _data.Regions)
            {
                var border=new Border { Width=r.Width, Height=r.Height, BorderBrush=r.IsCorrect?Brushes.Green:Brushes.Red,
                    BorderThickness=new Thickness(3), Background=r.IsCorrect?new SolidColorBrush(Color.FromArgb(60,0,170,0)):Brushes.Transparent, Cursor=Cursors.Hand, ToolTip = "Click to toggle correct area: " + r.Label };
                Canvas.SetLeft(border,r.X);Canvas.SetTop(border,r.Y);canvas.Children.Add(border);
                border.MouseLeftButtonDown += (_,e) =>
                {
                    // Capture prior state BEFORE clearing the other regions.
                    // This permits click-again-to-deselect in single-area mode.
                    Remember(); bool wasSelected = r.IsCorrect;
                    if (!_data.MultipleTargets)
                        foreach (var other in _data.Regions) other.IsCorrect = false;
                    r.IsCorrect = !wasSelected;
                    DrawSolution();
                    e.Handled = true;
                };
            }
        }
    }
}
