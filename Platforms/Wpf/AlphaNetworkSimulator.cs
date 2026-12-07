using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.Loader;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows.Interop;
using Eto.Forms;
using Wpf = System.Windows;

namespace ExamCreator_Eto.Forms;

public sealed partial class MainForm
{
    private const string SimulatorAssemblyName = "CertExamStudio V2.0.dll";
    private AlphaNetworkSimulator? networkSimulator;
    private readonly Dictionary<JsonObject, Wpf.Window> openNetworkLabs = new(ReferenceEqualityComparer.Instance);

    private Control CreateNetworkCandidate(JsonObject question)
    {
        var content = new StackLayout { Padding = 16, Spacing = 10, HorizontalContentAlignment = Eto.Forms.HorizontalAlignment.Stretch };
        content.Items.Add(Heading(ExamDocument.Value(question, "Name", "Network topology")));
        content.Items.Add(new Label { Text = ExamDocument.Value(question, "Stem"), Wrap = WrapMode.Word });
        var launch = new Button { Text = "Open Network Lab..." };
        launch.Click += (_, _) =>
        {
            try
            {
                if (openNetworkLabs.TryGetValue(question, out var existing))
                {
                    if (existing.WindowState == Wpf.WindowState.Minimized) existing.WindowState = Wpf.WindowState.Normal;
                    existing.Activate();
                    return;
                }

                var simulator = GetWindowsNetworkSimulator();

                if (question["NetworkTopology"] is not JsonObject topology)
                    throw new InvalidDataException("This question has no saved topology.");
                string label = ExamDocument.Value(question, "Name", "Network PBQ");
                string scope = (exam?.Path ?? exam?.Name ?? "Exam") + "|" + label;
                var lab = simulator.CreatePreview(topology.ToJsonString(), label, scope);
                new WindowInteropHelper(lab).Owner = NativeHandle;
                lab.WindowStartupLocation = Wpf.WindowStartupLocation.CenterOwner;
                openNetworkLabs.Add(question, lab);
                lab.Closed += (_, _) => openNetworkLabs.Remove(question);
                try { lab.Show(); }
                catch { openNetworkLabs.Remove(question); lab.Close(); throw; }
            }
            catch (Exception error)
            {
                System.Diagnostics.Trace.TraceError(error.ToString());
                MessageBox.Show(this, error.Message, "Could not open network lab");
            }
        };
        content.Items.Add(new StackLayout { Orientation = Orientation.Horizontal, Items = { launch } });
        return new Scrollable { Content = content };
    }

    private void ShowWindowsTopologyDesigner(JsonObject question, Action<JsonObject> save)
    {
        var simulator = GetWindowsNetworkSimulator();
        var exportId = exam?.NetworkAnalyzerExportId(question) ?? default;
        var editor = simulator.CreateDesigner(question["NetworkTopology"]?.ToJsonString(),
            ExamDocument.Value(question, "Name", "Network Topology"), json => save(JsonNode.Parse(json)!.AsObject()),
            exportId);
        new WindowInteropHelper(editor).Owner = NativeHandle;
        editor.WindowStartupLocation = Wpf.WindowStartupLocation.CenterOwner;
        editor.ShowDialog();
    }

    private AlphaNetworkSimulator GetWindowsNetworkSimulator()
    {
        if (networkSimulator != null) return networkSimulator;
        string bundled = Path.Combine(AppContext.BaseDirectory, "NetworkSimulator", SimulatorAssemblyName);
        if (!File.Exists(bundled))
            throw new FileNotFoundException("The bundled Windows Network Simulator is missing. Rebuild or reinstall Gamma.", bundled);
        return networkSimulator = new AlphaNetworkSimulator(bundled);
    }
}

internal sealed class AlphaNetworkSimulator
{
    private readonly MethodInfo createPreview;

    internal AlphaNetworkSimulator(string path)
    {
        path = Path.GetFullPath(path);
        if (!File.Exists(Path.ChangeExtension(path, ".deps.json")))
            throw new InvalidDataException("The bundled Network Simulator dependencies are missing. Rebuild or reinstall Gamma.");
        var context = new SimulatorLoadContext(path);
        var assembly = context.LoadFromAssemblyPath(path);
        createPreview = assembly.GetType("CertExamStudio_V2._0.GammaNetworkLabBridge")?.GetMethod("CreatePreview")
            ?? throw new InvalidDataException("The bundled Network Simulator is missing its Gamma preview bridge. Rebuild or reinstall Gamma.");
    }

    internal Wpf.Window CreateDesigner(string? topology, string label, Action<string> save,
        (string Exam, string PracticeSet, string Question) exportId)
    {
        var create = createPreview.DeclaringType!.GetMethod("CreateDesigner")
            ?? throw new InvalidDataException("The bundled Network Simulator is missing its Windows designer bridge. Rebuild or reinstall Gamma.");
        try
        {
            var editor = (Wpf.Window)create.Invoke(null, new object?[] { topology, label, save })!;
            var type = editor.GetType();
            // Alpha uses the trailing number of the top-level exam name for export filenames.
            string examNumber = Regex.Match(exportId.Exam ?? "", @"[0-9]+$").Value;
            type.GetProperty("ExportExamNumber")?.SetValue(editor, examNumber);
            type.GetProperty("ExportPracticeSetName")?.SetValue(editor, exportId.PracticeSet ?? "");
            type.GetProperty("ExportQuestionNumber")?.SetValue(editor, exportId.Question ?? "");
            return editor;
        }
        catch (TargetInvocationException error) when (error.InnerException != null)
        {
            ExceptionDispatchInfo.Throw(error.InnerException);
            throw;
        }
    }

    internal Wpf.Window CreatePreview(string topology, string label, string scope)
    {
        try { return (Wpf.Window)createPreview.Invoke(null, new object[] { topology, label, scope })!; }
        catch (TargetInvocationException error) when (error.InnerException != null)
        {
            ExceptionDispatchInfo.Throw(error.InnerException);
            throw;
        }
    }

    private sealed class SimulatorLoadContext(string assemblyPath) : AssemblyLoadContext("Alpha network simulator")
    {
        private readonly AssemblyDependencyResolver resolver = new(assemblyPath);
        protected override Assembly? Load(AssemblyName name) =>
            resolver.ResolveAssemblyToPath(name) is { } path ? LoadFromAssemblyPath(path) : null;
        protected override IntPtr LoadUnmanagedDll(string name) =>
            resolver.ResolveUnmanagedDllToPath(name) is { } path ? LoadUnmanagedDllFromPath(path) : IntPtr.Zero;
    }
}
