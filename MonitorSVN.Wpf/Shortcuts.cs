using System.Windows.Input;

namespace MonitorSVN;

public enum ShortcutAction
{
    ForceScan, Search, ClearFilters, TabMonitor, TabSettings, ErrorsOnly,
    OpenConsultaSvn, OpenScripts, OpenDdl, OpenNotices, About,
    ZoomIn, ZoomOut, ZoomReset
}

/// <summary>Atalhos de teclado da janela principal, num lugar so (usados no tratamento de teclas e listados no Sobre).</summary>
public static class Shortcuts
{
    public static ShortcutAction? Resolve(Key key, ModifierKeys mods)
    {
        var ctrl = mods.HasFlag(ModifierKeys.Control);
        var shift = mods.HasFlag(ModifierKeys.Shift);
        var alt = mods.HasFlag(ModifierKeys.Alt);
        if (alt) return null;

        if (!ctrl && !shift)
            return key switch { Key.F5 => ShortcutAction.ForceScan, Key.F1 => ShortcutAction.About, _ => null };
        if (!ctrl) return null;

        if (!shift)
            return key switch
            {
                Key.F => ShortcutAction.Search,
                Key.D1 or Key.NumPad1 => ShortcutAction.TabMonitor,
                Key.D2 or Key.NumPad2 => ShortcutAction.TabSettings,
                Key.E => ShortcutAction.ErrorsOnly,
                Key.L => ShortcutAction.ClearFilters,
                Key.OemPlus or Key.Add => ShortcutAction.ZoomIn,
                Key.OemMinus or Key.Subtract => ShortcutAction.ZoomOut,
                Key.D0 or Key.NumPad0 => ShortcutAction.ZoomReset,
                _ => null
            };

        return key switch
        {
            Key.C => ShortcutAction.OpenConsultaSvn,
            Key.S => ShortcutAction.OpenScripts,
            Key.D => ShortcutAction.OpenDdl,
            Key.A => ShortcutAction.OpenNotices,
            _ => null
        };
    }

    /// <summary>Lista para a tela Sobre: (atalho, o que faz).</summary>
    public static readonly (string Gesture, string What)[] Help =
    [
        ("F5", "Forçar monitoramento"),
        ("Ctrl+F", "Buscar na lista (abre a aba Monitor)"),
        ("Ctrl+1 / Ctrl+2", "Aba Monitor / aba Configurações"),
        ("Ctrl+L", "Limpar filtros da lista (volta para hoje, sem busca e sem filtro rápido)"),
        ("Ctrl+E", "Só erros sem solução (liga e desliga)"),
        ("Ctrl+Shift+C", "Consulta SVN"),
        ("Ctrl+Shift+S", "Scripts a rodar"),
        ("Ctrl+Shift+D", "Conferência de DDL"),
        ("Ctrl+Shift+A", "Central de avisos"),
        ("Ctrl++ / Ctrl+- / Ctrl+0", "Aumentar / diminuir / restaurar o tamanho da interface"),
        ("Ctrl+S / Ctrl+F / Alt+1…6", "Na aba Configurações: salvar / buscar configuração / ir à seção"),
        ("F1", "Sobre"),
        ("Esc", "Fecha a janela aberta (consultas, DDL, avisos) ou limpa a busca"),
    ];
}
