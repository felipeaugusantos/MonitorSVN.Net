using System.Globalization;
using System.Net;
using System.Net.Mail;
using System.Text;
using DdlMonitor.Analysis;
using DdlMonitor.Configuration;

namespace DdlMonitor.Reporting;

public static class ReportFormatter
{
    public static string JoinPt(IReadOnlyList<string> items) => items.Count switch
    {
        0 => "",
        1 => items[0],
        _ => string.Join(", ", items.Take(items.Count - 1)) + " e " + items[^1],
    };

    /// <summary>Frases de aviso, uma por req: "REQ n saiu nas versoes ... Aplicar em: BANCO (faltam: ...)".</summary>
    public static IReadOnlyList<string> Notices(RunResult r) =>
        r.Rows.Where(x => x.Result.Status == ObjectStatus.Pending)
            .GroupBy(x => x.Req).OrderBy(g => g.Key)
            .Select(g =>
            {
                var versions = g.Select(x => x.Version).Distinct().ToList();
                var banks = g.GroupBy(x => x.Database, StringComparer.OrdinalIgnoreCase)
                    .Select(b => $"{b.Key} (faltam: {string.Join(", ", b.Select(x => x.Result.ShortName).Distinct())})");
                var word = versions.Count == 1 ? "na versao" : "nas versoes";
                var status = g.Select(x => x.AlterationStatus).FirstOrDefault(s => !string.IsNullOrEmpty(s));
                var note = status is null ? "" : $" Atencao: a alteracao no Diario esta {status}; o DDL pode mudar.";
                return $"REQ {g.Key} saiu {word} {JoinPt(versions)}. Aplicar em: {string.Join("; ", banks)}.{note}";
            }).ToList();

    public static string ToText(RunResult r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"DdlMonitor - {r.At:yyyy-MM-dd HH:mm}");
        var notices = Notices(r);
        if (notices.Count > 0)
        {
            sb.AppendLine().AppendLine($"== AVISOS: SCRIPT A APLICAR ({notices.Count}) ==");
            foreach (var n in notices) sb.AppendLine(n);
        }
        if (r.NoScript.Count > 0)
        {
            sb.AppendLine().AppendLine($"== REQS SEM SCRIPT CADASTRADO ({r.NoScript.Count}) ==");
            foreach (var n in r.NoScript)
                sb.AppendLine($"Req {n.Req} (versoes: {string.Join(", ", n.Versions)}; r{n.Revision}, {n.Author}) - cole o DDL do Diario em scripts/{n.Req}.sql");
        }
        var manual = r.Rows.Where(x => x.Result.Status == ObjectStatus.NotVerifiable).ToList();
        if (manual.Count > 0)
        {
            sb.AppendLine().AppendLine($"== NAO VERIFICAVEL: CONFERIR MANUALMENTE ({manual.Count}) ==");
            foreach (var x in manual.OrderBy(x => x.Req).ThenBy(x => x.Version))
                sb.AppendLine($"Req {x.Req} / {x.Version}: {x.Result.DisplayName}  [{x.Result.Detail}]");
        }
        if (r.Warnings.Count > 0)
        {
            sb.AppendLine().AppendLine($"== AVISOS DE CONFIGURACAO/SCRIPTS ({r.Warnings.Count}) ==");
            foreach (var w in r.Warnings) sb.AppendLine(w);
        }
        if (r.Errors.Count > 0)
        {
            sb.AppendLine().AppendLine($"== ERROS DE EXECUCAO ({r.Errors.Count}) ==");
            foreach (var e in r.Errors) sb.AppendLine(e);
        }
        if (r.Rows.Count > 0)
        {
            sb.AppendLine().AppendLine("== DETALHE ==");
            foreach (var x in r.Rows.OrderBy(x => x.Req).ThenBy(x => x.Version, StringComparer.OrdinalIgnoreCase))
            {
                var detail = x.Result.Detail.Length > 0 ? $"  [{x.Result.Detail}]" : "";
                sb.AppendLine($"Req {x.Req} | {x.Version} | {x.Database} | {x.Result.TypeName} {x.Result.DisplayName} | {Status(x.Result.Status)} | r{x.Revision} {x.Author}{detail}");
            }
        }
        return sb.ToString();
    }

    public static string Status(ObjectStatus s) => s switch
    {
        ObjectStatus.Applied => "Aplicado",
        ObjectStatus.Pending => "Pendente",
        _ => "Nao verificavel",
    };

    /// <summary>CSV com ';' (abre direto no Excel pt-BR). Colunas: Req;Versao;Banco modelo;Objeto;Tipo;Situacao;Revisao;Autor;Data;Detalhe.</summary>
    public static string ToCsv(RunResult r)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Req;Versao;Banco modelo;Objeto;Tipo;Situacao;Revisao;Autor;Data;Detalhe");
        foreach (var x in r.Rows.OrderBy(x => x.Req).ThenBy(x => x.Version, StringComparer.OrdinalIgnoreCase))
            sb.AppendLine(string.Join(";", new[]
            {
                x.Req.ToString(CultureInfo.InvariantCulture), x.Version, x.Database, x.Result.DisplayName, x.Result.TypeName,
                Status(x.Result.Status), x.Revision.ToString(CultureInfo.InvariantCulture), x.Author,
                x.Date == default ? "" : x.Date.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), x.Result.Detail,
            }.Select(Csv)));
        foreach (var n in r.NoScript)
            sb.AppendLine(string.Join(";", new[]
            {
                n.Req.ToString(CultureInfo.InvariantCulture), string.Join(" / ", n.Versions), "", "", "Req", "Sem script cadastrado",
                n.Revision.ToString(CultureInfo.InvariantCulture), n.Author, "", $"cole o DDL em scripts/{n.Req}.sql",
            }.Select(Csv)));
        return sb.ToString();
    }

    private static string Csv(string s)
    {
        s = s.Replace("\r", " ").Replace("\n", " ");
        // evita que o Excel trate o campo como formula
        if (s.Length > 0 && s[0] is '=' or '+' or '@') s = "'" + s;
        return s.Contains(';') || s.Contains('"') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }
}

public static class ReportWriter
{
    /// <summary>Grava reports/AAAA-MM-DD_HHmm.txt e .csv (UTF-8 com BOM, para o Excel). Devolve os caminhos.</summary>
    public static (string Txt, string Csv) Write(string folder, RunResult r)
    {
        Directory.CreateDirectory(folder);
        var stem = Path.Combine(folder, r.At.ToString("yyyy-MM-dd_HHmm", CultureInfo.InvariantCulture));
        var enc = new UTF8Encoding(true);
        File.WriteAllText(stem + ".txt", ReportFormatter.ToText(r), enc);
        File.WriteAllText(stem + ".csv", ReportFormatter.ToCsv(r), enc);
        ScriptFileWriter.Write(ScriptFileWriter.FolderFor(stem + ".txt"), r);
        return (stem + ".txt", stem + ".csv");
    }
}

/// <summary>
/// Gera, por banco modelo, um arquivo .sql com os comandos DDL PENDENTES, para rodar no Workbench (manual). O DdlMonitor nunca executa
/// o arquivo. Cada req fica entre marcadores "-- >>> REQ n" / "-- <<< REQ n", para um executor futuro (com acompanhamento) poder
/// ler bloco a bloco.
/// </summary>
public static class ScriptFileWriter
{
    /// <summary>Pasta dos scripts de um relatorio: ".../2026-12-24_1139.txt" -> ".../2026-12-24_1139_scripts".</summary>
    public static string FolderFor(string reportPath) => Path.ChangeExtension(reportPath, null) + "_scripts";

    /// <summary>Banco -> conteudo do .sql; so bancos com pendencia.</summary>
    public static Dictionary<string, string> Build(RunResult r)
    {
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var db in r.Rows.Where(x => x.Result.Status == ObjectStatus.Pending && x.Database.Length > 0)
                     .Select(x => x.Database).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            var nl = Environment.NewLine;
            var sb = new StringBuilder();
            sb.Append($"-- DdlMonitor - scripts pendentes - gerado em {r.At:yyyy-MM-dd HH:mm}{nl}");
            sb.Append($"-- Banco modelo: {db}{nl}");
            sb.Append($"-- ATENCAO: arquivo gerado automaticamente. Revise antes de rodar no Workbench; o DdlMonitor nunca o executa.{nl}");
            sb.Append($"-- Um comando pode ter partes ja aplicadas: confira o resultado de cada bloco.{nl}{nl}");
            sb.Append($"USE `{db.Replace("`", "")}`;{nl}");

            // ordem do commit (revisao): se um req depende de outro, o mais antigo roda antes; empate pelo numero do req
            foreach (var req in r.Rows.Where(x => x.Database.Equals(db, StringComparison.OrdinalIgnoreCase) && x.Result.Status != ObjectStatus.Applied)
                         .GroupBy(x => x.Req).OrderBy(g => g.Min(x => x.Revision)).ThenBy(g => g.Key))
            {
                var first = req.First();
                sb.Append($"{nl}-- >>> REQ {req.Key} | versao {string.Join(", ", req.Select(x => x.Version).Distinct())} | r{first.Revision} {first.Author}");
                if (first.Date != default) sb.Append($" | {first.Date:yyyy-MM-dd HH:mm}");
                sb.Append(nl);
                foreach (var x in req.Where(x => x.Result.Status == ObjectStatus.Pending))
                    sb.Append($"-- Pendente: {x.Result.TypeName} {x.Result.DisplayName} ({x.Result.Detail}){nl}");
                if (first.AlterationStatus is { Length: > 0 } st)
                    sb.Append($"-- Atencao: a alteracao no Diario esta {st}; o DDL pode mudar.{nl}");

                // na ordem do script do req (antes do DDL, DDL, depois do DDL); o que o monitor nao consegue conferir vai comentado
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var x in req)
                {
                    var cmd = (x.Result.Object.Command ?? x.Result.Object.Source).Trim();
                    if (cmd.Length == 0 || !seen.Add(cmd)) continue;
                    var text = cmd.EndsWith(';') ? cmd : cmd + ";";
                    if (x.Result.Status == ObjectStatus.Pending) sb.Append(text).Append(nl);
                    else
                    {
                        sb.Append($"-- CONFERIR A MAO (o monitor nao verifica este comando; descomente so se ainda nao foi rodado):{nl}");
                        foreach (var line in text.Split('\n')) sb.Append("-- ").Append(line.TrimEnd('\r')).Append(nl);
                    }
                }
                sb.Append($"-- <<< REQ {req.Key}{nl}");
            }
            files[db] = sb.ToString();
        }
        return files;
    }

    /// <summary>Grava um .sql por banco na pasta (criada so se houver pendencia). Devolve os caminhos gravados.</summary>
    public static List<string> Write(string folder, RunResult r)
    {
        var files = Build(r);
        var written = new List<string>();
        if (files.Count == 0) return written;
        Directory.CreateDirectory(folder);
        foreach (var (db, text) in files)
        {
            var name = new string(db.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray());
            var path = Path.Combine(folder, name + ".sql");
            File.WriteAllText(path, text, new UTF8Encoding(false));
            written.Add(path);
        }
        return written;
    }
}

/// <summary>Envio opcional (desligado por padrao). Falha de envio nao derruba a execucao: vira aviso no console.</summary>
public static class SmtpNotifier
{
    public static MailMessage BuildMessage(SmtpOptions o, RunResult r)
    {
        var subject = r.HasPending ? $"DdlMonitor: {ReportFormatter.Notices(r).Count} req(s) com script a aplicar" : "DdlMonitor: relatorio";
        var msg = new MailMessage { From = new MailAddress(o.From), Subject = subject, Body = ReportFormatter.ToText(r), BodyEncoding = Encoding.UTF8, SubjectEncoding = Encoding.UTF8 };
        foreach (var to in o.To.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            msg.To.Add(to);
        return msg;
    }

    public static async Task SendAsync(SmtpOptions o, RunResult r, CancellationToken ct)
    {
        using var msg = BuildMessage(o, r);
        using var client = new SmtpClient(o.Host, o.Port) { EnableSsl = o.UseSsl };
        if (!string.IsNullOrWhiteSpace(o.User)) client.Credentials = new NetworkCredential(o.User, o.Password);
        await client.SendMailAsync(msg, ct);
    }
}
