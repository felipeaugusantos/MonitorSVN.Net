using MonitorSVN.Services;

namespace MonitorSVN.Tests;

public class FolderCleanerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "msvn-clean-" + Guid.NewGuid().ToString("N"));

    public FolderCleanerTests() => Directory.CreateDirectory(_root);
    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
                File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(_root, true);
        }
        catch (IOException) { }
    }

    private string MakeVersion(string name = "379.48.2.30.74.150")
    {
        var folder = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.Combine(folder, "comandosCMD", "sub"));
        File.WriteAllText(Path.Combine(folder, "comandosCMD", "_FechamentoArquivos.bat"), "@echo off");
        File.WriteAllText(Path.Combine(folder, "comandosCMD", "sub", "x.txt"), "x");
        File.WriteAllBytes(Path.Combine(folder, "autcom.zip"), new byte[2048]);
        File.WriteAllBytes(Path.Combine(folder, "lib.dll"), new byte[1024]);
        File.WriteAllText(Path.Combine(folder, "concluido.txt"), "ok");
        Directory.CreateDirectory(Path.Combine(folder, "padrao_atualizado", "dentro"));
        File.WriteAllBytes(Path.Combine(folder, "padrao_atualizado", "dentro", "a.pas"), new byte[10]);
        return folder;
    }

    // ------------------------------------------------------------------ o que fica e o que vai

    [Fact]
    public void Everything_is_removed_except_the_commands_folder_and_its_content()
    {
        var folder = MakeVersion();

        var result = FolderCleaner.Clean(folder);

        Assert.Empty(result.Failures);
        Assert.Equal(new[] { "comandosCMD" }, Directory.GetFileSystemEntries(folder).Select(Path.GetFileName).ToArray());
        Assert.True(File.Exists(Path.Combine(folder, "comandosCMD", "_FechamentoArquivos.bat")));
        Assert.True(File.Exists(Path.Combine(folder, "comandosCMD", "sub", "x.txt")));
        Assert.True(Directory.Exists(folder));   // a pasta da versao continua
        Assert.Equal(4, result.Files);            // zip, dll, txt e a.pas
        Assert.Equal(2, result.Folders);          // padrao_atualizado e dentro
    }

    [Fact]
    public void The_commands_folder_is_preserved_whatever_the_letter_case()
    {
        var folder = Path.Combine(_root, "379.1");
        Directory.CreateDirectory(Path.Combine(folder, "COMANDOSCMD"));
        File.WriteAllText(Path.Combine(folder, "COMANDOSCMD", "a.bat"), "x");
        File.WriteAllText(Path.Combine(folder, "lixo.txt"), "x");

        FolderCleaner.Clean(folder);

        Assert.True(File.Exists(Path.Combine(folder, "COMANDOSCMD", "a.bat")));
        Assert.False(File.Exists(Path.Combine(folder, "lixo.txt")));
    }

    [Fact]
    public void A_folder_that_only_looks_like_the_commands_folder_is_not_preserved()
    {
        var folder = Path.Combine(_root, "379.1");
        Directory.CreateDirectory(Path.Combine(folder, "comandosCMD_antigo"));
        File.WriteAllText(Path.Combine(folder, "comandosCMD_antigo", "a.bat"), "x");

        FolderCleaner.Clean(folder);

        Assert.False(Directory.Exists(Path.Combine(folder, "comandosCMD_antigo")));
    }

    [Fact]
    public void Read_only_files_are_removed_too()
    {
        var folder = MakeVersion();
        var locked = Path.Combine(folder, "padrao_atualizado", "dentro", "a.pas");
        File.SetAttributes(locked, FileAttributes.ReadOnly);

        var result = FolderCleaner.Clean(folder);

        Assert.Empty(result.Failures);
        Assert.False(Directory.Exists(Path.Combine(folder, "padrao_atualizado")));
    }

    [Fact]
    public void The_project_lock_file_survives_so_the_cleaning_stays_protected()
    {
        var folder = MakeVersion();
        using (new ProjectLock(folder, "Limpeza").Acquire())
        {
            FolderCleaner.Clean(folder);
            Assert.True(File.Exists(ProjectLock.PathFor(folder)));
        }
        Assert.False(File.Exists(ProjectLock.PathFor(folder)));   // solta no fim
    }

    [Fact]
    public void A_file_in_use_is_reported_and_the_rest_is_still_cleaned()
    {
        var folder = MakeVersion();
        using var held = new FileStream(Path.Combine(folder, "lib.dll"), FileMode.Open, FileAccess.Read, FileShare.None);

        var result = FolderCleaner.Clean(folder);

        var failure = Assert.Single(result.Failures);
        Assert.Contains("lib.dll", failure);
        Assert.True(File.Exists(Path.Combine(folder, "lib.dll")));
        Assert.False(File.Exists(Path.Combine(folder, "autcom.zip")));
        Assert.True(Directory.Exists(Path.Combine(folder, "comandosCMD")));
    }

    // ------------------------------------------------------------------ plano e deteccao

    [Fact]
    public void The_plan_counts_what_would_go_without_touching_anything()
    {
        var folder = MakeVersion();

        var plan = FolderCleaner.Plan(folder);

        Assert.Equal(4, plan.Files);
        Assert.Equal(2, plan.Folders);
        Assert.Equal(2048 + 1024 + 2 + 10, plan.Bytes);
        Assert.False(plan.IsEmpty);
        Assert.True(File.Exists(Path.Combine(folder, "autcom.zip")));
    }

    [Fact]
    public void A_folder_with_only_the_commands_folder_has_nothing_to_clean()
    {
        var folder = MakeVersion();
        FolderCleaner.Clean(folder);

        Assert.True(FolderCleaner.Plan(folder).IsEmpty);
        Assert.False(FolderCleaner.HasRemovable(folder));
    }

    [Fact]
    public void HasRemovable_sees_a_file_or_a_folder_next_to_the_commands_folder()
    {
        var folder = MakeVersion();
        Assert.True(FolderCleaner.HasRemovable(folder));
        FolderCleaner.Clean(folder);
        Directory.CreateDirectory(Path.Combine(folder, "sobrou"));
        Assert.True(FolderCleaner.HasRemovable(folder));
    }

    // ------------------------------------------------------------------ seguranca do caminho

    [Fact]
    public void Only_a_direct_child_of_the_generation_root_can_be_cleaned()
    {
        var folder = MakeVersion();
        Assert.Null(FolderCleaner.BlockReason(_root, folder));
        Assert.Null(FolderCleaner.BlockReason(_root + "\\", folder));                       // raiz com barra no fim
        Assert.Null(FolderCleaner.BlockReason(_root.ToUpperInvariant(), folder));           // maiusculas
    }

    [Fact]
    public void The_root_itself_a_deeper_folder_and_other_places_are_refused()
    {
        var folder = MakeVersion();
        var deeper = Path.Combine(folder, "padrao_atualizado");
        var outside = Path.Combine(Path.GetTempPath(), "msvn-outside-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outside);
        try
        {
            Assert.NotNull(FolderCleaner.BlockReason(_root, _root));                         // a propria raiz
            Assert.NotNull(FolderCleaner.BlockReason(_root, deeper));                        // neta da raiz
            Assert.NotNull(FolderCleaner.BlockReason(_root, outside));                       // fora da raiz
            Assert.NotNull(FolderCleaner.BlockReason(_root, Path.Combine(folder, "..", "..")));   // sobe com ..
            Assert.NotNull(FolderCleaner.BlockReason(Path.GetPathRoot(_root)!, _root));      // raiz de unidade como "raiz de geracao"
        }
        finally { Directory.Delete(outside, true); }
    }

    [Fact]
    public void Missing_settings_or_folder_are_refused_with_a_reason()
    {
        var folder = MakeVersion();
        Assert.Contains("raiz", FolderCleaner.BlockReason("", folder));
        Assert.Contains("raiz", FolderCleaner.BlockReason("   ", folder));
        Assert.NotNull(FolderCleaner.BlockReason(_root, ""));
        Assert.Contains("não encontrada", FolderCleaner.BlockReason(_root, Path.Combine(_root, "nao-existe")));
    }

    [Fact]
    public void A_folder_junction_is_removed_without_touching_what_it_points_to()
    {
        var folder = MakeVersion();
        var outside = Path.Combine(Path.GetTempPath(), "msvn-target-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "precioso.txt"), "nao apagar");
        var link = Path.Combine(folder, "atalho");
        try
        {
            try { Directory.CreateSymbolicLink(link, outside); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { return; }   // sem permissao para criar o link: nada a provar

            FolderCleaner.Clean(folder);

            Assert.False(Directory.Exists(link));
            Assert.True(File.Exists(Path.Combine(outside, "precioso.txt")));
        }
        finally { Directory.Delete(outside, true); }
    }
}
