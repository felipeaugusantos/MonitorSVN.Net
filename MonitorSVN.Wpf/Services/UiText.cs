namespace MonitorSVN.Services;

/// <summary>Textos da interface que dependem do estado (lista vazia, texto para suporte). Separados da janela para serem testaveis.</summary>
public static class UiText
{
    /// <summary>Texto da lista vazia: diz o motivo e o que fazer, em vez de so "nenhum resultado".</summary>
    public static string EmptyList(bool errorsOnly, bool searching, bool configured, bool anyHistory) =>
        errorsOnly ? "Nenhum erro sem solução. Clique no indicador do rodapé para voltar à lista."
        : searching ? "Nenhum resultado para a busca. Esc limpa o campo."
        : !configured ? "Nada configurado ainda. Abra a aba Configurações e informe o repositório SVN e os diretórios."
        : anyHistory ? "Nenhum commit nesta data. Tente Todos os dias ou escolha outra data."
        : "Nenhum commit ainda. Clique em Forçar monitoramento para verificar agora.";

    /// <summary>Texto para mandar ao suporte: o conteudo mais a versao do app, a maquina e a hora.</summary>
    public static string Diagnostic(string body, string appVersion, string machine, DateTime now) =>
        body.TrimEnd() + Environment.NewLine + Environment.NewLine + $"-- Monitor SVN v{appVersion} · {machine} · {now:dd/MM/yyyy HH:mm}";
}
