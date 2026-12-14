using System;
using Eto.Drawing;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

public sealed partial class MainForm
{
    private const int DefaultExplorerHeight = 400;
    private const int DefaultSidebarWidth = 270;
    private const int DockDividerWidth = 10;
    private static readonly Color DockDividerColor = Color.FromRgb(0xd6cde8);
    private const string DockDragFormat = "application/x-certexam-dock-item";
    private bool closingWorkspace;

    private enum DockPosition { Top, Left, Right, Floating, Hidden }

    private sealed class DockItem(string title, Size size, DockPosition home)
    {
        internal string Title { get; } = title;
        internal Size Size { get; } = size;
        internal DockPosition Home { get; } = home;
        internal DockPosition Position { get; set; } = home;
        internal Control Content { get; set; } = null!;
        internal Form? Window { get; set; }
    }

    private Control CreateDockingWorkspace(Command create, Command open, Command exit, Command about)
    {
        var menu = new DockItem("Menu Bar", new Size(455, 48), DockPosition.Top);
        var toolbar = new DockItem("Toolbar", new Size(320, 48), DockPosition.Top);
        var examExplorer = new DockItem("Exam Explorer", new Size(300, 420), DockPosition.Left);
        var examProperties = new DockItem("Properties", new Size(300, 360), DockPosition.Left);
        DockItem[] items = [menu, toolbar, examExplorer, examProperties];

        var reset = new Command
        {
            MenuText = "Set Default Layout",
            Shortcut = Application.Instance.CommonModifier | Keys.Shift | Keys.L
        };
        var showExplorer = new Command { MenuText = "Show Exam Explorer", Enabled = false };
        var showProperties = new Command { MenuText = "Show Properties", Enabled = false };
        MenuBar BuildMenu() => new()
        {
            Items =
            {
                new SubMenuItem
                {
                    Text = "&File",
                    Items =
                    {
                        create, open, CreateRecentExamsMenu(), closeExam,
                        new SeparatorMenuItem(),
                        saveExam, saveAs, saveCopy,
                        new SubMenuItem { Text = "Auto Save", Items = { autoSave, autoSaveInterval } },
                        new SeparatorMenuItem(),
                        printExam, importPdf,
                        new SeparatorMenuItem(),
                        exit
                    }
                },
                new SubMenuItem { Text = "&View", Items = { preview, showExplorer, showProperties, reset } },
                new SubMenuItem { Text = "E&xam", Items = { addCase, deleteCase } },
                new SubMenuItem { Text = "&Question", Items = { addChoice } },
                new SubMenuItem { Text = "&Help", Items = { about } }
            }
        };
        Menu = BuildMenu();

        var menuHost = new Panel();
        var toolbarHost = new Panel();
        var left = CreateSidebar();
        var right = CreateSidebar();
        var leftHost = new Panel();
        var rightHost = new Panel();
        var centerRight = new Splitter
        {
            Orientation = Orientation.Horizontal, FixedPanel = SplitterFixedPanel.Panel2,
            RelativePosition = DefaultSidebarWidth,
            SplitterWidth = DockDividerWidth, BackgroundColor = DockDividerColor,
            Panel1MinimumSize = 250, Panel2MinimumSize = 160
        };
        var workspace = new Splitter
        {
            Orientation = Orientation.Horizontal, FixedPanel = SplitterFixedPanel.Panel1,
            SplitterWidth = DockDividerWidth, BackgroundColor = DockDividerColor,
            Panel1MinimumSize = 160, Panel2MinimumSize = 250
        };
        var center = new Panel { Content = editorHost };
        var workspaceHost = new Panel { Padding = new Padding(12, 6), Content = center };

        DockItem? dragging = null;
        DockPosition? dropPosition = null;
        PointF dropLocation = default;
        var dragOffset = new PointF(12, 12);
        Bitmap? dragPreview = null;
        var targets = new Panel { Visible = false };
        var top = DockTarget("Dock at top", DockPosition.Top);
        var leftEdge = DockTarget("Dock left", DockPosition.Left);
        var rightEdge = DockTarget("Dock right", DockPosition.Right);
        var floatTarget = DockTarget("Float window", DockPosition.Floating);
        RegisterDropTarget(editorHost, DockPosition.Floating);
        targets.Content = new TableLayout
        {
            Spacing = new Size(6, 0),
            Rows = { new TableRow(leftEdge, top, new TableCell(floatTarget, true), rightEdge) }
        };

        void UpdateSidebars()
        {
            var leftExplorer = At(examExplorer, DockPosition.Left);
            var leftProperties = At(examProperties, DockPosition.Left);
            var rightExplorer = At(examExplorer, DockPosition.Right);
            var rightProperties = At(examProperties, DockPosition.Right);
            // Detach both sides before moving any panel to a new native parent.
            bool leftChanged = ClearChangedSidebar(leftHost, left, leftExplorer, leftProperties);
            bool rightChanged = ClearChangedSidebar(rightHost, right, rightExplorer, rightProperties);
            if (leftChanged) FillSidebar(leftHost, left, leftExplorer, leftProperties);
            if (rightChanged) FillSidebar(rightHost, right, rightExplorer, rightProperties);
            bool hasLeft = leftHost.Content != null;
            bool hasRight = rightHost.Content != null;
            if (hasLeft != (workspace.Panel1 != null))
            {
                workspaceHost.Content = null;
                if (hasLeft)
                {
                    workspace.Panel1 = leftHost;
                    workspace.Panel2 = center;
                    workspaceHost.Content = workspace;
                    workspace.Position = DefaultSidebarWidth;
                }
                else
                {
                    workspace.Panel1 = workspace.Panel2 = null;
                    workspaceHost.Content = center;
                }
            }
            if (hasRight != (centerRight.Panel2 != null))
            {
                if (hasRight)
                {
                    center.Content = null;
                    centerRight.Panel1 = editorHost;
                    centerRight.Panel2 = rightHost;
                    center.Content = centerRight;
                    centerRight.RelativePosition = DefaultSidebarWidth;
                }
                else
                {
                    center.Content = null;
                    centerRight.Panel1 = centerRight.Panel2 = null;
                    center.Content = editorHost;
                }
            }
        }

        static Control? At(DockItem item, DockPosition position) =>
            item.Position == position ? item.Content : null;

        void UpdateTop(DockItem item)
        {
            var host = item == menu ? menuHost : toolbarHost;
            host.Content = At(item, DockPosition.Top);
            host.Visible = host.Content != null;
            if (item == menu)
                Menu = host.Visible ? BuildMenu() : null;
        }

        void UpdateDock(DockItem item)
        {
            if (item.Home == DockPosition.Top) UpdateTop(item);
            else
            {
                UpdateSidebars();
                showExplorer.Enabled = examExplorer.Position == DockPosition.Hidden;
                showProperties.Enabled = examProperties.Position == DockPosition.Hidden;
            }
        }

        void SnapFloatingWindow(DockItem item, Form window)
        {
            if (closingWorkspace || item.Window != window || item.Position != DockPosition.Floating) return;
            const int edgeDistance = 44;
            var pointer = workspaceHost.PointFromScreen(Mouse.Position);
            if (item.Home == DockPosition.Top)
            {
                var topPoint = Content.PointFromScreen(Mouse.Position);
                if (topPoint.X >= 0 && topPoint.X <= workspaceHost.Width &&
                    Math.Abs(topPoint.Y) <= edgeDistance)
                    Place(item, DockPosition.Top, default);
                return;
            }
            if (pointer.Y < 0 || pointer.Y > workspaceHost.Height) return;
            if (Math.Abs(pointer.X) <= edgeDistance)
                Place(item, DockPosition.Left, default);
            else if (Math.Abs(pointer.X - workspaceHost.Width) <= edgeDistance)
                Place(item, DockPosition.Right, default);
        }

        void Place(DockItem item, DockPosition position, PointF location)
        {
            if (item.Position == position)
            {
                if (item.Window is { } existing)
                    existing.Location = new Point((int)location.X, (int)location.Y);
                return;
            }
            item.Position = position;
            if (item.Window is { } oldWindow)
                oldWindow.Close();
            else
                UpdateDock(item);
            if (position != DockPosition.Floating) return;

            var window = new Form
            {
                Title = $"{item.Title} — CertExam Studio",
                Owner = this,
                ClientSize = item.Size,
                BackgroundColor = Surface,
                Location = new Point((int)location.X, (int)location.Y),
                Content = item.Content
            };
            if (item == menu) window.Menu = BuildMenu();
            else window.KeyDown += ResetShortcut;
            item.Window = window;
            window.Closing += (_, _) => window.Content = null;
            window.Closed += (_, _) =>
            {
                item.Window = null;
                if (closingWorkspace) return;
                if (item.Position == DockPosition.Floating)
                    item.Position = item.Home == DockPosition.Top ? item.Home : DockPosition.Hidden;
                UpdateDock(item);
            };
            TrackFloatingWindowMove(window, () => SnapFloatingWindow(item, window));
            window.Show();
        }

        Control DockTarget(string caption, DockPosition position)
        {
            var target = new Panel
            {
                BackgroundColor = Lavender, Padding = new Padding(14, 9),
                Content = Heading(caption)
            };
            RegisterDropTarget(target, position);
            return target;
        }

        void RegisterDropTarget(Control target, DockPosition position)
        {
            target.AllowDrop = true;
            bool Accepts() => dragging != null && (position == DockPosition.Floating ||
                (dragging.Home == DockPosition.Top ? position == DockPosition.Top : position != DockPosition.Top));
            void UpdateEffect(object? sender, DragEventArgs args) =>
                args.Effects = Accepts() ? DragEffects.Move : DragEffects.None;
            target.DragEnter += UpdateEffect;
            target.DragOver += UpdateEffect;
            target.DragDrop += (_, args) =>
            {
                if (!Accepts()) return;
                dropPosition = position;
                var pointer = Mouse.Position;
                dropLocation = new PointF(pointer.X - dragOffset.X, pointer.Y - dragOffset.Y);
                args.Effects = DragEffects.Move;
            };
        }

        Control Grip(DockItem item, string label)
        {
            var grip = new Drawable
            {
                Size = new Size(label.Length > 1 ? 145 : 22, 22),
                Cursor = new Cursor(CursorType.Move),
                ToolTip = $"Drag {item.Title} to dock or float"
            };
            grip.Paint += (_, args) => args.Graphics.DrawText(SystemFonts.Bold(), Purple, 4, 3, label);
            PointF start = default;
            grip.MouseDown += (_, args) => start = args.Location;
            grip.MouseMove += (_, args) =>
            {
                if (dragging != null || !args.Buttons.HasFlag(MouseButtons.Primary) ||
                    (Math.Abs(args.Location.X - start.X) < 5 && Math.Abs(args.Location.Y - start.Y) < 5)) return;
                dragging = item;
                dropPosition = null;
                bool isBar = item.Home == DockPosition.Top;
                top.Visible = isBar;
                leftEdge.Visible = rightEdge.Visible = !isBar;
                targets.Visible = true;
                var data = new DataObject();
                data.SetString(item.Title, DockDragFormat);
                dragPreview = CreateDockPreview(item);
                grip.DoDragDrop(data, DragEffects.Move, dragPreview, dragOffset);
            };
            grip.DragEnd += (_, _) =>
            {
                var destination = dropPosition;
                var location = dropLocation;
                var completedPreview = dragPreview;
                dragPreview = null;
                dragging = null;
                targets.Visible = false;
                Application.Instance.AsyncInvoke(() =>
                {
                    completedPreview?.Dispose();
                    if (!closingWorkspace && destination is { } position)
                        Place(item, position, location);
                });
            };
            return grip;
        }

        menu.Content = new Panel { Padding = new Padding(10, 0), Content = Grip(menu, "⠿  Menu Bar") };
        toolbar.Content = new TableLayout
        {
            Rows = { new TableRow(Grip(toolbar, "⠿"), new TableCell(CreateExamToolbar(open), true)) }
        };
        examExplorer.Content = Section(Grip(examExplorer, "Exam Explorer"), explorerHost);
        examProperties.Content = Section(Grip(examProperties, "Properties"), properties);
        menuHost.Content = menu.Content;
        toolbarHost.Content = toolbar.Content;
        UpdateSidebars();
        left.Position = DefaultExplorerHeight;

        showExplorer.Executed += (_, _) => Place(examExplorer, examExplorer.Home, default);
        showProperties.Executed += (_, _) => Place(examProperties, examProperties.Home, default);
        reset.Executed += (_, _) =>
        {
            foreach (var item in items) Place(item, item.Home, default);
            workspace.Position = DefaultSidebarWidth;
            left.Position = right.Position = DefaultExplorerHeight;
            Focus();
        };
        void ResetShortcut(object? sender, KeyEventArgs args)
        {
            if (args.KeyData != reset.Shortcut) return;
            reset.Execute();
            args.Handled = true;
        }
        KeyDown += (_, args) =>
        {
            if (menu.Window != null) ResetShortcut(this, args);
        };
        Closed += (_, _) =>
        {
            closingWorkspace = true;
            foreach (var item in items) item.Window?.Close();
        };

        return new TableLayout
        {
            Spacing = new Size(0, 6),
            Rows =
            {
                new TableRow(new TableCell(menuHost, true)),
                new TableRow(new TableCell(toolbarHost, true)),
                new TableRow(new TableCell(targets, true)),
                new TableRow(new TableCell(workspaceHost, true)) { ScaleHeight = true },
                new TableRow(new Panel
                {
                    Padding = new Padding(8, 4), BackgroundColor = Lavender,
                    Content = new StackLayout
                    {
                        Orientation = Orientation.Horizontal, Spacing = 10,
                        Items = { selectionScope, questionCount, status, new Label { Text = "CertExam Studio 2.0 · Gamma", TextColor = Ink } }
                    }
                })
            }
        };
    }

    private static void TrackFloatingWindowMove(Form window, Action finished)
    {
#if ETO_WPF
        const int Moving = 0x0216;
        const int EnterSizeMove = 0x0231;
        const int ExitSizeMove = 0x0232;
        window.Shown += (_, _) =>
        {
            if (window.ControlObject is not System.Windows.Window native ||
                System.Windows.PresentationSource.FromVisual(native) is not System.Windows.Interop.HwndSource source)
                return;

            bool moved = false;
            Point originalLocation = default;
            System.Windows.Interop.HwndSourceHook hook =
                (IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled) =>
                {
                    if (message == EnterSizeMove)
                    {
                        originalLocation = window.Location;
                        moved = false;
                    }
                    else if (message == Moving)
                        moved = true;
                    else if (message == ExitSizeMove && moved)
                    {
                        moved = false;
                        if (window.Location != originalLocation)
                            Application.Instance.AsyncInvoke(finished);
                    }
                    return IntPtr.Zero;
                };
            source.AddHook(hook);
            native.Closing += (_, _) => source.RemoveHook(hook);
        };
#else
        var release = new UITimer { Interval = 0.05 };
        window.LocationChanged += (_, _) =>
        {
            if (Mouse.Buttons.HasFlag(MouseButtons.Primary))
                release.Start();
        };
        release.Elapsed += (_, _) =>
        {
            if (Mouse.Buttons.HasFlag(MouseButtons.Primary)) return;
            release.Stop();
            finished();
        };
        window.Closed += (_, _) =>
        {
            release.Stop();
            release.Dispose();
        };
#endif
    }

    private static Bitmap CreateDockPreview(DockItem item)
    {
        bool isBar = item.Home == DockPosition.Top;
        var size = isBar ? new Size(260, 38) : new Size(210, 132);
        var image = new Bitmap(size, PixelFormat.Format32bppRgba);
        using var graphics = new Graphics(image);
        graphics.Clear(Color.FromArgb(250, 248, 253, 235));
        graphics.FillRectangle(Lavender, 1, 1, size.Width - 2, isBar ? size.Height - 2 : 30);
        graphics.DrawRectangle(Purple, 0.5f, 0.5f, size.Width - 1, size.Height - 1);
        graphics.DrawText(SystemFonts.Bold(), Purple, 24, isBar ? 10 : 7, item.Title);
        return image;
    }

    private static bool ClearChangedSidebar(Panel host, Splitter stack, Control? explorer, Control? properties)
    {
        if (explorer != null && properties != null)
        {
            if (host.Content == stack && stack.Panel1 == explorer && stack.Panel2 == properties)
                return false;
        }
        else if (host.Content == (explorer ?? properties))
            return false;

        host.Content = null;
        stack.Panel1 = stack.Panel2 = null;
        return true;
    }

    private static void FillSidebar(Panel host, Splitter stack, Control? explorer, Control? properties)
    {
        if (explorer == null || properties == null)
        {
            host.Content = explorer ?? properties;
            return;
        }

        stack.Panel1 = explorer;
        stack.Panel2 = properties;
        host.Content = stack;
    }

    private static Splitter CreateSidebar() => new()
    {
        Orientation = Orientation.Vertical, Position = DefaultExplorerHeight,
        SplitterWidth = DockDividerWidth, BackgroundColor = DockDividerColor,
        Panel1MinimumSize = 130, Panel2MinimumSize = 110
    };
}
