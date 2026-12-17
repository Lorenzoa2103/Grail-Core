using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Grail.Core.Agent;
using Grail.Core.Chat;
using Grail.Core.Mcp;
using Grail.Core.Skills;
using Grail.Core.Tools;
using Microsoft.Win32;

namespace Grail.App.Views;

public partial class SkillsAndMcpControl : UserControl
{
    private readonly ObservableCollection<SkillListItem> _skills = [];
    private readonly ObservableCollection<McpServerListItem> _mcpServers = [];

    private SkillService? _skillService;
    private McpClientService? _mcpService;
    private ChatService? _chatService;
    private string? _pendingImportFolder;
    private string? _selectedSkillSlug;
    private bool _suppressToggleEvents;

    public SkillsAndMcpControl()
    {
        InitializeComponent();
        SkillsListBox.ItemsSource = _skills;
        McpServersItemsControl.ItemsSource = _mcpServers;
    }

    public void Initialize(SkillService? skillService, McpClientService? mcpService, ChatService? chatService)
    {
        _skillService = skillService;
        _mcpService = mcpService;
        _chatService = chatService;
        RefreshAll();
    }

    public void RefreshAll()
    {
        RefreshSkillsList();
        RefreshMcpUi();
        RefreshSubagentsUi();
    }

    // --- SKILLS ---

    private void RefreshSkillsList()
    {
        _skills.Clear();
        if (_skillService is null)
        {
            SkillsFeedbackText.Text = "Servizio skill non inizializzato.";
            return;
        }

        IReadOnlyList<SkillEntry> entries = _skillService.ListSkills();
        foreach (SkillEntry entry in entries)
        {
            (Brush bg, Brush fg) = entry.IsEnabled
                ? (UiStatusPalette.GreenBg, UiStatusPalette.GreenText)
                : entry.HasSecret || !entry.IsValid
                    ? (UiStatusPalette.RedBg, UiStatusPalette.RedText)
                    : entry.NeedsReview
                        ? (UiStatusPalette.AmberBg, UiStatusPalette.AmberText)
                        : (UiStatusPalette.GrayBg, UiStatusPalette.GrayText);

            _skills.Add(new SkillListItem(
                entry.Slug,
                entry.Name,
                entry.IsBuiltIn ? "Di serie · locale" : "Locale",
                entry.StatusLabel,
                bg,
                fg));
        }

        if (!string.IsNullOrWhiteSpace(_selectedSkillSlug))
        {
            SkillListItem? match = _skills.FirstOrDefault(s => string.Equals(s.Slug, _selectedSkillSlug, StringComparison.OrdinalIgnoreCase));
            SkillsListBox.SelectedItem = match;
            if (match is not null)
            {
                LoadSelectedSkillPreview(match.Slug);
                return;
            }
        }

        if (_skills.Count > 0)
        {
            SkillsListBox.SelectedIndex = 0;
        }
        else
        {
            ClearSelectedSkillPreview();
        }
    }

    private void SkillsListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SkillsListBox.SelectedItem is SkillListItem item)
        {
            _selectedSkillSlug = item.Slug;
            LoadSelectedSkillPreview(item.Slug);
        }
        else
        {
            _selectedSkillSlug = null;
            ClearSelectedSkillPreview();
        }
    }

    private void LoadSelectedSkillPreview(string slug)
    {
        if (_skillService is null) return;

        SkillPreview preview = _skillService.GetSkillPreview(slug);
        SelectedSkillTitleText.Text = string.IsNullOrWhiteSpace(preview.Name) ? slug : $"{preview.Name} ({preview.Slug})";
        SelectedSkillMetaText.Text = preview.HasSecret || !preview.IsValid
            ? (preview.ErrorMessage ?? "Skill non valida.")
            : $"{preview.Description}" + (string.IsNullOrWhiteSpace(preview.WhenToUse) ? string.Empty : $"\nQuando usarla: {preview.WhenToUse}");
        SelectedSkillPreviewBox.Text = preview.RawContent;

        EnableSkillButton.IsEnabled = preview.IsValid && !preview.HasSecret && !preview.IsEnabled;
        DisableSkillButton.IsEnabled = preview.IsEnabled;
        OpenSelectedSkillFolderButton.IsEnabled = true;
    }

    private void ClearSelectedSkillPreview()
    {
        SelectedSkillTitleText.Text = "Seleziona una skill per leggere il contenuto";
        SelectedSkillMetaText.Text = string.Empty;
        SelectedSkillPreviewBox.Text = string.Empty;
        EnableSkillButton.IsEnabled = false;
        DisableSkillButton.IsEnabled = false;
        OpenSelectedSkillFolderButton.IsEnabled = false;
    }

    private void RefreshSkills_Click(object sender, RoutedEventArgs e)
    {
        SkillsFeedbackText.Text = string.Empty;
        RefreshSkillsList();
    }

    private void OpenSkillsFolder_Click(object sender, RoutedEventArgs e)
    {
        string? folder = _skillService?.ResolveSafeFolderForExplorer(null);
        OpenFolderInExplorer(folder);
    }

    private void OpenSelectedSkillFolder_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedSkillSlug)) return;
        string? folder = _skillService?.ResolveSafeFolderForExplorer(_selectedSkillSlug);
        OpenFolderInExplorer(folder);
    }

    private void EnableSkill_Click(object sender, RoutedEventArgs e)
    {
        if (_skillService is null || string.IsNullOrWhiteSpace(_selectedSkillSlug)) return;
        SkillOperationResult res = _skillService.SetSkillEnabled(_selectedSkillSlug, enabled: true, userReviewedContent: true);
        SkillsFeedbackText.Text = res.Message;
        RefreshSkillsList();
    }

    private void DisableSkill_Click(object sender, RoutedEventArgs e)
    {
        if (_skillService is null || string.IsNullOrWhiteSpace(_selectedSkillSlug)) return;
        SkillOperationResult res = _skillService.SetSkillEnabled(_selectedSkillSlug, enabled: false);
        SkillsFeedbackText.Text = res.Message;
        RefreshSkillsList();
    }

    private void ToggleNewSkillPanel_Click(object sender, RoutedEventArgs e)
    {
        if (NewSkillPanel.Visibility == Visibility.Visible)
        {
            NewSkillPanel.Visibility = Visibility.Collapsed;
            return;
        }

        NewSkillNameBox.Text = "Nuova skill";
        NewSkillDescBox.Text = "Descrivi in una frase cosa fa questa skill.";
        NewSkillWhenBox.Text = "Quando l'utente chiede questo compito specifico.";
        NewSkillInstructionsBox.Text = "1. Primo passo chiaro.\n2. Usa solo strumenti tipizzati di Grail.\n3. Presenta il riepilogo finale in italiano.";
        NewSkillPanel.Visibility = Visibility.Visible;
        ImportSkillPanel.Visibility = Visibility.Collapsed;
    }

    private void CancelNewSkill_Click(object sender, RoutedEventArgs e) =>
        NewSkillPanel.Visibility = Visibility.Collapsed;

    private void CreateSkill_Click(object sender, RoutedEventArgs e)
    {
        if (_skillService is null) return;
        SkillOperationResult res = _skillService.CreateFromTemplate(
            NewSkillNameBox.Text,
            NewSkillDescBox.Text,
            NewSkillWhenBox.Text,
            NewSkillInstructionsBox.Text);
        SkillsFeedbackText.Text = res.Message;
        if (res.IsSuccess)
        {
            NewSkillPanel.Visibility = Visibility.Collapsed;
            _selectedSkillSlug = res.Slug;
            RefreshSkillsList();
        }
    }

    private void BrowseImportSkill_Click(object sender, RoutedEventArgs e)
    {
        if (_skillService is null) return;
        var dialog = new OpenFolderDialog
        {
            Title = "Seleziona la cartella della skill contenente SKILL.md"
        };

        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            return;
        }

        SkillPreview preview = _skillService.PreviewExternalFolder(dialog.FolderName);
        _pendingImportFolder = dialog.FolderName;
        ImportSkillHeaderText.Text = preview.IsValid
            ? $"Anteprima importazione: {preview.Name} ({preview.Slug})"
            : "Anteprima importazione — non valida";
        ImportSkillStatusText.Text = preview.HasSecret || !preview.IsValid
            ? (preview.ErrorMessage ?? "File SKILL.md non valido.")
            : "Controlla attentamente il contenuto prima di confermare. Verrà copiato solo SKILL.md e la skill resterà disattivata finché non la attivi.";
        ImportSkillPreviewBox.Text = preview.RawContent;
        ConfirmImportSkillButton.IsEnabled = preview.IsValid && !preview.HasSecret;
        ImportSkillPanel.Visibility = Visibility.Visible;
        NewSkillPanel.Visibility = Visibility.Collapsed;
    }

    private void ConfirmImportSkill_Click(object sender, RoutedEventArgs e)
    {
        if (_skillService is null || string.IsNullOrWhiteSpace(_pendingImportFolder)) return;
        SkillOperationResult res = _skillService.ImportFromFolder(_pendingImportFolder, confirmOverwrite: false);
        SkillsFeedbackText.Text = res.Message;
        if (res.IsSuccess)
        {
            _pendingImportFolder = null;
            ImportSkillPanel.Visibility = Visibility.Collapsed;
            _selectedSkillSlug = res.Slug;
            RefreshSkillsList();
        }
    }

    private void CancelImportSkill_Click(object sender, RoutedEventArgs e)
    {
        _pendingImportFolder = null;
        ImportSkillPanel.Visibility = Visibility.Collapsed;
    }

    // --- MCP CLIENT ---

    private void RefreshMcpUi()
    {
        _mcpServers.Clear();
        if (_mcpService is null) return;

        McpClientConfig config = _mcpService.GetConfig();
        _suppressToggleEvents = true;
        try
        {
            McpClientEnabledToggle.IsChecked = config.ClientEnabled;
        }
        finally
        {
            _suppressToggleEvents = false;
        }

        McpAllowlistBox.Text = string.Join(Environment.NewLine, config.SafeAllowedCommands);

        var statuses = _mcpService.GetServerStatuses().ToDictionary(s => s.ServerId, StringComparer.OrdinalIgnoreCase);
        foreach (McpServerConfig server in config.SafeServers)
        {
            statuses.TryGetValue(server.Id, out McpServerStatus? st);
            bool connected = st?.IsConnected ?? false;
            string statusLabel = st?.StatusLabel ?? "Disattivo";
            string statusMsg = st?.StatusMessage ?? (server.Notes ?? string.Empty);

            (Brush bg, Brush fg) = connected
                ? (UiStatusPalette.GreenBg, UiStatusPalette.GreenText)
                : statusLabel == "Errore"
                    ? (UiStatusPalette.RedBg, UiStatusPalette.RedText)
                    : statusLabel == "Da approvare"
                        ? (UiStatusPalette.AmberBg, UiStatusPalette.AmberText)
                        : (UiStatusPalette.GrayBg, UiStatusPalette.GrayText);

            string cmdSummary = $"{server.Command} {string.Join(' ', server.SafeArguments)}".Trim();
            string toggleLabel = server.IsEnabled && server.UserApproved ? "Disattiva" : "Approva e attiva";

            _mcpServers.Add(new McpServerListItem(
                server.Id,
                server.DisplayName,
                cmdSummary,
                statusLabel,
                statusMsg,
                toggleLabel,
                bg,
                fg,
                connected ? Visibility.Collapsed : Visibility.Visible,
                connected ? Visibility.Visible : Visibility.Collapsed));
        }
    }

    private void McpClientEnabledToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressToggleEvents || _mcpService is null) return;
        bool enabled = McpClientEnabledToggle.IsChecked == true;
        McpClientConfig config = _mcpService.GetConfig();
        _mcpService.SaveConfig(config with { ClientEnabled = enabled });
        McpFeedbackText.Text = enabled
            ? "Client MCP abilitato. Connetti solo i server approvati."
            : "Client MCP disattivato: eventuali connessioni attive sono state chiuse.";
        RefreshMcpUi();
    }

    private void SaveMcpAllowlist_Click(object sender, RoutedEventArgs e)
    {
        if (_mcpService is null) return;
        List<string> lines = McpAllowlistBox.Text
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        McpClientConfig config = _mcpService.GetConfig();
        _mcpService.SaveConfig(config with { AllowedCommands = lines });
        McpFeedbackText.Text = $"Allowlist salvata ({lines.Count} comandi consentiti).";
        RefreshMcpUi();
    }

    private void AddMcpPreset_Click(object sender, RoutedEventArgs e)
    {
        if (_mcpService is null || sender is not FrameworkElement { Tag: string presetId }) return;
        _mcpService.AddPreset(presetId);
        McpServerPreset? preset = McpPresetCatalog.All.FirstOrDefault(p => p.Id == presetId);
        McpFeedbackText.Text = preset?.SetupNote ?? "Preset aggiunto (spento e da approvare).";
        RefreshMcpUi();
    }

    private void ToggleMcpServerApproval_Click(object sender, RoutedEventArgs e)
    {
        if (_mcpService is null || sender is not FrameworkElement { Tag: string serverId }) return;
        McpClientConfig config = _mcpService.GetConfig();
        List<McpServerConfig> updated = config.SafeServers.Select(s =>
        {
            if (!string.Equals(s.Id, serverId, StringComparison.OrdinalIgnoreCase)) return s;
            bool next = !(s.IsEnabled && s.UserApproved);
            return s with { IsEnabled = next, UserApproved = next };
        }).ToList();

        _mcpService.SaveConfig(config with { Servers = updated });
        RefreshMcpUi();
    }

    private async void ConnectMcpServer_Click(object sender, RoutedEventArgs e)
    {
        if (_mcpService is null || sender is not FrameworkElement { Tag: string serverId }) return;
        McpFeedbackText.Text = $"Connessione a '{serverId}' in corso…";
        McpConnectResult res = await _mcpService.ConnectServerAsync(serverId);
        McpFeedbackText.Text = res.Message;
        RefreshMcpUi();
    }

    private async void DisconnectMcpServer_Click(object sender, RoutedEventArgs e)
    {
        if (_mcpService is null || sender is not FrameworkElement { Tag: string serverId }) return;
        await _mcpService.DisconnectServerAsync(serverId);
        McpFeedbackText.Text = $"Server '{serverId}' disconnesso.";
        RefreshMcpUi();
    }

    private void RemoveMcpServer_Click(object sender, RoutedEventArgs e)
    {
        if (_mcpService is null || sender is not FrameworkElement { Tag: string serverId }) return;
        McpClientConfig config = _mcpService.GetConfig();
        List<McpServerConfig> updated = config.SafeServers
            .Where(s => !string.Equals(s.Id, serverId, StringComparison.OrdinalIgnoreCase))
            .ToList();
        _mcpService.SaveConfig(config with { Servers = updated });
        McpFeedbackText.Text = $"Server '{serverId}' rimosso.";
        RefreshMcpUi();
    }

    private void AddCustomMcpServer_Click(object sender, RoutedEventArgs e)
    {
        if (_mcpService is null) return;
        string id = McpCommandGuard.NormalizeServerId(NewMcpIdBox.Text);
        string cmd = NewMcpCommandBox.Text.Trim();
        if (!McpCommandGuard.IsValidServerId(id) || string.IsNullOrWhiteSpace(cmd))
        {
            McpFeedbackText.Text = "Inserisci un ID valido (es. mio-server) e il comando eseguibile.";
            return;
        }

        List<string> args = NewMcpArgsBox.Text
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();

        ToolRiskLevel risk = ToolRiskLevel.ReversibleWrite;
        if (NewMcpRiskCombo.SelectedItem is ComboBoxItem { Tag: string riskTag } &&
            Enum.TryParse(riskTag, out ToolRiskLevel parsed))
        {
            risk = parsed;
        }

        McpClientConfig config = _mcpService.GetConfig();
        List<McpServerConfig> servers = config.SafeServers
            .Where(s => !string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase))
            .ToList();
        servers.Add(new McpServerConfig(id, id, cmd, args, null, IsEnabled: false, UserApproved: false, DefaultRiskLevel: risk));
        _mcpService.SaveConfig(config with { Servers = servers });

        NewMcpIdBox.Clear();
        NewMcpCommandBox.Clear();
        NewMcpArgsBox.Clear();
        McpFeedbackText.Text = $"Server '{id}' aggiunto (spento e da approvare). Ricorda di aggiungere '{cmd}' all'allowlist.";
        RefreshMcpUi();
    }

    // --- SUBAGENTI ---

    private void RefreshSubagentsUi()
    {
        if (_chatService is null) return;
        AgentSettings settings = _chatService.GetAgentSettings();
        SubagentsEnabledToggle.IsChecked = settings.SubagentsEnabled;
        SubagentsMaxParallelBox.Text = settings.MaxParallelSubagents.ToString();
        SubagentsMaxStepsBox.Text = settings.SubagentMaxSteps.ToString();
        SubagentsTimeoutBox.Text = settings.SubagentTimeoutSeconds.ToString();
    }

    private void SaveSubagents_Click(object sender, RoutedEventArgs e)
    {
        if (_chatService is null) return;
        AgentSettings current = _chatService.GetAgentSettings();
        int maxParallel = int.TryParse(SubagentsMaxParallelBox.Text.Trim(), out int mp) ? mp : current.MaxParallelSubagents;
        int maxSteps = int.TryParse(SubagentsMaxStepsBox.Text.Trim(), out int ms) ? ms : current.SubagentMaxSteps;
        int timeoutSec = int.TryParse(SubagentsTimeoutBox.Text.Trim(), out int ts) ? ts : current.SubagentTimeoutSeconds;

        AgentSettings saved = _chatService.SetAgentSettings(current with
        {
            SubagentsEnabled = SubagentsEnabledToggle.IsChecked == true,
            MaxParallelSubagents = maxParallel,
            SubagentMaxSteps = maxSteps,
            SubagentTimeoutSeconds = timeoutSec
        });

        SubagentsMaxParallelBox.Text = saved.MaxParallelSubagents.ToString();
        SubagentsMaxStepsBox.Text = saved.SubagentMaxSteps.ToString();
        SubagentsTimeoutBox.Text = saved.SubagentTimeoutSeconds.ToString();
        SubagentsFeedbackText.Text = $"Salvato (max {saved.MaxParallelSubagents} paralleli, {saved.SubagentMaxSteps} passi, {saved.SubagentTimeoutSeconds}s).";
    }

    private static void OpenFolderInExplorer(string? folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath)) return;
        try
        {
            var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
            psi.ArgumentList.Add(folderPath);
            Process.Start(psi);
        }
        catch
        {
            // Ignore explorer launch errors.
        }
    }

    public sealed record SkillListItem(
        string Slug,
        string Name,
        string OriginLabel,
        string StatusLabel,
        Brush BadgeBg,
        Brush BadgeFg);

    public sealed record McpServerListItem(
        string ServerId,
        string DisplayName,
        string CommandLineSummary,
        string StatusLabel,
        string StatusMessage,
        string ToggleApprovalLabel,
        Brush BadgeBg,
        Brush BadgeFg,
        Visibility ConnectVisibility,
        Visibility DisconnectVisibility);
}
