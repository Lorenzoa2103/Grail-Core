using System.Diagnostics;
using System.IO;
using System.Windows;
using Wpf.Ui.Controls;

namespace Grail.App.Views;

public partial class GuideWindow : FluentWindow
{
    private readonly string? _guideFilePath;

    public GuideWindow()
    {
        InitializeComponent();
        _guideFilePath = FindGuideFilePath();

        if (!string.IsNullOrWhiteSpace(_guideFilePath) && File.Exists(_guideFilePath))
        {
            GuideSourceText.Text = $"Guida caricata da: {Path.GetFileName(_guideFilePath)}";
            GuideContentTextBox.Text = File.ReadAllText(_guideFilePath);
            OpenExternalFileButton.IsEnabled = true;
        }
        else
        {
            GuideSourceText.Text = "Guida integrata di Grail";
            GuideContentTextBox.Text = BuildFallbackGuideText();
            OpenExternalFileButton.IsEnabled = false;
        }
    }

    private static string? FindGuideFilePath()
    {
        string[] roots =
        [
            AppContext.BaseDirectory,
            Environment.CurrentDirectory
        ];

        foreach (string root in roots)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                continue;
            }

            DirectoryInfo? dir = new DirectoryInfo(root);
            for (int depth = 0; depth < 8 && dir is not null; depth++)
            {
                string candidate = Path.Combine(dir.FullName, "GUIDA_ALL_USO.md");
                if (File.Exists(candidate))
                {
                    return candidate;
                }

                dir = dir.Parent;
            }
        }

        return null;
    }

    private static string BuildFallbackGuideText() => """
        Benvenuto in Grail — il tuo assistente personale sicuro per Windows.

        COME FUNZIONA LA BARRA LATERALE:
        1. Grail Chat: parla o scrivi all'assistente (scala automatica Groq → Gemini 3.8 Flash → Gemini 3.5 Flash-Lite), sfoglia le sessioni precedenti, usa la voce (Gemini Live) o crea report dello stato del PC.
        2. Report GitHub: salva copie cifrate dei report del PC sul tuo repository privato GitHub, esegui sincronizzazioni manuali o backup automatici periodici e verifica il ripristino.
        3. Ponte Antigravity: la chat non richiama più AGY; con PC acceso e Grail aperto Muse da remoto coordina Antigravity CLI nelle cartelle autorizzate tramite il ponte, tu segui stato e sessioni e decidi merge.
        4. Muse / AgentLink: invia riepiloghi sicuri del PC a Muse e controlla eventuali indicazioni in arrivo (mai eseguite senza il tuo consenso).
        5. Impostazioni Windows: modifica impostazioni sicure del tuo account con possibilità di annullare l'ultima modifica, gestisci l'avvio con Windows, i servizi e l'ispezione delle finestre.
        6. Dashboard Web: apri la dashboard online su Cloudflare Pages e verifica il collegamento con il backend online su Render.

        PALLINI IN ALTO:
        - Verde: attivo e pronto.
        - Giallo: avvio o connessione in corso.
        - Rosso: non attivo, non ancora configurato o fermo.
        Passa il mouse sopra ogni pallino per leggere i dettagli.

        SICUREZZA:
        - Nessuna conferma sì/no: le azioni partono subito; restano allowlist, cartelle in sola lettura, blocchi sensibili e Stop emergenza. Solo l'ibernazione Windows vera chiede conferma sul PC e non parte da remoto.
        - Puoi fermare tutto all'istante con "Stop emergenza" o con la scorciatoia Ctrl+Alt+K.
        - Con Ctrl+Alt+G puoi mostrare o nascondere rapidamente la finestra di Grail.
        """;

    private void OpenExternalFileButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_guideFilePath) || !File.Exists(_guideFilePath))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = _guideFilePath,
                UseShellExecute = true
            });
        }
        catch
        {
            // Ignore shell open error; text is already visible inside the window.
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}

