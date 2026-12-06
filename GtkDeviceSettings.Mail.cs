#if !ETO_WPF
using System;
using System.Collections;
using System.Linq;
using System.Text.Json.Nodes;
using Eto.Drawing;
using Eto.Forms;

namespace ExamCreator_Eto.Forms;

internal sealed partial class GtkDeviceSettings
{
    private void MailServerTab(JsonObject snapshot, string name = "Services")
    {
        var config = snapshot["Cli"]?["MailServer"];
        var domain = Text(Value(config, "Domain"));
        var outgoing = Text(Value(config, "AutoconfigOutgoing"));
        var incoming = Text(Value(config, "AutoconfigIncoming"));
        var smtp = Check("SMTP submission (TCP 587)", (bool?)config?["SubmissionEnabled"] == true);
        var imap = Check("IMAP (TCP 143)", (bool?)config?["ImapEnabled"] == true);
        var auth = Check("Require SMTP authentication", (bool?)config?["RequireSubmissionAuthentication"] != false);
        var relay = Check("Enable inter-domain SMTP relay (TCP 25)", (bool?)config?["RelayEnabled"] == true);
        var username = Text();
        var password = new PasswordBox();
        var accounts = new ListBox { Height = 105 };
        var queue = new ListBox { Height = 105 };
        JsonObject? MailSettings() => Settings()["Cli"]?["MailServer"] as JsonObject;
        void RefreshAccounts()
        {
            var entries = (MailSettings()?["Accounts"] as JsonObject ?? new JsonObject()).Select(item => item.Key).Order().ToArray();
            accounts.DataStore = entries;
        }
        string[] queuedMessageIds = [];
        void RefreshQueue()
        {
            var entries = MailSettings()?["RelayQueue"] as JsonArray ?? new JsonArray();
            queuedMessageIds = entries.Select(entry => Value(entry?["Message"], "Id")).ToArray();
            queue.DataStore = entries.Select(entry =>
                $"{Value(entry?["Message"], "To")}  ·  {Value(entry?["Message"], "Subject")}  ·  {Value(entry, "LastError")}").ToArray();
        }
        accounts.SelectedIndexChanged += (_, _) =>
        {
            if (accounts.SelectedValue is string account) username.Text = account;
        };
        RefreshAccounts();
        RefreshQueue();
        void AccountAction(string method, params object?[] args) => RunHostAction(() =>
        {
            var (_, _, device) = HostContext();
            string? error = (string?)HostStatic(device, "TopologyMailServer", method, [device, .. args]);
            status.Text = error ?? "Local accounts updated.";
            password.Text = "";
            if (error != null) return;
            changed();
            RefreshAccounts();
        });
        var accountActions = new StackLayout { Orientation = Orientation.Horizontal, Spacing = 6 };
        accountActions.Items.Add(Button("Add Account", () =>
        {
            Apply("mail-account", ("username", username.Text), ("password", password.Text));
            password.Text = "";
            RefreshAccounts();
        }));
        if (getLab != null)
        {
            accountActions.Items.Add(Button("Edit Account", () =>
            {
                if (accounts.SelectedValue is string account) AccountAction("EditAccount", account, username.Text, password.Text);
            }));
            accountActions.Items.Add(Button("Delete Account", () =>
            {
                if (accounts.SelectedValue is string account &&
                    MessageBox.Show(this, $"Delete the simulated mailbox for {account}?", "Delete Account", MessageBoxButtons.YesNo) == DialogResult.Yes)
                    AccountAction("DeleteAccount", account);
            }));
        }
        var queueActions = new StackLayout { Orientation = Orientation.Horizontal, Spacing = 6 };
        queueActions.Items.Add(Button("Refresh queue", RefreshQueue));
        if (getLab != null)
        {
            void QueueAction(string method, Func<object, object, object?[]> arguments) => RunHostAction(() =>
            {
                var (_, topology, device) = HostContext();
                HostStatic(device, "TopologyMailServer", method, arguments(topology, device));
                changed();
                RefreshQueue();
            });
            queueActions.Items.Add(Button("Retry queued", () => QueueAction("RetryQueued", (topology, device) => [topology, device])));
            queueActions.Items.Add(Button("Clear failed", () => QueueAction("ClearFailed", (_, device) => [device])));
            queueActions.Items.Add(Button("Discard selected", () =>
            {
                int index = queue.SelectedIndex;
                if ((uint)index >= queuedMessageIds.Length || !Guid.TryParse(queuedMessageIds[index], out Guid id)) return;
                QueueAction("DiscardRelay", (_, device) => [device, id]);
            }));
        }
        AddTab(name, ("Mail domain", domain), ("", smtp), ("", imap), ("", auth), ("", relay),
            ("Automatic SMTP server", outgoing), ("Automatic IMAP server", incoming),
            ("", Button("Apply Service", () => Apply("mail-server", ("domain", domain.Text), ("smtp", smtp.Checked == true),
                ("imap", imap.Checked == true), ("authentication", auth.Checked == true), ("relay", relay.Checked == true),
                ("outgoing", outgoing.Text), ("incoming", incoming.Text)))),
            ("Local accounts", accounts), ("Username", username), ("Password", password), ("", accountActions),
            ("SMTP relay queue", queue), ("", queueActions));
    }

    private Control MailClientPage(JsonObject snapshot)
    {
        var profile = snapshot["Cli"]?["MailClient"];
        var email = Text();
        var outgoing = Text(Value(profile, "OutgoingServer"));
        var incoming = Text(Value(profile, "IncomingServer"));
        var username = Text(Value(profile, "Username"));
        var password = new PasswordBox();
        var address = Text();
        var subject = Text();
        var body = new TextArea { Height = 110 };
        var panes = new TabControl();
        var inbox = new ListBox { Height = 120 };
        var sent = new ListBox { Height = 120 };
        var receivedMessage = new TextArea { ReadOnly = true, Height = 145 };
        var sentMessage = new TextArea { ReadOnly = true, Height = 145 };
        object[] inboxRows = [], sentRows = [];

        static object[] MailRows(object? profile, string property) =>
            MemberOrEmpty(profile, property)?.Cast<object>().ToArray() ?? [];
        static IEnumerable? MemberOrEmpty(object? target, string property) =>
            target == null ? null : Member(target, property) as IEnumerable;
        static string Field(object row, string key) => Member(row, key)?.ToString() ?? "";
        void Refresh()
        {
            if (getLab == null) return;
            var (_, _, device) = HostContext();
            var current = Member(Member(device, "Cli")!, "MailClient");
            string? receivedId = (uint)inbox.SelectedIndex < inboxRows.Length ? Field(inboxRows[inbox.SelectedIndex], "Id") : null;
            string? sentId = (uint)sent.SelectedIndex < sentRows.Length ? Field(sentRows[sent.SelectedIndex], "Id") : null;
            inboxRows = MailRows(current, "Downloaded");
            sentRows = MailRows(current, "Sent");
            inbox.DataStore = inboxRows.Select(row => Field(row, "Subject") + " · " + Field(row, "From")).ToArray();
            sent.DataStore = sentRows.Select(row => Field(row, "Subject") + " · " + Field(row, "To")).ToArray();
            if (inboxRows.Length > 0) inbox.SelectedIndex = Math.Max(0, Array.FindIndex(inboxRows, row => Field(row, "Id") == receivedId));
            else receivedMessage.Text = "";
            if (sentRows.Length > 0) sent.SelectedIndex = Math.Max(0, Array.FindIndex(sentRows, row => Field(row, "Id") == sentId));
            else sentMessage.Text = "";
        }
        static string Preview(object row) =>
            $"From: {Field(row, "From")}\nTo: {Field(row, "To")}\nSubject: {Field(row, "Subject")}\n\n{Field(row, "Body")}";
        inbox.SelectedIndexChanged += (_, _) =>
        {
            int index = inbox.SelectedIndex;
            if ((uint)index < inboxRows.Length) receivedMessage.Text = Preview(inboxRows[index]);
        };
        sent.SelectedIndexChanged += (_, _) =>
        {
            int index = sent.SelectedIndex;
            if ((uint)index < sentRows.Length) sentMessage.Text = Preview(sentRows[index]);
        };

        var accountActions = new StackLayout { Orientation = Orientation.Horizontal, Spacing = 6 };
        accountActions.Items.Add(Button("Apply Account", () =>
        {
            Apply("mail-client", ("outgoing", outgoing.Text), ("incoming", incoming.Text), ("username", username.Text));
            RunHostAction(Refresh);
        }));
        if (getLab != null)
            accountActions.Items.Add(Button("Auto Setup and Send Test", () => RunHostAction(() =>
            {
                if (password.Text.Length == 0) { status.Text = "Enter the email password for automatic setup."; return; }
                var (_, topology, device) = HostContext();
                var args = new object?[] { topology, device, email.Text, password.Text, null };
                string? error = (string?)HostStatic(device, "TopologyMailServer", "DiscoverClient", args);
                if (error != null || args[4] is not { } found) { status.Text = error ?? "No mail configuration was found."; return; }
                outgoing.Text = Field(found, "Outgoing");
                incoming.Text = Field(found, "Incoming");
                username.Text = Field(found, "Username");
                Apply("mail-client", ("outgoing", outgoing.Text), ("incoming", incoming.Text), ("username", username.Text));
                error = (string?)HostStatic(device, "TopologyMailServer", "TestClient",
                    topology, device, password.Text, Field(found, "Email"), null);
                status.Text = error ?? "Test email received.";
                changed();
                Refresh();
                if (error == null) panes.SelectedIndex = 2;
            })));

        panes.Pages.Add(new TabPage { Text = "Account", Content = SettingsPage(
            ("Email address", email), ("Outgoing server (SMTP)", outgoing), ("Incoming server (IMAP)", incoming),
            ("Local username", username), ("Email password", password), ("", accountActions)) });
        panes.Pages.Add(new TabPage { Text = "Compose", Content = SettingsPage(
            ("To", address), ("Subject", subject), ("Message", body), ("", Button("Send", () =>
            {
                Apply("mail-send", ("recipient", address.Text), ("subject", subject.Text), ("body", body.Text), ("password", password.Text));
                RunHostAction(Refresh);
            }))) });
        var inboxActions = new StackLayout { Orientation = Orientation.Horizontal, Spacing = 6 };
        inboxActions.Items.Add(Button("Check Inbox", () =>
        {
            string result = Action("mail-receive", [("password", password.Text)]);
            status.Text = result;
            RunHostAction(Refresh);
            if (inboxRows.Length == 0) receivedMessage.Text = result;
        }));
        if (getLab != null)
        {
            void UpdateMessage(bool? read) => RunHostAction(() =>
            {
                int selected = inbox.SelectedIndex;
                if ((uint)selected >= inboxRows.Length || Member(inboxRows[selected], "Id") is not Guid messageId) return;
                var (_, topology, device) = HostContext();
                string? error = (string?)HostStatic(device, "TopologyMailServer", "UpdateInboxMessage", topology,
                    device, password.Text, messageId, read);
                status.Text = error ?? "Inbox updated.";
                if (error == null) changed();
                Refresh();
            });
            inboxActions.Items.Add(Button("Mark Read", () => UpdateMessage(true)));
            inboxActions.Items.Add(Button("Mark Unread", () => UpdateMessage(false)));
            inboxActions.Items.Add(Button("Delete", () =>
            {
                if (inbox.SelectedIndex >= 0 && MessageBox.Show(this, "Delete the selected message from the simulated mailbox?",
                    "Delete Message", MessageBoxButtons.YesNo) == DialogResult.Yes) UpdateMessage(null);
            }));
            inboxActions.Items.Add(Button("Reply", () =>
            {
                int index = inbox.SelectedIndex;
                if ((uint)index >= inboxRows.Length) return;
                var row = inboxRows[index];
                address.Text = Field(row, "From");
                string title = Field(row, "Subject");
                subject.Text = title.StartsWith("Re:", StringComparison.OrdinalIgnoreCase) ? title : "Re: " + title;
                body.Text = "";
                panes.SelectedIndex = 1;
            }));
        }
        panes.Pages.Add(new TabPage { Text = "Inbox", Content = SettingsPage(("", inboxActions), ("Messages", inbox), ("", receivedMessage)) });
        panes.Pages.Add(new TabPage { Text = "Sent", Content = SettingsPage(("Messages", sent), ("", sentMessage)) });
        RunHostAction(Refresh);
        return panes;
    }
}
#endif
