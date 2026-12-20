using Grail.Core.OsCopilot;

namespace Grail.Tests;

/// <summary>
/// Regressione Task 76 (prova live 2026-12-20): "apri blocco note e scrivi
/// un hello world in rust" veniva dirottato nel percorso Modifica file
/// ("Non ho trovato 'blocco note' nelle cartelle autorizzate"). Un'app nota
/// non e' un file: il detector deterministico non deve intercettarla, cosi'
/// l'agente la gestisce con os_open_app + ui_set_control_text. Aprire
/// l'app da sola resta un comando OpenApp deterministico.
/// </summary>
public sealed class OsCopilotDetectorAppWriteTests
{
    [Theory]
    [InlineData("apri blocco note e scrivi un hello world in rust")]
    [InlineData("apri l'app blocco note e scrivi hello world in rust")]
    [InlineData("apri notepad e scrivici ciao")]
    [InlineData("apri visual studio code e scrivi un hello world in python")]
    public void OpenKnownAppAndWrite_IsNotHijackedAsFileEdit(string input)
    {
        OsNaturalCommandMatch match = OsCopilotCommandDetector.Detect(input);

        Assert.Equal(OsNaturalCommandKind.None, match.Kind);
    }

    [Fact]
    public void OpenKnownAppAlone_StillOpensApp()
    {
        OsNaturalCommandMatch match = OsCopilotCommandDetector.Detect("apri blocco note");

        Assert.Equal(OsNaturalCommandKind.OpenApp, match.Kind);
        Assert.Equal("blocco note", match.Target);
    }

    [Fact]
    public void OpenNamedFileAndWrite_StillFileEdit()
    {
        OsNaturalCommandMatch match =
            OsCopilotCommandDetector.Detect("aprimi note.txt e scrivici ciao");

        Assert.Equal(OsNaturalCommandKind.WriteOrAppendFile, match.Kind);
        Assert.Equal("note.txt", match.Target);
        Assert.Equal("ciao", match.TextContent);
    }
}
