# DdlMonitor

Console .NET 10 que descobre **em quais versões do SVN um req foi commitado**, confere no **banco modelo** de cada versão se os objetos do script DDL já existem e **avisa onde o script ainda precisa ser aplicado**.

Só lê: `svn log` e `SELECT` em `information_schema` (sessão `READ ONLY`). **Nunca executa DDL nem altera dados.**

## Configurar

1. Copie `appsettings.example.json` para `appsettings.json` (fica na pasta de onde o programa roda; não é versionado).
2. Ajuste `Svn.Folders` (pastas das versões monitoradas), `VersionMap` e `Mysql`.
3. Senhas **só por variável de ambiente** (nunca no arquivo):

| Variável | Para quê |
|---|---|
| `DDLMONITOR_Mysql__Password` | MySQL dos bancos modelo (usuário em `Mysql.User`) |
| `DDLMONITOR_Diario__Password` | Diário (só se `Diario.Enabled=true`) |
| `DDLMONITOR_Svn__Password` | SVN (só se `Svn.Username` for usado) |
| `DDLMONITOR_Smtp__Password` | SMTP (só se `Smtp.Enabled=true`) |

Qualquer chave também pode ser sobrescrita assim: `DDLMONITOR_Mysql__Host=...`.

**VersionMap**: o banco é escolhido pelo **prefixo da versão**, por segmentos, e o prefixo mais longo vence. A build final da pasta (`.461`, `.196`, `.76`, `.21`) não conta, e `02` vale o mesmo que `2`. Ex.: `379.48.2.30.74.150.100.21` casa com `...74.150.100`, não com `...74.150`. Pasta sem prefixo correspondente gera um aviso e não é conferida.

**Primeira execução**: sem `state.json`, busca commits a partir de `StartDate` (AAAA-MM-DD) ou, se vazio, dos últimos `DefaultLookbackDays` (30).

## Cadastrar um script

O DDL fica no Diário (aba "Scripts DDL da Alteração"), não no SVN.

```
DdlMonitor novo 474378 "Tabela TCOCMD"     # cria scripts/474378.sql a partir de _modelo.sql
```

Cole o DDL no arquivo e salve. Regras (também em `scripts/LEIA-ME.txt`):

- `<req>.sql`; com mais de um script, `<req>_<sufixo>.sql` (ex.: `474378_02.sql`). Todos do mesmo req são lidos juntos, em ordem alfabética.
- Arquivos que começam com `_` são ignorados.
- UTF-8 ou Latin1 (detectado sozinho).
- Não mova nem apague: aplicado/pendente é recalculado a cada execução, pelo banco.
- Arquivo vazio, sem nenhum comando reconhecível ou com nome fora da convenção gera **aviso** no relatório, sem interromper o resto.

Com `Diario.Enabled=true`, req sem arquivo em `scripts/` é lido direto do Diário (só `SELECT`): o DDL do dicionário (`scrger`/`scrcam`) mais os scripts livres antes e depois do DDL (`movalt.ALT_SCRIPT`/`ALT_SCRAPO`, que precisam de `SELECT` em `movalt`; sem ele só o DDL do dicionário é conferido e há um aviso). A pasta tem prioridade.

## Rodar

```
DdlMonitor                 # confere os commits novos e gera o relatório
DdlMonitor --tudo          # reavisa tudo o que ainda está em acompanhamento
DdlMonitor reqs [AAAA-MM-DD]   # só lista reqs/versão/banco/script (não confere, não grava estado)
```

Código de saída: **0** sem pendências novas, **1** há pendências, **2** erro de execução (SVN, MySQL, configuração; tem precedência).

Cada objeto do script vira uma linha **Aplicado**, **Pendente** ou **Não verificável**:

| Comando | Como é conferido |
|---|---|
| `CREATE TABLE` | tabela existe |
| `ADD [COLUMN]` (simples, `ADD (...)`, vários `ADD`) | coluna existe (`AFTER` e `DEFAULT` ignorados) |
| `ADD [UNIQUE] INDEX/KEY`, `CREATE [UNIQUE] INDEX` | índice existe com as mesmas colunas (e UNIQUE, se pedido) |
| `MODIFY` / `CHANGE` | tipo atual bate com o esperado (largura de inteiro, ex. `int(11)`, é ignorada) |
| qualquer outro (INSERT, UPDATE, DROP, PK, FK, procedures) | **Não verificável**: lista para conferência manual, nunca presume aplicado |

Não usa `LOGSCR`, `EXEC_LOG_DDL`, `ATULOG` nem `ATUHIS`.

### Quando avisa

O estado fica em `state.json` (última revisão por pasta e os reqs em acompanhamento). Rodar de novo sem novidades **não gera aviso nem relatório** ("Sem novidades."). Um req volta a ser avisado quando:

- entra um commit novo do mesmo req na pasta;
- o resultado muda (por exemplo, o script foi aplicado só em parte);
- um req que estava **sem script cadastrado** ganha o arquivo.

Quando tudo está aplicado, o req sai do acompanhamento sem aviso. Se o `state.json` estiver corrompido o programa para com erro (apague o arquivo para recomeçar; isso reavisa tudo).

### Saída

Console e `reports/AAAA-MM-DD_HHmm.txt` e `.csv` (`;`, UTF-8 com BOM, abre no Excel). Colunas: Req, Versão, Banco modelo, Objeto, Tipo, Situação, Revisão, Autor, Data, Detalhe. Seções do `.txt`: avisos, reqs sem script cadastrado, não verificável, avisos de configuração/scripts, erros, detalhe.

```
REQ 474378 saiu nas versoes 379.48.2.30.74.150.100.21 e 379.48.2.30.74.150.45.76. Aplicar em: BANCO_AUTCOM_379_48_02_30_74_150_100 (faltam: TCOCMD, DEL_TCOCMD, IDX_TCOCMD_02); ...
```

E-mail por SMTP é opcional e vem desligado (`Smtp.Enabled`); falha no envio só avisa no console.

## Agendar (Windows)

Agendador de Tarefas, ação "Iniciar um programa":

- Programa: `dotnet` com argumentos `DdlMonitor.dll` (ou o `.exe` publicado com `dotnet publish -c Release`).
- **Iniciar em**: a pasta com `appsettings.json`, `scripts/`, `state.json` e `reports/`.
- Defina as variáveis `DDLMONITOR_...` na conta que executa a tarefa.
- `svn.exe` precisa estar no PATH dessa conta (ou use `Svn.Executable`).

## Dentro do Monitor SVN

O mesmo código (`DdlMonitor.Core`) roda dentro do Monitor SVN a cada varredura, usando as pastas do SVN, o MySQL e o Diário que o app já tem configurados. Nesse modo o banco modelo é achado pelo nome da versão (sem `VersionMap`) e os arquivos ficam em `%APPDATA%\MonitorSVN\DdlMonitor\`. Veja o README do Monitor SVN. O `DdlMonitor.exe` avulso continua existindo para rodar agendado num servidor.

**Pasta acima das versões:** em `Svn.Folders` pode entrar tanto a pasta de uma versão (`...379.48.2.30.72.461`) quanto uma pasta que contém várias (`...379.48.02.30.FECHADAS`); neste caso o req é associado às subpastas de versão que o commit alterou (cópias de pasta inteira não contam).

**Sem VersionMap:** se a versão não casa com nenhum prefixo do `VersionMap`, vale a convenção `BANCO_AUTCOM_<versão>`, primeiro com o nome inteiro da pasta e depois sem a última parte (a build), quando o banco existe no servidor (modo Monitor SVN).

**Falha da fonte:** se o Diário não responde para um req, ele não é tratado como "sem script": fica em acompanhamento e só gera aviso (com o motivo) depois de `SourceFailureTolerance` (3) varreduras seguidas falhando.

**Ignorar e explicar:** no app, menu Consultas → Conferência de DDL. Na linha de comando: `DdlMonitor explicar <req>` (mostra commits, DDL por versão, banco e objetos pendentes, sem gravar nada), `ignorar <req> [pasta] [motivo]`, `designorar <req> [pasta]` e `ignorados`. Req ignorado não é conferido nem avisado (lista `Ignored` no `state.json`). Mazza: os nomes `MAZZA` e `MAZA` são aceitos (banco e DDL do Diário).

**DDL por versão:** o Diário guarda o DDL por versão do DDL (`SCR_VERSAO`, ex.: `379.48.02.30`). Cada pasta só confere o DDL da sua linha: `379.48.2.30.*` → `379.48.02.30`; `379.48.2.40.*` → `379.48.02.40`; pasta de cliente → a linha mais `48.02.40.<CLIENTE>`. Req sem DDL para a linha da pasta não é cobrado nela. Arquivos da pasta `scripts/` e scripts livres valem para todas as pastas.

**Req sem DDL:** quando o Diário responde que o req não tem DDL, ele não entra em "sem script cadastrado": fica em silêncio por `NoDdlGraceDays` (14) e sai da lista.

## Estrutura

```
src/DdlMonitor.Core/   biblioteca (usada pelo exe e pelo Monitor SVN)
  Configuration/  opções (appsettings + variáveis de ambiente)
  Svn/            svn.exe via Process, parser do --xml, extração do req
  Scripts/        IDdlSource: pasta, Diário, composição; pasta scripts/ e modelo
  Parsing/        SqlSplitter e DdlParser (comandos -> objetos)
  Database/       ISchemaInspector (information_schema) e mapeamento versão -> banco
  Analysis/       ObjectClassifier e MonitorRunner (orquestração)
  State/          state.json
  Reporting/      texto, CSV, gravação e SMTP
src/DdlMonitor/        console (Program.cs): comandos rodar, novo e reqs
tests/DdlMonitor.Tests/   xUnit (parser, classificador, runner com SVN/banco/estado falsos)
scripts/                  LEIA-ME.txt, _modelo.sql, 474378.sql (exemplo)
```

Testes: `dotnet test` na pasta `DdlMonitor/`.
