using System.Diagnostics;
using System.Globalization;

namespace MonitorSVN.Services;

public enum HealthLevel { Ok, Warning, Problem }

/// <summary>Um ponto do resumo do diagnostico; <see cref="Section"/> e o titulo da secao que explica o assunto (ou nulo).</summary>
public sealed record HealthItem(HealthLevel Level, string Text, string? Section = null);

/// <summary>O que o resumo do diagnostico precisa saber (tudo ja lido; nada aqui acessa disco ou rede).</summary>
public sealed record AboutFacts(
    bool HasSettings, string SvnVersion, string SvnUrl, string JenkinsUrl, string UpdateFolder, bool? UpdateFolderExists,
    long LogsBytes, string ExePath);

/// <summary>Uma versao publicada e o que mudou nela (aba Novidades).</summary>
public sealed record ReleaseNote(string Date, string Title, string[] Items);

/// <summary>Regras de apresentacao da janela Sobre que nao dependem da tela: resumo de saude, novidades, idade da versao, fim do log.</summary>
public static class AboutView
{
    public const long LogsWarnBytes = 200L * 1024 * 1024;

    // ------------------------------------------------------------ resumo de saude do diagnostico

    public static IReadOnlyList<HealthItem> Problems(AboutFacts f)
    {
        var list = new List<HealthItem>();
        if (f.HasSettings)
        {
            if (f.SvnVersion.Length == 0 || f.SvnVersion.Contains("não encontrado", StringComparison.OrdinalIgnoreCase))
                list.Add(new(HealthLevel.Problem, "SVN não encontrado: informe o executável do svn nas Configurações.", "Cliente SVN"));
            if (IsPlaceholder(f.SvnUrl))
                list.Add(new(HealthLevel.Warning, "Repositório SVN ainda com o endereço de exemplo.", "Configuração"));
            if (IsPlaceholder(f.JenkinsUrl))
                list.Add(new(HealthLevel.Warning, "Jenkins sem endereço configurado.", "Configuração"));
            if (f.UpdateFolder.Trim().Length > 0 && f.UpdateFolderExists == false)
                list.Add(new(HealthLevel.Warning, "Pasta de atualização inacessível: o aviso de versão nova não funciona.", "Configuração"));
        }
        if (f.LogsBytes > LogsWarnBytes)
            list.Add(new(HealthLevel.Warning, $"Pasta de logs com {AboutInfo.SizeText(f.LogsBytes)}: vale limpar os mais antigos.", "Pastas"));
        if (RunningFromTemp(f.ExePath))
            list.Add(new(HealthLevel.Warning, "O app está rodando de uma pasta temporária (ou de dentro de um ZIP): copie o exe para uma pasta fixa.", "Ambiente"));
        if (list.Count == 0) list.Add(new(HealthLevel.Ok, "Tudo certo: nada a corrigir."));
        return list;
    }

    public static string HealthHeadline(IReadOnlyList<HealthItem> items)
    {
        var problems = items.Count(i => i.Level == HealthLevel.Problem);
        var warnings = items.Count(i => i.Level == HealthLevel.Warning);
        if (problems + warnings == 0) return "Tudo certo";
        var parts = new List<string>();
        if (problems > 0) parts.Add($"{problems} problema{(problems == 1 ? "" : "s")}");
        if (warnings > 0) parts.Add($"{warnings} aviso{(warnings == 1 ? "" : "s")}");
        return string.Join(" e ", parts);
    }

    private static bool IsPlaceholder(string? url)
    {
        var u = (url ?? "").Trim();
        return u.Length == 0 || u.Contains("exemplo", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Exe numa pasta temporaria (Temp, ou extraido de um ZIP aberto pelo Explorer): some quando a limpeza do Windows passa.</summary>
    public static bool RunningFromTemp(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return false;
        var p = exePath.Replace('/', '\\');
        var temp = Path.GetTempPath().TrimEnd('\\');
        return (temp.Length > 0 && p.StartsWith(temp + "\\", StringComparison.OrdinalIgnoreCase))
               || p.Contains("\\AppData\\Local\\Temp\\", StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------ idade da versao e arquivo novo

    /// <summary>"hoje", "há 3 h", "há 3 dias", "há 2 meses": a idade da compilacao, para saber se o exe e velho.</summary>
    public static string Age(DateTime built, DateTime now)
    {
        var span = now - built;
        if (span < TimeSpan.Zero || span.TotalMinutes < 1) return "agora há pouco";
        if (span.TotalHours < 1) return $"há {(int)span.TotalMinutes} min";
        if (span.TotalDays < 1) return $"há {(int)span.TotalHours} h";
        var days = (int)span.TotalDays;
        if (days < 60) return days == 1 ? "há 1 dia" : $"há {days} dias";
        var months = days / 30;
        return $"há {months} meses";
    }

    public sealed record UpdateFile(string? Version, DateTime Modified, long Size);

    /// <summary>Versao, data e tamanho do arquivo da pasta de atualizacao. So le os metadados; nulo se nao der.</summary>
    public static UpdateFile? ReadUpdateFile(string? path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
            var info = new FileInfo(path);
            return new UpdateFile(FileVersionInfo.GetVersionInfo(path).ProductVersion?.Split('+')[0], info.LastWriteTime, info.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    public static string UpdateFileText(UpdateFile f) =>
        $"Arquivo novo: {(f.Version is null ? "" : "v" + f.Version + " · ")}{f.Modified:dd/MM/yyyy HH:mm} · {AboutInfo.SizeText(f.Size)}";

    // ------------------------------------------------------------ diagnostico em arquivo e fim do log

    /// <summary>"diagnostico-monitorsvn-1.0.20261229.0841-20261229-0905.txt".</summary>
    public static string DiagFileName(string version, DateTime now)
    {
        var v = new string((version ?? "").Where(c => char.IsLetterOrDigit(c) || c is '.' or '-').ToArray());
        return $"diagnostico-monitorsvn-{(v.Length == 0 ? "versao" : v)}-{now:yyyyMMdd-HHmm}.txt";
    }

    /// <summary>O log mais novo da pasta (monitorsvn-AAAAMMDD.log), ou nulo.</summary>
    public static string? LatestLog(string? folder)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return null;
            return Directory.GetFiles(folder, "monitorsvn-*.log").OrderByDescending(Path.GetFileName, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>As ultimas <paramref name="count"/> linhas do arquivo, lendo com o app ainda gravando nele.</summary>
    public static IReadOnlyList<string> TailLines(string? path, int count)
    {
        var queue = new Queue<string>();
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path) || count <= 0) return queue.ToArray();
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(fs);
            while (reader.ReadLine() is { } line)
            {
                queue.Enqueue(line);
                if (queue.Count > count) queue.Dequeue();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return queue.ToArray();
    }

    public static long FolderBytes(string? folder, string pattern)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return 0;
            return new DirectoryInfo(folder).GetFiles(pattern, SearchOption.TopDirectoryOnly).Sum(f => f.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
    }

    // ------------------------------------------------------------ conexoes

    /// <summary>"✓ SVN · Repositório acessível. (1,2 s)": uma linha do resultado de "Verificar conexões".</summary>
    public static string ConnectionLine(string label, bool ok, string message, TimeSpan elapsed) =>
        $"{(ok ? "✓" : "✗")} {label} · {message.Trim()} ({Seconds(elapsed)})";

    public static string Seconds(TimeSpan t) =>
        t.TotalSeconds < 0.1 ? "<0,1 s" : t.TotalSeconds.ToString("0.0", CultureInfo.GetCultureInfo("pt-BR")) + " s";

    // ------------------------------------------------------------ novidades

    /// <summary>Do mais novo para o mais antigo. A chave e a data da publicacao (AAAAMMDD), igual ao terceiro numero da versao.</summary>
    public static readonly ReleaseNote[] Notes =
    [
        new("20261229", "Sobre, Central de avisos, Consulta SVN e Scripts a rodar", new[]
        {
            "Central de avisos: abre com lista e detalhe lado a lado, um único \"Limpar\", cartão escolhido com ✓, busca com dica e \"Excluir\" afastado dos outros botões.",
            "Sobre: sem informação repetida no topo, novidades resumidas com \"Ver todos\", menu Mais no diagnóstico, \"Comparar com\" abaixo do SHA-256 e busca de atalhos com dica.",
            "Conferência de DDL: tabelas sem linhas, dicas dentro dos campos, \"Limpar filtros\" na lista vazia, \"Ignorar\" afastado de \"Gerar\" e menu Mais no resultado.",
            "Fechamento: o aviso explica quando o BAT foi interrompido por fora (código -1073741510).",
            "Consulta SVN: tabela sem linhas, escolhidos com ✓, \"Ver no monitor\" e \"Abrir no Jenkins\" no menu Mais, resumo numa linha e \"Limpar filtros\" junto da lista vazia.",
            "Scripts a rodar: tabela sem linhas, ações do lote e do script em menus \"Mais\", busca com dica, \"Limpar filtros\" só quando há filtro, etapa e cartão escolhidos com ✓ e botões de ferramenta menores.",
            "Copiar: botão \"Copiar e limpar a origem\", destino escolhido com ✓, validações recolhidas em \"Ver detalhes\" quando tudo está OK, etapa ativa em azul suave e \"Copiar caminho\" no menu Mais do resultado.",
            "Central de avisos: lista e detalhe lado a lado em janelas mais estreitas, colunas que quebram linha sem cortar, sem rolagem horizontal, indicadores e filtros que quebram de linha e botões do detalhe abaixo do título.",
            "Modelos: modelo escolhido com ✓, menus Mais e Copiar, comparação recolhida e busca com dica. Ícone do .exe novo, legível nos tamanhos pequenos.",
            "Avisos: letras maiores, aviso de canal desativado, \"Todos os canais\", título \"alterado\" e botão Testando…. Corrigido o botão Todos os dias da lista vazia aparecendo sobre as linhas.",
            "Configurações: letras maiores, botões Incluir/Remover com texto, listas que crescem, resultado dos testes só quando existe e dicas sem repetição.",
            "Monitor: escolhas com ✓ (chips e dia), legenda da coluna Pastas em botão, letras maiores nas linhas, busca com dica e lista vazia com atalho Todos os dias.",
            "Resumo: indicadores em duas linhas, letras maiores, escolhas com ✓, rótulos curtos e Copiar resumo como botão principal.",
            "Incluir/Remover lib: mais largas, pastas calculadas recolhidas, Marcar ▾, escolha com ✓ e, no Remover, Trocar a lib.",
            "Conferência de DDL: formulário numa linha, contagens nos títulos das abas, coluna de objetos que estica e Copiar e exportar num menu só.",
            "Scripts a rodar: um só botão principal (Próximo passo), Exportar e opções num menu, detalhe recolhível (Ctrl+D), filtros que quebram linha e cartões acessíveis pelo teclado.",
            "Consulta SVN: filtros extras recolhidos em Mais filtros, detalhe com menos botões (Copiar ▾, setas da versão), duplo clique abre as alterações e dica dos operadores no campo.",
            "Incluir lib: várias libs de uma vez (uma por linha), gravadas uma a uma; as que falharem são listadas.",
            "Incluir/Remover lib: grupos de modelos, prévia com diff lado a lado, pendências no rodapé, confirmação com resumo e relatório.",
            "Conferência de DDL: frase-resumo, idade dos pendentes, agrupar, atalhos Hoje/Meus/Atrasados, busca com operadores, gerar scripts em lote e detalhe lado a lado.",
            "Rodar em ordem: assistente que mostra um script por vez para copiar e marcar como rodado (o app não roda nada no banco).",
            "Aviso de ordem quando um script usa tabela criada por outro, comparação com a última varredura e conjuntos de versões.",
            "Agrupar por situação, banco ou tabela, colunas opcionais, busca por tabela/situação/banco/texto e prévia do .sql por script.",
            "Sobre: resumo de saúde no Diagnóstico, verificação de conexões, salvar diagnóstico em arquivo e ver o fim do log.",
            "Sobre: dados do arquivo novo (versão, data, tamanho e SHA-256) antes de copiar a atualização.",
            "Central de avisos: texto legível no tema escuro.",
        }),
        new("20261228", "Cópias .C, lista principal e janelas novas", new[]
        {
            "Pastas como 379.48.2.30.74.150.100.C e …150.45.C agora são versões próprias, com o nome do job do Jenkins.",
            "Seta de expandir revela os commits da mesma versão mesmo com um cartão ativo; Hoje, Ontem e Todos valem com o cartão.",
            "Novas telas de Configurações, Resumo, Modelos e Central de avisos (filtros, seleção múltipla, desfazer, atalhos).",
        }),
    ];

    /// <summary>Terceiro numero da versao ("1.0.20261228.1533" vira 20261228) ou 0.</summary>
    public static int ReleaseDate(string? version)
    {
        var parts = (version ?? "").Split('.');
        return parts.Length >= 3 && int.TryParse(parts[2], out var d) ? d : 0;
    }

    public static bool IsThisRelease(ReleaseNote note, string? version) =>
        int.TryParse(note.Date, out var d) && d == ReleaseDate(version);

    public static string DateText(ReleaseNote note) =>
        DateTime.TryParseExact(note.Date, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d.ToString("dd/MM/yyyy") : note.Date;

    // ------------------------------------------------------------ atalhos

    /// <summary>Grupos de atalhos na ordem de aparicao, sem repetir.</summary>
    public static IReadOnlyList<string> Groups(IEnumerable<(string Group, string Gesture, string What)> all) =>
        all.Select(a => a.Group).Distinct().ToList();

    public static bool ShortcutMatches((string Group, string Gesture, string What) s, string? group, string query) =>
        (string.IsNullOrEmpty(group) || s.Group == group) &&
        (query.Length == 0 || s.Gesture.Contains(query, StringComparison.OrdinalIgnoreCase)
         || s.What.Contains(query, StringComparison.OrdinalIgnoreCase) || s.Group.Contains(query, StringComparison.OrdinalIgnoreCase));
}
