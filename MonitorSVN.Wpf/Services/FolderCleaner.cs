namespace MonitorSVN.Services;

/// <summary>O que a limpeza vai apagar (so a raiz da pasta conta como "itens"; os bytes sao de tudo que vai embora).</summary>
public sealed record CleanPlan(int Files, int Folders, long Bytes)
{
    public bool IsEmpty => Files == 0 && Folders == 0;
}

/// <param name="Files">Arquivos apagados (de qualquer nivel).</param>
/// <param name="Folders">Pastas apagadas (de qualquer nivel).</param>
/// <param name="Failures">O que nao foi possivel apagar (em uso, sem permissao), com o motivo.</param>
public sealed record CleanResult(int Files, int Folders, long Bytes, List<string> Failures);

/// <summary>
/// Limpeza da pasta Local ou Cloud de uma versao: apaga tudo o que esta nela, MENOS a pasta
/// <see cref="ClosingService.CommandsFolder"/> (comandosCMD, com o BAT de fechamento). A propria pasta da versao
/// continua existindo. So atua em pasta que seja filha direta da pasta raiz de geracao.
/// </summary>
public static class FolderCleaner
{
    /// <summary>Nomes da raiz da pasta que a limpeza nunca apaga.</summary>
    public static bool IsPreserved(string name) =>
        name.Equals(ClosingService.CommandsFolder, StringComparison.OrdinalIgnoreCase) ||
        name.Equals(ProjectLock.FileName, StringComparison.OrdinalIgnoreCase);   // a trava que protege a propria limpeza

    private static string Trim(string path) => Path.GetFullPath(path).TrimEnd('\\', '/');

    /// <summary>Motivo para NAO limpar, ou null. Nunca limpa fora da pasta raiz de geracao.</summary>
    public static string? BlockReason(string generationRoot, string folder)
    {
        if (string.IsNullOrWhiteSpace(generationRoot)) return "A pasta raiz de geração não está configurada.";
        if (string.IsNullOrWhiteSpace(folder)) return "Pasta da versão não informada.";

        string root, target;
        try { root = Trim(generationRoot); target = Trim(folder); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        { return "Caminho inválido: " + ex.Message; }

        var parent = Path.GetDirectoryName(target)?.TrimEnd('\\', '/');
        if (parent is null || !parent.Equals(root, StringComparison.OrdinalIgnoreCase) || target.Equals(root, StringComparison.OrdinalIgnoreCase))
            return $"A pasta não está diretamente dentro da pasta raiz de geração ({root}); por segurança não será limpa.";
        if (!Directory.Exists(target)) return $"Pasta não encontrada: {target}";
        return null;
    }

    /// <summary>true se ha algo que a limpeza apagaria (so olha a raiz, rapido).</summary>
    public static bool HasRemovable(string folder)
    {
        try { return Directory.EnumerateFileSystemEntries(folder).Any(p => !IsPreserved(Path.GetFileName(p))); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static bool IsLink(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Conta o que seria apagado (para o operador confirmar). Nao altera nada.</summary>
    public static CleanPlan Plan(string folder)
    {
        int files = 0, folders = 0;
        long bytes = 0;

        void Walk(string dir)
        {
            foreach (var path in SafeEntries(dir))
            {
                if (Directory.Exists(path))
                {
                    folders++;
                    if (!IsLink(path)) Walk(path);   // atalho de pasta: so o atalho some, nao o que ele aponta
                }
                else
                {
                    files++;
                    try { bytes += new FileInfo(path).Length; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
            }
        }

        foreach (var path in SafeEntries(folder).Where(p => !IsPreserved(Path.GetFileName(p))))
        {
            if (Directory.Exists(path))
            {
                folders++;
                if (!IsLink(path)) Walk(path);
            }
            else
            {
                files++;
                try { bytes += new FileInfo(path).Length; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        return new CleanPlan(files, folders, bytes);
    }

    private static IEnumerable<string> SafeEntries(string dir)
    {
        try { return Directory.EnumerateFileSystemEntries(dir).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Array.Empty<string>(); }
    }

    /// <summary>
    /// Apaga tudo da raiz da pasta, menos comandosCMD (e a trava). Um item que nao puder ser apagado (em uso, sem
    /// permissao) e anotado em <see cref="CleanResult.Failures"/> e a limpeza segue com os demais.
    /// O chamador deve garantir antes: <see cref="BlockReason"/> nulo, sem fechamento rodando e com a trava do projeto.
    /// </summary>
    public static CleanResult Clean(string folder)
    {
        var failures = new List<string>();
        int files = 0, folders = 0;
        long bytes = 0;

        void DeleteFile(string path)
        {
            try
            {
                var info = new FileInfo(path);
                var size = info.Length;
                if ((info.Attributes & FileAttributes.ReadOnly) != 0) info.Attributes &= ~FileAttributes.ReadOnly;
                info.Delete();
                files++;
                bytes += size;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failures.Add($"{path}: {ex.Message}");
            }
        }

        void DeleteFolder(string path)
        {
            if (IsLink(path))
            {
                try { Directory.Delete(path, recursive: false); folders++; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failures.Add($"{path}: {ex.Message}"); }
                return;
            }
            foreach (var child in SafeEntries(path))
            {
                if (Directory.Exists(child)) DeleteFolder(child); else DeleteFile(child);
            }
            try { Directory.Delete(path, recursive: false); folders++; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failures.Add($"{path}: {ex.Message}"); }
        }

        foreach (var path in SafeEntries(folder).Where(p => !IsPreserved(Path.GetFileName(p))))
        {
            if (Directory.Exists(path)) DeleteFolder(path); else DeleteFile(path);
        }
        return new CleanResult(files, folders, bytes, failures);
    }
}
