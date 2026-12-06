using System;



using System.Text.Json.Nodes;

using Eto.Forms;

namespace ExamCreator_Eto.Forms;

public sealed partial class MainForm
{
    private void OpenNetworkTopologyDesigner(JsonObject question)
    {
        if (exam is not { } current) return;
        try
        {
            void SaveTopology(JsonObject topology)
            {
                if (JsonNode.DeepEquals(question["NetworkTopology"], topology)) return;
#if ETO_WPF
                if (openNetworkLabs.TryGetValue(question, out var lab)) lab.Close();
#endif
                current.SetQuestionProperty(question, "NetworkTopology", topology);
                InvalidateQuestionPreview();
                RefreshExamTitle();
                status.Text = "Network topology updated. Save the exam to keep it.";
            }

#if ETO_WPF
            ShowWindowsTopologyDesigner(question, SaveTopology);
#else
            var authoring = GetNetworkAuthoring();
            if (authoring == null) return;
            using var editor = new NetworkTopologyDesigner(authoring, question["NetworkTopology"] as JsonObject);
            editor.ShowModal(this);
            if (editor.Result is { } topology) SaveTopology(topology);
#endif
        }
        catch (Exception error)
        {
            MessageBox.Show(this, error.GetBaseException().Message, "Could not open the topology designer");
        }
    }
}

