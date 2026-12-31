using WinProvision.Gui.Features.Setup;
using Xunit;

namespace WinProvision.Gui.Tests;

public sealed class SetupScreenTaskbarTests
{
    // window = 1 (a tela), taskbar = 2; 3 e 4 são outras janelas.
    [Theory]
    [InlineData(false, false, 1, 2, 4, false, true)] // a barra está por cima
    [InlineData(false, false, 1, 1, 4, false, false)] // a tela já está por cima
    [InlineData(false, false, 1, 3, 4, false, false)] // outra janela no ponto: não é a barra
    [InlineData(false, false, 1, 2, 3, true, false)] // diálogo de sempre visível com o foco
    [InlineData(false, false, 1, 2, 2, true, true)] // o foco é a própria barra
    [InlineData(true, false, 1, 2, 4, false, false)] // minimizada
    [InlineData(false, true, 1, 2, 4, false, false)] // "Ver log": o Bloco de Notas fica na frente
    [InlineData(false, false, 1, 0, 4, false, false)] // barra oculta: nada no ponto
    [InlineData(false, false, 0, 2, 4, false, false)] // janela ainda sem identificador
    public void RaisesOnlyWhenTheTaskbarCoversTheScreen(bool minimized, bool yielded, int window, int onTaskbarArea,
        int foreground, bool foregroundIsTopmost, bool expected) =>
        Assert.Equal(expected, SetupScreenTaskbar.ShouldRaise(minimized, yielded, window, 2, onTaskbarArea, foreground,
            foregroundIsTopmost));

    [Theory]
    [InlineData(false, false, 1, 4, "StartMenuExperienceHost", 5, true)] // menu Iniciar com o foco, no começo
    [InlineData(false, false, 1, 4, "explorer", 5, true)] // barra com o foco
    [InlineData(false, false, 1, 0, null, 5, true)] // ninguém com o foco
    [InlineData(false, false, 1, 4, "notepad", 5, false)] // Bloco de Notas ou instalador mantém o foco
    [InlineData(false, false, 1, 4, null, 5, false)] // processo desconhecido
    [InlineData(false, false, 1, 1, "WinProvision.Gui", 5, false)] // já em primeiro plano
    [InlineData(false, false, 1, 4, "explorer", 60, false)] // passado o começo
    [InlineData(true, false, 1, 4, "explorer", 5, false)] // minimizada
    [InlineData(false, true, 1, 4, "explorer", 5, false)] // "Ver log"
    [InlineData(false, false, 0, 4, "explorer", 5, false)] // janela ainda sem identificador
    public void TakesTheForegroundFromTheShellOnlyAtTheStart(bool minimized, bool yielded, int window, int foreground,
        string? process, int seconds, bool expected) =>
        Assert.Equal(expected, SetupScreenTaskbar.ShouldActivate(minimized, yielded, window, foreground, process,
            TimeSpan.FromSeconds(seconds)));
}
