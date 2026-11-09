using System.IO;
using System.Text.Json;
using System.Windows;
using Buddy.Core.Memory;
using Microsoft.Win32;

namespace Buddy.App.Windows;

/// <summary>View, edit, delete and export saved memories. Every change goes through <see cref="MemoryService"/>.</summary>
public partial class MemoryWindow : Window
{
    private sealed record ProfileRow(string Key, string Label, string Value, string Source, string Updated);
    private sealed record FactRow(long Id, string About, string Topic, string Value, string Status, string Source, string Updated);
    private sealed record KeyOption(string Key, string Label);

    private readonly AppHost _host;
    private MemoryService Memory => _host.Memory!;

    internal MemoryWindow(AppHost host)
    {
        _host = host;
        InitializeComponent();
        ThemeManager.Attach(this);
        ProfileTab.Checked += (_, _) => { ProfilePanel.Visibility = Visibility.Visible; FactsPanel.Visibility = Visibility.Collapsed; };
        FactsTab.Checked += (_, _) => { ProfilePanel.Visibility = Visibility.Collapsed; FactsPanel.Visibility = Visibility.Visible; };
        ProfileKeyBox.ItemsSource = ProfileKeys.All.Select(k => new KeyOption(k, ProfileKeys.Label(k))).ToList();
        ProfileKeyBox.SelectedIndex = 0;
        RefreshButton.Click += (_, _) => Refresh();
        ShowSupersededBox.Click += (_, _) => Refresh();
        ProfileSetButton.Click += (_, _) => SetProfile();
        ProfileDeleteButton.Click += (_, _) => DeleteProfile();
        ProfileList.SelectionChanged += (_, _) =>
        {
            if (ProfileList.SelectedItem is ProfileRow r) { ProfileKeyBox.SelectedValue = r.Key; ProfileValueBox.Text = r.Value; }
        };
        FactList.SelectionChanged += (_, _) =>
        {
            if (FactList.SelectedItem is FactRow r) { FactKeyBox.Text = r.Topic.Replace(' ', '_'); FactValueBox.Text = r.Value; }
        };
        FactAddButton.Click += (_, _) => AddFact();
        FactUpdateButton.Click += (_, _) => UpdateFact();
        FactDeleteButton.Click += (_, _) => DeleteFacts();
        ExportButton.Click += (_, _) => Export();
        ClearAllButton.Click += (_, _) => ClearAll();
        Memory.Changed += OnMemoryChanged;
        Closed += (_, _) => Memory.Changed -= OnMemoryChanged;
        Refresh();
    }

    private void OnMemoryChanged(MemoryChange change) => Dispatcher.BeginInvoke(Refresh);

    private void Refresh()
    {
        var store = Memory.Store;
        ProfileList.ItemsSource = store.GetProfile().Values
            .OrderBy(p => p.Key)
            .Select(p => new ProfileRow(p.Key, ProfileKeys.Label(p.Key), p.Value, Friendly(p.Source), p.UpdatedAt.ToLocalTime().ToString("g")))
            .ToList();
        FactList.ItemsSource = store.ListFacts(ShowSupersededBox.IsChecked == true, 1000)
            .Select(f => new FactRow(f.Id, Subjects.IsUser(f.Subject) ? "you" : f.Subject.Replace("person:", "").Replace('_', ' '),
                f.Key.Replace('_', ' '), f.Value, f.Status == "superseded" ? "replaced" : "current", Friendly(f.Source), f.UpdatedAt.ToLocalTime().ToString("g")))
            .ToList();
        InfoText.Text = "Stored only on this PC (not encrypted; protected by your Windows account). " +
                        "Deleting something here also removes it from recent conversation context, so it doesn't come back.";
        InfoText.ToolTip = store.DatabasePath;
    }

    private static string Friendly(string source) => source switch
    {
        MemorySources.UserStatement => "you said",
        MemorySources.UserExplicit => "you asked",
        MemorySources.UserCorrection => "you corrected",
        MemorySources.SettingsUi => "you edited",
        MemorySources.LocalRule => "you said",
        _ => source,
    };

    private void SetProfile()
    {
        if (ProfileKeyBox.SelectedValue is not string key || string.IsNullOrWhiteSpace(ProfileValueBox.Text)) return;
        Show(Memory.SaveFromUi(Subjects.User, key, ProfileValueBox.Text.Trim()));
    }

    private void DeleteProfile()
    {
        if (ProfileList.SelectedItem is not ProfileRow row) return;
        Show(Memory.DeleteProfileFromUi(row.Key));
    }

    private void AddFact()
    {
        if (string.IsNullOrWhiteSpace(FactKeyBox.Text) || string.IsNullOrWhiteSpace(FactValueBox.Text)) return;
        Show(Memory.SaveFromUi(Subjects.User, FactKeyBox.Text.Trim(), FactValueBox.Text.Trim()));
    }

    private void UpdateFact()
    {
        if (FactList.SelectedItem is not FactRow row || string.IsNullOrWhiteSpace(FactValueBox.Text)) return;
        Show(Memory.UpdateFactFromUi(row.Id, FactValueBox.Text));
    }

    private void DeleteFacts()
    {
        var rows = FactList.SelectedItems.OfType<FactRow>().ToList();
        if (rows.Count == 0) return;
        foreach (var r in rows) Memory.DeleteFactFromUi(r.Id);
        ResultText.Text = $"Deleted {rows.Count}.";
    }

    private void Export()
    {
        var dialog = new SaveFileDialog { FileName = $"buddy-memories-{DateTime.Now:yyyyMMdd}.json", Filter = "JSON|*.json" };
        if (dialog.ShowDialog(this) != true) return;
        var store = Memory.Store;
        var export = new
        {
            exportedAt = DateTimeOffset.Now,
            schemaVersion = store.GetSchemaVersion(),
            profile = store.GetProfile().Values.Select(p => new { p.Key, p.Value, p.Source, p.UpdatedAt }),
            facts = store.ListFacts(includeSuperseded: true, limit: 10000)
                .Select(f => new { f.Subject, topic = f.Key, f.Value, f.Status, f.Source, f.Confidence, f.CreatedAt, f.UpdatedAt, f.ExpiresAt }),
        };
        File.WriteAllText(dialog.FileName, JsonSerializer.Serialize(export, new JsonSerializerOptions { WriteIndented = true }));
        ResultText.Text = "Exported.";
    }

    private void ClearAll()
    {
        if (MessageBox.Show(this, "Delete everything Buddy remembers about you (profile, facts, recent context and history)?\nThis cannot be undone.",
                "Clear all memories", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        Memory.ClearAll();
        ResultText.Text = "All memories cleared.";
    }

    private void Show(MemoryResult result)
    {
        ResultText.Text = result.Ok ? "Saved." : result.Message;
        Refresh();
    }
}
