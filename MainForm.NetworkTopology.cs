using System;



using System.Text.Json.Nodes;

using Eto.Forms;

namespace ExamCreator_Eto.Forms;

public sealed partial class MainForm
{
#if !ETO_WPF
    private readonly System.Collections.Generic.Dictionary<JsonObject, NetworkTopologyDesigner> topologyDesigners =
        new(System.Collections.Generic.ReferenceEqualityComparer.Instance);
#endif
    private void OpenNetworkTopologyDesigner(JsonObject question)
    {
        if (exam is not { } current) return;
        try
        {
            void SaveTopology(JsonObject topology)
            {
                if (JsonNode.DeepEquals(question["NetworkTopology"], topology)) return;
                if (openNetworkLabs.TryGetValue(question, out var lab)) lab.Close();
                current.SetQuestionProperty(question, "NetworkTopology", topology);
                if (!ReferenceEquals(exam, current)) return;
                InvalidateQuestionPreview();
                RefreshExamTitle();
                status.Text = "Network topology updated. Save the exam to keep it.";
            }

#if ETO_WPF
            ShowWindowsTopologyDesigner(question, SaveTopology);
#else
            if (topologyDesigners.TryGetValue(question, out var existing))
            {
                if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
                existing.BringToFront();
                return;
            }
            var authoring = GetNetworkAuthoring();
            if (authoring == null) return;
            var editor = new NetworkTopologyDesigner(authoring, question["NetworkTopology"] as JsonObject)
            {
                AnalyzerExportId = current.NetworkAnalyzerExportId(question),
                Title = ExamDocument.Value(question, "Name", "Network Lab") + " — Network Topology Designer"
            };
            // A transient GTK window can lose minimize and maximize under GNOME.
            // Keep the designer a toplevel and close it with the exam window.
            GtkWindowControls.UseIndependentTitleBar(editor, "designer");
            topologyDesigners.Add(question, editor);
            editor.TopologySaved += SaveTopology;
            void CloseDesigner(object? sender, EventArgs args) => editor.Close();
            Closed += CloseDesigner;
            editor.Closed += (_, _) =>
            {
                Closed -= CloseDesigner;
                topologyDesigners.Remove(question);
            };
            editor.Show();
#endif
        }
        catch (Exception error)
        {
            MessageBox.Show(this, error.GetBaseException().Message, "Could not open the topology designer");
        }
    }
}

