namespace DdlMonitor.Parsing;

public enum ObjectKind
{
    Table,
    Column,
    Index,
    ModifyColumn,
    Unverifiable,
}

/// <summary>Objeto criado/alterado por um comando do script. Nomes sempre em MAIUSCULAS.</summary>
/// <param name="Table">Tabela do objeto (vazia em comandos nao verificaveis sem tabela).</param>
/// <param name="Name">Coluna, indice ou tabela (para Kind=Table repete a tabela).</param>
/// <param name="OldName">So em CHANGE: nome antigo da coluna.</param>
/// <param name="Columns">So em indice: colunas na ordem.</param>
/// <param name="Type">So em coluna/MODIFY/CHANGE: tipo normalizado (ex.: decimal(12,4), varchar(90)).</param>
/// <param name="Source">Texto do comando (ou do trecho) que originou o objeto.</param>
/// <param name="Command">Comando completo do script de onde o objeto saiu (um ALTER com varias clausulas repete o mesmo); usado para gerar o .sql de pendencias.</param>
/// <param name="Reason">So em Unverifiable: por que nao da para verificar.</param>
public sealed record DdlObject(
    ObjectKind Kind,
    string Table,
    string Name,
    string Source,
    string? OldName = null,
    IReadOnlyList<string>? Columns = null,
    bool Unique = false,
    string? Type = null,
    string? Reason = null,
    string? Command = null);
