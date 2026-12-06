#if !ETO_WPF
using System;
using System.Linq;
using System.Text.Json.Nodes;
using Eto.Drawing;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

internal sealed partial class GtkDeviceSettings
{
    private void AaaTab(JsonObject snapshot)
    {
        var config = snapshot["Cli"]?["AaaServer"];
        var profile = Select(["None", "TACACS+", "RADIUS", "Microsoft NPS"], (int?)config?["Profile"] ?? 0);
        var policy = Text(string.Join(", ", (config?["PolicyUsers"] as JsonArray ?? new JsonArray()).Select(item => (string?)item)));
        string[] profiles = ["None", "TacacsPlus", "Radius", "MicrosoftNps"];
        var address = Text();
        var secret = new PasswordBox();
        var username = Text();
        var password = new PasswordBox();
        var privilege = new NumericStepper { MinValue = 0, MaxValue = 15, Value = 1 };
        var records = new TextArea { ReadOnly = true, Height = 90 };
        void Refresh()
        {
            var aaa = Settings()["Cli"]?["AaaServer"];
            string Keys(string key) => string.Join(", ", (aaa?[key] as JsonObject ?? new JsonObject()).Select(item => item.Key));
            records.Text = "Clients: " + Keys("Clients") + Environment.NewLine + "Users: " + Keys("Users");
        }
        void Client(bool remove)
        {
            Apply("aaa-client", ("address", address.Text), ("secret", secret.Text), ("remove", remove));
            secret.Text = "";
            Refresh();
        }
        void User(bool remove)
        {
            Apply("aaa-user", ("username", username.Text), ("password", password.Text), ("privilege", (int)privilege.Value), ("remove", remove));
            password.Text = "";
            Refresh();
        }
        Refresh();
        AddTab("AAA", ("Profile", profile), ("NPS allowed users", policy), ("", Button("Apply profile", () =>
            Apply("aaa", ("profile", profiles[profile.SelectedIndex]), ("policy", policy.Text)))),
            ("Client address", address), ("Shared secret", secret), ("", Buttons(Button("Save client", () => Client(false)),
                Button("Remove client", () => Client(true)))), ("Username", username), ("Password", password), ("Privilege", privilege),
            ("", Buttons(Button("Save user", () => User(false)), Button("Remove user", () => User(true)))), ("Configured", records));
    }

    private void VoiceTab(JsonObject snapshot, bool manager)
    {
        var output = new Label { Wrap = WrapMode.Word };
        void Update() => output.Text = Action("voice", [("command", "status")], false);
        void Command(string command)
        {
            Apply("voice", ("command", command));
            Update();
        }
        Update();
        if (manager)
        {
            var phone = Text();
            var extension = Text();
            AddTab("Extensions", ("Service", Buttons(Button("Enable", () => Command("service on")),
                Button("Disable", () => Command("service off")))), ("Phone name", phone), ("Extension", extension),
                ("", Button("Assign", () => Command("assign " + phone.Text + " " + extension.Text))), ("Directory", output));
            return;
        }

        var network = snapshot["Cli"]?["Voice"];
        var address = Text(Value(network, "ManagerAddress"));
        var poe = Check("Use PoE", (bool?)network?["UsePoe"] == true);
        var number = Text();
        AddTab("Phone", ("Call manager address", address), ("", poe), ("", Button("Apply", () =>
        {
            if (address.Text.Length > 0) Command("manager " + address.Text);
            Command("poe " + (poe.Checked == true ? "on" : "off"));
        })), ("Extension to dial", number), ("", Buttons(Button("Dial", () => Command("dial " + number.Text)),
            Button("Answer", () => Command("answer")), Button("Hang up", () => Command("hangup")), Button("Refresh", Update))),
            ("Status", output));
    }

    private static StackLayout Buttons(params Button[] buttons)
    {
        var row = new StackLayout { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (var button in buttons) row.Items.Add(button);
        return row;
    }
}
#endif

