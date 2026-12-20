using System.Globalization;
using System.Text.RegularExpressions;

namespace Grail.Core.OsCopilot;

/// <summary>
/// Deterministic, zero-LLM detector for natural Italian/English OS Co-pilot commands
/// from both Voice ("Hey Grail, passa alla prossima canzone") and Chat ("aprimi quel file e scrivici ciao").
/// Carefully avoids hijacking definitional questions, browser commands, screen commands, settings undo, or autonomy commands.
/// </summary>
public static partial class OsCopilotCommandDetector
{
    public static OsNaturalCommandMatch Detect(string? rawInput)
    {
        if (string.IsNullOrWhiteSpace(rawInput))
        {
            return OsNaturalCommandMatch.None;
        }

        string text = StripWakePrefix(rawInput.Trim());
        if (string.IsNullOrWhiteSpace(text))
        {
            return OsNaturalCommandMatch.None;
        }

        // Never hijack definitional questions ("cos'è il volume?", "come funziona Spotify?").
        if (DefinitionalQuestionRegex().IsMatch(text))
        {
            return OsNaturalCommandMatch.None;
        }

        // Never hijack browser or screen commands handled by Tasks 39/40.
        if (BrowserOrScreenGuardRegex().IsMatch(text))
        {
            return OsNaturalCommandMatch.None;
        }

        // 1. Explicit confirm / cancel pending file edit preview & undo last action.

        if (UndoLastActionRegex().IsMatch(text))
        {
            return new OsNaturalCommandMatch(OsNaturalCommandKind.UndoLastAction);
        }

        // 2. Media commands.
        OsNaturalCommandMatch media = TryDetectMedia(text);
        if (media.Kind != OsNaturalCommandKind.None)
        {
            return media;
        }

        // 3. Natural File commands (must run BEFORE generic "apri <app>" so "aprimi note.txt e scrivici ciao" matches file!).
        OsNaturalCommandMatch file = TryDetectFile(text);
        if (file.Kind != OsNaturalCommandKind.None)
        {
            return file;
        }

        // 4. Window & App commands.
        OsNaturalCommandMatch win = TryDetectWindowOrApp(text);
        if (win.Kind != OsNaturalCommandKind.None)
        {
            return win;
        }

        return OsNaturalCommandMatch.None;
    }

    private static string StripWakePrefix(string input) =>
        WakePrefixRegex().Replace(input, string.Empty).Trim();

    private static OsNaturalCommandMatch TryDetectMedia(string text)
    {
        if (NowPlayingRegex().IsMatch(text))
        {
            return new OsNaturalCommandMatch(OsNaturalCommandKind.MediaAction, MediaAction: OsMediaAction.GetStatus);
        }

        if (NextTrackRegex().IsMatch(text))
        {
            return new OsNaturalCommandMatch(OsNaturalCommandKind.MediaAction, MediaAction: OsMediaAction.NextTrack);
        }

        if (PreviousTrackRegex().IsMatch(text))
        {
            return new OsNaturalCommandMatch(OsNaturalCommandKind.MediaAction, MediaAction: OsMediaAction.PreviousTrack);
        }

        if (PlayPauseToggleRegex().IsMatch(text))
        {
            return new OsNaturalCommandMatch(OsNaturalCommandKind.MediaAction, MediaAction: OsMediaAction.PlayPause);
        }

        if (PauseMediaRegex().IsMatch(text))
        {
            return new OsNaturalCommandMatch(OsNaturalCommandKind.MediaAction, MediaAction: OsMediaAction.Pause);
        }

        if (PlayMediaRegex().IsMatch(text))
        {
            return new OsNaturalCommandMatch(OsNaturalCommandKind.MediaAction, MediaAction: OsMediaAction.Play);
        }

        Match setVol = SetVolumeRegex().Match(text);
        if (setVol.Success && int.TryParse(setVol.Groups["level"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int level))
        {
            return new OsNaturalCommandMatch(
                OsNaturalCommandKind.MediaAction,
                MediaAction: OsMediaAction.SetVolume,
                VolumePercent: Math.Clamp(level, 0, 100));
        }

        Match volUp = VolumeUpRegex().Match(text);
        if (volUp.Success)
        {
            int step = TryParseOptionalStep(volUp.Groups["step"].Value) ?? OsCopilotDefaults.DefaultVolumeStep;
            return new OsNaturalCommandMatch(
                OsNaturalCommandKind.MediaAction,
                MediaAction: OsMediaAction.VolumeUp,
                VolumeStep: step);
        }

        Match volDown = VolumeDownRegex().Match(text);
        if (volDown.Success)
        {
            int step = TryParseOptionalStep(volDown.Groups["step"].Value) ?? OsCopilotDefaults.DefaultVolumeStep;
            return new OsNaturalCommandMatch(
                OsNaturalCommandKind.MediaAction,
                MediaAction: OsMediaAction.VolumeDown,
                VolumeStep: step);
        }

        if (UnmuteRegex().IsMatch(text))
        {
            return new OsNaturalCommandMatch(OsNaturalCommandKind.MediaAction, MediaAction: OsMediaAction.Unmute);
        }

        if (MuteRegex().IsMatch(text))
        {
            return new OsNaturalCommandMatch(OsNaturalCommandKind.MediaAction, MediaAction: OsMediaAction.Mute);
        }

        return OsNaturalCommandMatch.None;
    }

    private static OsNaturalCommandMatch TryDetectFile(string text)
    {
        // "aprimi quel file e scrivici ciao" / "apri quel file e aggiungi ciao"
        Match openLastAndWrite = OpenLastFileAndWriteRegex().Match(text);
        if (openLastAndWrite.Success)
        {
            string payload = CleanTextPayload(openLastAndWrite.Groups["text"].Value);
            if (!string.IsNullOrEmpty(payload))
            {
                return new OsNaturalCommandMatch(
                    OsNaturalCommandKind.WriteOrAppendFile,
                    FileWriteMode: OsFileWriteMode.Append,
                    TextContent: payload,
                    OpenAfterWrite: true,
                    UseLastReferencedFile: true);
            }
        }

        // "aprimi note.txt e scrivici ciao" / "apri il file appunti.txt e scrivici ciao"
        Match openNamedAndWrite = OpenNamedFileAndWriteRegex().Match(text);
        if (openNamedAndWrite.Success)
        {
            string fileTarget = CleanTarget(openNamedAndWrite.Groups["file"].Value);
            string payload = CleanTextPayload(openNamedAndWrite.Groups["text"].Value);
            // "apri blocco note e scrivi un hello world in rust" e' un'app
            // nota, non un file nelle cartelle autorizzate: non dirottarlo
            // nel percorso Modifica file. Resta all'agente (os_open_app +
            // ui_set_control_text), che genera anche il testo richiesto.
            if (IsKnownAppTarget(fileTarget))
            {
                return OsNaturalCommandMatch.None;
            }

            if (!string.IsNullOrWhiteSpace(fileTarget) && !string.IsNullOrEmpty(payload))
            {
                bool isLastRef = IsLastFilePronoun(fileTarget);
                return new OsNaturalCommandMatch(
                    OsNaturalCommandKind.WriteOrAppendFile,
                    Target: isLastRef ? null : fileTarget,
                    FileWriteMode: OsFileWriteMode.Append,
                    TextContent: payload,
                    OpenAfterWrite: true,
                    UseLastReferencedFile: isLastRef);
            }
        }

        // "scrivici ciao" / "aggiungici ciao" (uses last referenced file)
        Match writeLastOnly = WriteLastFileShortRegex().Match(text);
        if (writeLastOnly.Success)
        {
            string payload = CleanTextPayload(writeLastOnly.Groups["text"].Value);
            if (!string.IsNullOrEmpty(payload))
            {
                return new OsNaturalCommandMatch(
                    OsNaturalCommandKind.WriteOrAppendFile,
                    FileWriteMode: OsFileWriteMode.Append,
                    TextContent: payload,
                    OpenAfterWrite: false,
                    UseLastReferencedFile: true);
            }
        }

        // "crea documento spesa.txt con pane e latte" / "crea un nuovo documento appunti in Documenti con testo ..."
        Match createDoc = CreateDocumentRegex().Match(text);
        if (createDoc.Success)
        {
            string docName = CleanTarget(createDoc.Groups["name"].Value);
            string? folderHint = string.IsNullOrWhiteSpace(createDoc.Groups["folder"].Value)
                ? null
                : CleanTarget(createDoc.Groups["folder"].Value);
            string payload = CleanTextPayload(createDoc.Groups["text"].Value);
            if (!string.IsNullOrWhiteSpace(docName))
            {
                return new OsNaturalCommandMatch(
                    OsNaturalCommandKind.CreateDocument,
                    Target: docName,
                    FileWriteMode: OsFileWriteMode.Create,
                    TextContent: payload,
                    OpenAfterWrite: false,
                    FolderHint: folderHint);
            }
        }

        // "rinomina note.txt in note_vecchie.txt"
        Match rename = RenameFileRegex().Match(text);
        if (rename.Success)
        {
            string oldName = CleanTarget(rename.Groups["old"].Value);
            string newName = CleanTarget(rename.Groups["new"].Value);
            if (!string.IsNullOrWhiteSpace(oldName) && !string.IsNullOrWhiteSpace(newName))
            {
                return new OsNaturalCommandMatch(
                    OsNaturalCommandKind.RenameFile,
                    Target: oldName,
                    SecondaryTarget: newName);
            }
        }

        // "aggiungi 'ciao' al file note.txt" / "scrivi 'ciao' in note.txt"
        Match appendToFile = AppendToFileRegex().Match(text);
        if (appendToFile.Success)
        {
            string payload = CleanTextPayload(appendToFile.Groups["text"].Value);
            string fileTarget = CleanTarget(appendToFile.Groups["file"].Value);
            if (!string.IsNullOrWhiteSpace(fileTarget) && !string.IsNullOrEmpty(payload))
            {
                bool isOverwrite = appendToFile.Groups["verb"].Value.StartsWith("sovrascrivi", StringComparison.OrdinalIgnoreCase);
                return new OsNaturalCommandMatch(
                    OsNaturalCommandKind.WriteOrAppendFile,
                    Target: fileTarget,
                    FileWriteMode: isOverwrite ? OsFileWriteMode.Write : OsFileWriteMode.Append,
                    TextContent: payload);
            }
        }

        // "cerca e apri fattura" / "trova e apri note in Documenti"
        Match searchOpen = SearchAndOpenFileRegex().Match(text);
        if (searchOpen.Success)
        {
            string query = CleanTarget(searchOpen.Groups["query"].Value);
            string? folderHint = string.IsNullOrWhiteSpace(searchOpen.Groups["folder"].Value)
                ? null
                : CleanTarget(searchOpen.Groups["folder"].Value);
            if (!string.IsNullOrWhiteSpace(query))
            {
                return new OsNaturalCommandMatch(
                    OsNaturalCommandKind.SearchAndOpenFile,
                    Target: query,
                    FolderHint: folderHint);
            }
        }

        // "apri il file note.txt" / "aprimi quel file"
        Match openFile = OpenExplicitFileRegex().Match(text);
        if (openFile.Success)
        {
            string target = CleanTarget(openFile.Groups["file"].Value);
            if (!string.IsNullOrWhiteSpace(target))
            {
                bool isLastRef = IsLastFilePronoun(target);
                return new OsNaturalCommandMatch(
                    OsNaturalCommandKind.OpenFile,
                    Target: isLastRef ? null : target,
                    UseLastReferencedFile: isLastRef);
            }
        }

        Match openByExt = OpenFileWithExtensionRegex().Match(text);
        if (openByExt.Success)
        {
            string target = CleanTarget(openByExt.Groups["file"].Value);
            if (!string.IsNullOrWhiteSpace(target))
            {
                return new OsNaturalCommandMatch(OsNaturalCommandKind.OpenFile, Target: target);
            }
        }

        return OsNaturalCommandMatch.None;
    }

    private static OsNaturalCommandMatch TryDetectWindowOrApp(string text)
    {
        if (ListWindowsRegex().IsMatch(text))
        {
            return new OsNaturalCommandMatch(OsNaturalCommandKind.ListWindows);
        }

        // "affianca notepad e chrome" / "metti blocco note e edge affiancate"
        Match sideBySide = SnapSideBySideRegex().Match(text);
        if (sideBySide.Success)
        {
            string first = CleanTarget(sideBySide.Groups["first"].Value);
            string second = CleanTarget(sideBySide.Groups["second"].Value);
            if (!string.IsNullOrWhiteSpace(first) && !string.IsNullOrWhiteSpace(second))
            {
                return new OsNaturalCommandMatch(
                    OsNaturalCommandKind.WindowAction,
                    WindowAction: OsWindowAction.SnapSideBySide,
                    Target: first,
                    SecondaryTarget: second);
            }
        }

        // "affianca notepad a sinistra/destra"
        Match snapDir = SnapDirectionRegex().Match(text);
        if (snapDir.Success)
        {
            string target = CleanTarget(snapDir.Groups["target"].Value);
            bool isRight = snapDir.Groups["side"].Value.StartsWith("destr", StringComparison.OrdinalIgnoreCase) ||
                           snapDir.Groups["side"].Value.Equals("right", StringComparison.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(target))
            {
                return new OsNaturalCommandMatch(
                    OsNaturalCommandKind.WindowAction,
                    WindowAction: isRight ? OsWindowAction.SnapRight : OsWindowAction.SnapLeft,
                    Target: target);
            }
        }

        Match focus = FocusWindowRegex().Match(text);
        if (focus.Success)
        {
            string target = CleanTarget(focus.Groups["target"].Value);
            if (!string.IsNullOrWhiteSpace(target))
            {
                return new OsNaturalCommandMatch(OsNaturalCommandKind.WindowAction, WindowAction: OsWindowAction.Focus, Target: target);
            }
        }

        Match maximize = MaximizeWindowRegex().Match(text);
        if (maximize.Success)
        {
            string target = CleanTarget(maximize.Groups["target"].Value);
            if (!string.IsNullOrWhiteSpace(target))
            {
                return new OsNaturalCommandMatch(OsNaturalCommandKind.WindowAction, WindowAction: OsWindowAction.Maximize, Target: target);
            }
        }

        Match minimize = MinimizeWindowRegex().Match(text);
        if (minimize.Success)
        {
            string target = CleanTarget(minimize.Groups["target"].Value);
            if (!string.IsNullOrWhiteSpace(target))
            {
                return new OsNaturalCommandMatch(OsNaturalCommandKind.WindowAction, WindowAction: OsWindowAction.Minimize, Target: target);
            }
        }

        Match restore = RestoreWindowRegex().Match(text);
        if (restore.Success)
        {
            string target = CleanTarget(restore.Groups["target"].Value);
            if (!string.IsNullOrWhiteSpace(target))
            {
                return new OsNaturalCommandMatch(OsNaturalCommandKind.WindowAction, WindowAction: OsWindowAction.Restore, Target: target);
            }
        }

        Match close = CloseAppOrWindowRegex().Match(text);
        if (close.Success)
        {
            string target = CleanTarget(close.Groups["target"].Value);
            if (!string.IsNullOrWhiteSpace(target) &&
                !target.Equals("grail", StringComparison.OrdinalIgnoreCase))
            {
                return new OsNaturalCommandMatch(OsNaturalCommandKind.WindowAction, WindowAction: OsWindowAction.Close, Target: target);
            }
        }

        // "apri blocco note" / "avvia calcolatrice" — only when target is a known allowlist app or forbidden shell.
        Match openApp = OpenAppRegex().Match(text);
        if (openApp.Success)
        {
            string candidate = CleanTarget(openApp.Groups["app"].Value);
            if (!string.IsNullOrWhiteSpace(candidate) &&
                (OsAppCatalog.TryResolve(candidate, out _) || OsCopilotDefaults.ForbiddenShellNames.Contains(candidate)))
            {
                return new OsNaturalCommandMatch(OsNaturalCommandKind.OpenApp, Target: candidate);
            }
        }

        return OsNaturalCommandMatch.None;
    }

    private static int? TryParseOptionalStep(string raw) =>
        int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int step)
            ? Math.Clamp(step, OsCopilotDefaults.MinVolumeStep, OsCopilotDefaults.MaxVolumeStep)
            : null;

    private static string CleanTarget(string raw)
    {
        string trimmed = (raw ?? string.Empty).Trim().Trim('"', '\'', '.', '!', '?', ',', ';');
        trimmed = LeadingArticleRegex().Replace(trimmed, string.Empty).Trim();
        return trimmed;
    }

    private static string CleanTextPayload(string raw) =>
        (raw ?? string.Empty).Trim().Trim('"', '\'');

    private static bool IsKnownAppTarget(string target)
    {
        string candidate = (target ?? string.Empty).Trim();
        foreach (string prefix in new[]
                 {
                     "l'app ", "l’applicazione ", "l'applicazione ", "la app ",
                     "il programma ", "programma ", "app ", "applicazione "
                 })
        {
            if (candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                candidate = candidate[prefix.Length..].Trim();
                break;
            }
        }

        return OsAppCatalog.TryResolve(candidate, out _) ||
               OsCopilotDefaults.ForbiddenShellNames.Contains(candidate);
    }

    private static bool IsLastFilePronoun(string target) =>
        target.Equals("quel file", StringComparison.OrdinalIgnoreCase) ||
        target.Equals("questo file", StringComparison.OrdinalIgnoreCase) ||
        target.Equals("ultimo file", StringComparison.OrdinalIgnoreCase) ||
        target.Equals("l'ultimo file", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"^\s*(?:(?:hey|ehi|ok|ciao)\s+)?grail[\s,:\-!?]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WakePrefixRegex();

    [GeneratedRegex(@"^\s*(?:che\s+cos['’]?[eè]|cos['’]?[eè]|cosa\s+significa|spiega(mi)?|come\s+funziona|what\s+is|explain)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DefinitionalQuestionRegex();

    [GeneratedRegex(@"\b(?:compila\s+(?:questa\s+)?pagina|conferma\s+compilazione|annulla\s+compilazione|schede\s+del\s+browser|cosa\s+sto\s+guardando|riassumi\s+questa\s+pagina|dove\s+clicco)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BrowserOrScreenGuardRegex();



    [GeneratedRegex(@"^\s*(?:annulla|ripristina)\s+(?:l['’])?ultima\s+(?:azione|modifica\s+file)\s*[.!?]*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UndoLastActionRegex();

    // Media regexes
    [GeneratedRegex(@"\b(?:cosa\s+sta\s+suonando|che\s+(?:canzone|brano|musica|traccia)\s+(?:sta\s+suonando|[eè])|stato\s+(?:media|riproduzione)|what['’]?s\s+playing|now\s+playing)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NowPlayingRegex();

    [GeneratedRegex(@"\b(?:passa\s+alla\s+prossim[ao]\s+(?:canzone|traccia|brano)|prossim[ao]\s+(?:canzone|traccia|brano)|(?:canzone|traccia|brano)\s+successiv[ao]|salta\s+(?:la\s+)?(?:canzone|traccia|brano)|cambia\s+(?:canzone|traccia|brano)|next\s+(?:song|track))\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NextTrackRegex();

    [GeneratedRegex(@"\b(?:torna\s+alla\s+(?:canzone|traccia|brano)\s+(?:precedente|prima)|(?:canzone|traccia|brano)\s+precedente|precedente\s+(?:canzone|traccia|brano)|previous\s+(?:song|track))\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PreviousTrackRegex();

    [GeneratedRegex(@"^\s*(?:play\s*/?\s*pausa|play\s+pause|commuta\s+riproduzione)\s*[.!?]*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PlayPauseToggleRegex();

    [GeneratedRegex(@"\b(?:metti\s+in\s+pausa(?:\s+la\s+musica)?|pausa\s+(?:la\s+)?musica|ferma\s+la\s+musica|stoppa\s+la\s+musica|pause\s+music)\b|^\s*pausa\s*[.!?]*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PauseMediaRegex();

    [GeneratedRegex(@"\b(?:riprendi\s+(?:la\s+)?(?:musica|riproduzione)|fai\s+partire\s+la\s+musica|metti\s+play|play\s+music)\b|^\s*play\s*[.!?]*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PlayMediaRegex();

    [GeneratedRegex(@"\b(?:imposta|metti|porta|regola)?\s*(?:il\s+)?volume\s+(?:a|al)\s+(?<level>\d{1,3})\s*%?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SetVolumeRegex();

    [GeneratedRegex(@"\b(?:alza|aumenta)\s+(?:il\s+)?volume(?:\s+di\s+(?<step>\d{1,2})\s*%?)?\b|\bvolume\s+su\b|\bvolume\s+up\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VolumeUpRegex();

    [GeneratedRegex(@"\b(?:abbassa|diminuisci|riduci)\s+(?:il\s+)?volume(?:\s+di\s+(?<step>\d{1,2})\s*%?)?\b|\bvolume\s+gi[uù]\b|\bvolume\s+down\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VolumeDownRegex();

    [GeneratedRegex(@"\b(?:togli\s+(?:il\s+)?muto|riattiva\s+(?:l['’])?audio|attiva\s+(?:l['’])?audio|smuta|unmute)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UnmuteRegex();

    [GeneratedRegex(@"\b(?:metti\s+(?:in\s+)?muto|muta\s+(?:l['’])?audio|silenzia\s+(?:l['’])?audio|togli\s+(?:l['’])?audio|mute\s+audio)\b|^\s*muto\s*[.!?]*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MuteRegex();

    // Natural file regexes
    [GeneratedRegex(@"^\s*(?:apri|aprimi|aprimmi)\s+(?:quel|questo|l['’]ultimo)\s+file\s+e\s+(?:scrivici|scrivi|aggiungici|aggiungi)\s+(?<text>.+?)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OpenLastFileAndWriteRegex();

    [GeneratedRegex(@"^\s*(?:apri|aprimi|aprimmi)\s+(?:il\s+file\s+)?(?<file>[^\r\n]+?)\s+e\s+(?:scrivici|scrivi|aggiungici|aggiungi)\s+(?<text>.+?)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OpenNamedFileAndWriteRegex();

    [GeneratedRegex(@"^\s*(?:scrivici|aggiungici)\s+(?<text>.+?)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WriteLastFileShortRegex();

    [GeneratedRegex(@"^\s*crea\s+(?:un\s+(?:nuovo\s+)?)?(?:documento|file)\s+(?<name>[^\s""']+|""[^""]+"")(?:\s+(?:in|nella\s+cartella)\s+(?<folder>[^\s""']+|""[^""]+""))?(?:\s+(?:con(?:\s+testo)?|e\s+scrivici|scrivici)\s+(?<text>.+))?\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CreateDocumentRegex();

    [GeneratedRegex(@"^\s*rinomina\s+(?:il\s+file\s+)?(?<old>.+?)\s+in\s+(?<new>[^\r\n]+?)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RenameFileRegex();

    [GeneratedRegex(@"^\s*(?<verb>aggiungi|scrivi|sovrascrivi)\s+(?<text>.+?)\s+(?:nel\s+file|al\s+file|in|a)\s+(?<file>[\w\-.\\/: ]+\.[a-zA-Z0-9]{1,8}|""[^""]+"")\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AppendToFileRegex();

    [GeneratedRegex(@"^\s*(?:cerca|trova)\s+e\s+apri\s+(?:il\s+file\s+)?(?<query>.+?)(?:\s+(?:in|nella\s+cartella)\s+(?<folder>[^\s""']+|""[^""]+""))?\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SearchAndOpenFileRegex();

    [GeneratedRegex(@"^\s*(?:apri|aprimi|aprimmi)\s+(?:il\s+file\s+)(?<file>.+?)\s*$|^\s*(?:apri|aprimi|aprimmi)\s+(?<file>(?:quel|questo|l['’]ultimo)\s+file)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OpenExplicitFileRegex();

    [GeneratedRegex(@"^\s*(?:apri|aprimi|aprimmi)\s+(?<file>[^\r\n]+\.(?:txt|md|markdown|csv|json|xml|log|rtf|docx?|xlsx?|pptx?|pdf|png|jpe?g|gif|webp|mp3|wav|mp4|html?|cs|py|ts|sql|exe|bat|cmd|ps1|vbs|lnk))\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OpenFileWithExtensionRegex();

    // Window & App regexes
    [GeneratedRegex(@"\b(?:elenca|mostra(?:mi)?|lista|quali\s+sono)\s+(?:le\s+)?finestre\s+aperte\b|\bquali\s+finestre\s+sono\s+aperte\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ListWindowsRegex();

    [GeneratedRegex(@"^\s*(?:affianca|metti\s+affiancat[ei])\s+(?<first>.+?)\s+(?:e|con|accanto\s+a)\s+(?<second>.+?)(?:\s+affiancat[ei])?\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SnapSideBySideRegex();

    [GeneratedRegex(@"^\s*(?:affianca|sposta|metti)\s+(?:la\s+finestra\s+(?:di\s+)?)?(?<target>.+?)\s+a\s+(?<side>sinistra|destra|left|right)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SnapDirectionRegex();

    [GeneratedRegex(@"^\s*(?:porta|metti)\s+(?:la\s+finestra\s+(?:di\s+)?)?(?<target>.+?)\s+in\s+primo\s+piano\s*$|^\s*(?:porta|metti)\s+in\s+primo\s+piano\s+(?:la\s+finestra\s+(?:di\s+)?)?(?<target>.+?)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FocusWindowRegex();

    [GeneratedRegex(@"^\s*(?:massimizza|ingrandisci)\s+(?:la\s+finestra\s+(?:di\s+)?)?(?<target>.+?)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MaximizeWindowRegex();

    [GeneratedRegex(@"^\s*(?:minimizza|riduci\s+a\s+icona)\s+(?:la\s+finestra\s+(?:di\s+)?)?(?<target>.+?)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MinimizeWindowRegex();

    [GeneratedRegex(@"^\s*ripristina\s+(?:la\s+)?finestra\s+(?:di\s+)?(?<target>.+?)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RestoreWindowRegex();

    [GeneratedRegex(@"^\s*chiudi\s+(?:la\s+finestra\s+(?:di\s+)?|l['’]app\s+)?(?<target>.+?)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CloseAppOrWindowRegex();

    [GeneratedRegex(@"^\s*(?:apri|aprimi|aprimmi|avvia|lancia)\s+(?:l['’]app\s+|il\s+programma\s+)?(?<app>.+?)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OpenAppRegex();

    [GeneratedRegex(@"^(?:il|la|lo|l['’]|i|gli|le|un|uno|una)\s+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LeadingArticleRegex();
}
