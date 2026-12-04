using System;
using Eto.Drawing;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

public sealed partial class MainForm
{
    private const int DefaultExplorerHeight = 400;
    private const int DefaultSidebarWidth = 270;
    private bool closingWorkspace;

    private void ConfigureDocking(Panel header, Splitter sidebar, Splitter workspace,
        Command create, Command open, Command exit, Command about)
    {
        var menuLayout = new Command { MenuText = "Undock Menu Bar" };
        var toolbarLayout = new Command { MenuText = "Undock Toolbar" };
        var explorerLayout = new Command { MenuText = "Undock Exam Explorer" };
        var propertiesLayout = new Command { MenuText = "Undock Properties" };
        var reset = new Command
        {
            MenuText = "Set Default Layout",
            Shortcut = Application.Instance.CommonModifier | Keys.Shift | Keys.L
        };

        MenuBar BuildMenu() => new()
        {
            Items =
            {
                new SubMenuItem { Text = "&File", Items = { create, open, saveCopy, closeExam, exit } },
                new SubMenuItem
                {
                    Text = "&View",
                    Items = { preview, menuLayout, toolbarLayout, explorerLayout, propertiesLayout, reset }
                },
                new SubMenuItem { Text = "E&xam", Items = { addCase, deleteCase } },
                new SubMenuItem { Text = "&Question", Items = { addChoice } },
                new SubMenuItem { Text = "&Help", Items = { about } }
            }
        };

        Menu = BuildMenu();
        Form? floatingMenu = null;
        menuLayout.Executed += (_, _) =>
        {
            if (floatingMenu is { } current)
            {
                current.Close();
                return;
            }

            var window = CreateFloatingWindow("Menu Bar", new Size(455, 40));
            window.Menu = BuildMenu();
            window.Closed += (_, _) =>
            {
                floatingMenu = null;
                if (closingWorkspace) return;
                Menu = BuildMenu();
                menuLayout.MenuText = "Undock Menu Bar";
            };
            floatingMenu = window;
            Menu = null;
            menuLayout.MenuText = "Redock Menu Bar";
            window.Show();
        };

        var toolbar = header.Content;
        var explorerPanel = sidebar.Panel1;
        var propertiesPanel = sidebar.Panel2;
        int sidebarWidth = DefaultSidebarWidth;
        int explorerHeight = DefaultExplorerHeight;
        bool bothPanelsDocked = true;

        void UpdateSidebar()
        {
            bool hasPanels = sidebar.Panel1 != null || sidebar.Panel2 != null;
            if (hasPanels != (workspace.Panel1 != null))
                workspace.Panel1 = hasPanels ? sidebar : null;
            if (hasPanels) workspace.Position = sidebarWidth;
            bothPanelsDocked = sidebar.Panel1 != null && sidebar.Panel2 != null;
            if (bothPanelsDocked) sidebar.Position = explorerHeight;
        }

        var redockToolbar = RegisterDocking(toolbarLayout, "Toolbar", toolbar, new Size(320, 55),
            docked => header.Content = docked ? toolbar : null);
        var redockExplorer = RegisterDocking(explorerLayout, "Exam Explorer", explorerPanel, new Size(300, 420),
            docked =>
            {
                if (bothPanelsDocked) explorerHeight = sidebar.Position;
                if (workspace.Panel1 != null) sidebarWidth = workspace.Position;
                sidebar.Panel1 = docked ? explorerPanel : null;
                UpdateSidebar();
            });
        var redockProperties = RegisterDocking(propertiesLayout, "Properties", propertiesPanel, new Size(300, 360),
            docked =>
            {
                if (bothPanelsDocked) explorerHeight = sidebar.Position;
                if (workspace.Panel1 != null) sidebarWidth = workspace.Position;
                sidebar.Panel2 = docked ? propertiesPanel : null;
                UpdateSidebar();
            });

        reset.Executed += (_, _) =>
        {
            floatingMenu?.Close();
            redockToolbar();
            redockExplorer();
            redockProperties();
            sidebarWidth = workspace.Position = DefaultSidebarWidth;
            explorerHeight = sidebar.Position = DefaultExplorerHeight;
        };

        KeyDown += (_, args) =>
        {
            if (floatingMenu == null || args.KeyData != reset.Shortcut) return;
            reset.Execute();
            args.Handled = true;
        };

        Closed += (_, _) =>
        {
            closingWorkspace = true;
            floatingMenu?.Close();
            redockToolbar();
            redockExplorer();
            redockProperties();
        };
    }

    private Action RegisterDocking(Command command, string title, Control content, Size size, Action<bool> setDocked)
    {
        Form? floating = null;
        command.Executed += (_, _) =>
        {
            if (floating is { } current)
            {
                current.Close();
                return;
            }

            var window = CreateFloatingWindow(title, size);
            setDocked(false);
            window.Content = content;
            window.Closing += (_, _) => window.Content = null;
            window.Closed += (_, _) =>
            {
                floating = null;
                if (closingWorkspace) return;
                setDocked(true);
                command.MenuText = $"Undock {title}";
            };
            floating = window;
            command.MenuText = $"Redock {title}";
            window.Show();
        };
        return () => floating?.Close();
    }

    private Form CreateFloatingWindow(string title, Size size) => new()
    {
        Title = $"{title} — CertExam Studio",
        Owner = this,
        ClientSize = size,
        BackgroundColor = Surface
    };
}
