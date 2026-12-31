# Monitor SVN

Acompanha os commits do SVN, dispara a geração das versões no Jenkins e cuida do que vem depois: **fechamento**
(compactação dos arquivos pelo BAT) e **cópia** da versão para a rede, tanto **Local** quanto **Cloud**.

Reescrita do Monitor SVN (Delphi) em C# + WPF, que também incorporou as funções de fechamento e cópia do
VarreduraSistema (Python). Os dois sistemas continuam compatíveis entre si (veja [Convivência com o VarreduraSistema](#convivência-com-o-varredurasistema)).

- [Primeira configuração](#primeira-configuração)
- [Uso diário](#uso-diário)
  - [Consulta SVN](#consulta-svn)
  - [Scripts a rodar](#scripts-a-rodar)
- [Fechar uma versão](#fechar-uma-versão)
- [Copiar uma versão](#copiar-uma-versão)
- [Limpar uma versão](#limpar-uma-versão)
- [Fechamento automático](#fechamento-automático)
- [Vários operadores no mesmo servidor](#vários-operadores-no-mesmo-servidor)
- [Avisos, Modelos e Resumo](#avisos-modelos-e-resumo)
- [Problemas comuns](#problemas-comuns)
- [Onde ficam os dados e os logs](#onde-ficam-os-dados-e-os-logs)
- [Para quem desenvolve](#para-quem-desenvolve)

---

## Primeira configuração

Faça uma vez por operador (cada usuário do Windows tem a sua própria configuração).

**Requisitos:** `svn.exe` no PATH (ou o caminho completo em `SvnExecutable` no `settings.json`) e o Jenkins acessível,
com usuário e **senha**. Não precisa instalar .NET nem Java.

1. Copie o `MonitorSVN.exe` para o computador (ou servidor) e abra. É um arquivo único, sem instalador.
2. No painel **Monitorar** (à esquerda), preencha:

   | Seção | Campo | O que colocar |
   |---|---|---|
   | REPOSITÓRIO | URL do SVN | O endereço do repositório. |
   | REPOSITÓRIO | Lista de diretórios | Os diretórios monitorados. Use o botão verde **+** para incluir e o vermelho para remover. |
   | JENKINS | URL raiz do Jenkins | Endereço do Jenkins. |
   | JENKINS | URL de disparo do build | Modelo da URL de disparo (já vem preenchido). |
   | JENKINS | Usuário / Senha ou token de API | Suas credenciais. Versões novas do Jenkins recusam a senha em chamadas de API e pedem um **token** (no Jenkins: seu usuário → Configurar → Token de API); nesse caso cole o token no campo da senha. Marque **Lembrar** para guardar a senha, protegida pelo Windows (só o seu usuário consegue ler). |
   | GERAÇÃO | Pasta raiz de geração | A pasta onde as versões são geradas e fechadas, por exemplo `C:\VERSOES_FECHADAS`. É a mesma pasta em que o Jenkins escreve e onde roda o fechamento. |
   | GERAÇÃO | Verificar o SVN a cada | De quantos em quantos minutos (de 5 a 1440; padrão 60). Alinhado ao relógio: 60 = toda hora cheia, 15 = :00, :15, :30 e :45. Vale na hora. |
   | GERAÇÃO | Avisar se um build passar de | Minutos em andamento a partir dos quais o app avisa que está demorando. |
   | GERAÇÃO | Pasta de controle (vários operadores) | Opcional. Pasta de rede compartilhada entre os operadores. Veja [Vários operadores](#vários-operadores-no-mesmo-servidor). |
   | GERAÇÃO | Destinos de cópia extras | Opcional. Outras pastas de rede onde a cópia procura a pasta da versão, além das duas padrão. |
   | GERAÇÃO | Fechar a versão automaticamente ao gerar | Opcional. Veja [Fechamento automático](#fechamento-automático). |
   | — | Ignorar commits de | Usuários cujos commits não devem gerar versão (por exemplo, o usuário do próprio Jenkins). |

3. As configurações são salvas sozinhas. Clique em **Forçar monitoramento** para fazer a primeira verificação.
4. Se vai usar o app em mais de um operador, siga também [Vários operadores no mesmo servidor](#vários-operadores-no-mesmo-servidor).

> O botão com a lua/sol, no topo, alterna entre o tema claro e o escuro.

---

## Uso diário

### O ciclo de uma versão

```
commit no SVN  →  Pendente  →  Em andamento (build no Jenkins)  →  Gerado  →  Fechamento  →  Cópia
                                                              ↘  Erro
```

1. **Monitoramento.** O app consulta o SVN no intervalo configurado (padrão: a cada hora cheia), ou na hora, em **Forçar monitoramento**. Cada versão
   tocada (a primeira pasta abaixo do diretório monitorado) vira uma linha na tabela *Últimos monitoramentos*.
   - A consulta parte da **última revisão lida de cada diretório**, então o que foi commitado com o app fechado (por
     exemplo, no fim de semana) aparece na próxima varredura. Sem revisão guardada (primeira vez), parte do dia da
     última varredura. Só commits dos **últimos 7 dias** geram build.
   - Commit que apenas **apaga a pasta de uma versão** não gera build. Apagar arquivos dentro dela gera.
   - Pasta de versão são números separados por ponto, com sufixo opcional de 1 a 3 letras (`379.48.2.30.74.150.100.C`)
     ou `_NOME` (`..._VALPEMEC`). Cada cópia `.C` é uma versão própria, com o mesmo nome do job no Jenkins.
   - Se o diretório monitorado é um projeto único, sem pastas de versão (por exemplo `/Plugin-Reforma/`), o próprio
     diretório vira a versão.
2. **Geração.** O app cria o job no Jenkins a partir do modelo (se ainda não existir) e dispara o build. Se a mesma
   versão teve vários commits no dia, só o mais novo gera build, e os mais antigos ficam como **Ignorado**.
   Se um build antigo da mesma versão ainda está rodando, ele é abortado e o mais novo começa.
   Se o Jenkins não responde (sem conexão ou tempo esgotado), o primeiro disparo que falha interrompe os demais: eles
   ficam **Pendentes**. A cada 2 minutos o app tenta de novo, esperando 2, 4, 8, 16 e até 30 minutos depois de cada
   falha, sem aguardar a próxima verificação. Basta o Jenkins voltar.
3. **Resultado.** A cada 2 minutos o app procura `concluido.txt` (vira **Gerado**) ou `erro.txt` (vira **Erro**, com
   o trecho do erro e o provável responsável) na pasta da versão ou na variante `<versão>_DESENV`. Em seguida
   pergunta ao **Jenkins** o que aconteceu com o build disparado, o que cobre o que os arquivos não mostram:
   - **na fila:** o motivo aparece ao passar o mouse no status (*Na fila do Jenkins: …*) e some quando o build começa;
   - **cancelado na fila:** vira **Erro** na hora;
   - **terminou como FAILURE, ABORTED etc. sem `erro.txt`:** vira **Erro** (*Jenkins: build #N terminou como …*),
     depois de duas consultas seguidas, para dar tempo de o arquivo aparecer. O app lê só o fim do console do build
     e acrescenta o motivo (a primeira linha `Fatal`, senão a última linha de erro). Assim o aviso, o provável
     responsável e o evento da Varredura já saem com o motivo. Se o console não puder ser lido, vale só a frase acima;
   - **terminou com sucesso, mas sem `concluido.txt`:** continua **Em andamento**, com a explicação no status. O
     arquivo pode vir de outra etapa.

   O arquivo de resultado sempre tem prioridade. Linhas já em andamento de antes dessa consulta existir (sem item na
   fila registrado) só dependem dos arquivos.
4. **Depois de Gerado**, a versão é fechada e copiada. Veja as duas próximas seções.

### Status

| Status | Significado |
|---|---|
| Pendente | Commit detectado, build ainda não disparado. |
| Em andamento | Build disparado no Jenkins (na fila ou rodando). |
| Gerado | Build concluído com sucesso. Já pode ser fechado e copiado. |
| Erro | Build com erro (pelo `erro.txt` ou pelo resultado do Jenkins). Passe o mouse no status para ver o detalhe e o provável responsável. |
| Ignorado | Existe um commit mais novo da mesma versão. |

Uma linha **amarela** indica que o último fechamento gerou **menos ZIPs** do que essa pasta já gerou. Veja
[Fechar uma versão](#fechar-uma-versão).

### Encontrar e organizar

- **Commit feito em**: filtra a tabela por dia (o padrão é hoje).
- **Buscar**: procura por revisão (por exemplo, `507109` ou `r507109`), autor ou versão, em **todos** os dias.
- O botão com a seta em cada linha expande ou recolhe os outros commits da mesma versão.

### Consulta SVN

Menu **Consultas → Consulta SVN** (barra de menu no topo da janela). Procura commits **direto no SVN**, ao vivo, nos
diretórios configurados, sem depender do histórico do app (que só guarda o que o monitor já viu).

A tela abre **sem bloquear a janela principal** (tem botão próprio na barra de tarefas) e só abre uma por vez: clicar
de novo no menu traz a já aberta para a frente. Ao fechar a principal com ela aberta, o app pergunta se fecha tudo.

- **Revisão ou texto.** Um número (`507109` ou `r507109`) mostra exatamente aquela revisão. Qualquer outro texto
  procura na **mensagem do commit, no autor e nos caminhos**. Vazio lista os commits mais novos.
- **Operadores** no mesmo campo: `autor:felipe`, `versão:379.48`, `arquivo:.dpk`, `msg:ddl` (aspas para várias
  palavras: `msg:"novo frete"`) e `rev:510000-510500` (faixa de revisões, consultada do mais novo ao mais antigo).
  Cada operador vira um chip "autor: felipe ✕", e o ✕ tira o filtro e consulta de novo. O SVN recebe um só texto de
  busca (o livre, ou, na falta dele, o autor, a mensagem ou o arquivo); os demais operadores filtram o resultado.
- **Atalhos de busca:** **Hoje**, **Meus commits** (pergunta o seu usuário do SVN na primeira vez; botão direito troca),
  **Com erro no monitor** e **☆ Salvar busca**, que guarda o campo como favorito (chip ★; botão direito remove). O
  usuário e os favoritos ficam em `consulta-svn.json`, na pasta de dados do app (é o único arquivo que a janela grava).
- **Período**, em botões: até onde olhar para trás na busca por texto e na lista dos mais novos (7, 30, 90, 180 dias
  ou 1 ano) ou **Escolher…** (de / até, inclusive). Não vale para o número da revisão. **Diretórios ▾** restringe em
  quais diretórios configurados procurar. O campo vazio mostra uma dica com os operadores (`autor:` `versão:` `msg:` `arquivo:`).
- **Buscas recentes** em etiquetas abaixo das opções (só durante a sessão; "limpar histórico"). **Ctrl+V** com um número de revisão copiado consulta direto.
- **Durante a consulta** aparecem uma barra de progresso, o diretório em andamento ("Consultando 2 de 5…") e o tempo decorrido; **Cancelar** (ou **Esc**) interrompe.
  **Ctrl+L** foca a busca, **F5** consulta de novo; o **?** explica a janela.
- **Resumo.** "N commits" e uma frase ("42 commits de 6 autores em 5 versões, de 12/12 a 29/12 · 3 com erro no monitor · 5 fora do monitor") que acompanha os filtros, com pontos de atenção clicáveis, dentro de **Mais filtros** (autor mais ativo, versão mais tocada, erros, fora do monitor). Chips por versão (as 10 mais frequentes, com contagem): clicar num chip filtra a
  tabela, clicar de novo mostra tudo (o escolhido ganha ✓). **Filtrar nesta lista** (**Ctrl+F**) procura dentro do resultado (mensagem, autor, versão,
  revisão, arquivos) e destaca o trecho; há filtro por **autor** e **Limpar filtros**. O **gráfico de atividade**
  (commits por dia, ou por semana em períodos longos) filtra ao clicar numa barra. Os chips de versão e de situação, os atalhos e o gráfico ficam atrás de **Mais filtros ▾** (recolhido depois da primeira consulta; lembrado na sessão). Os chips **No monitor** (Com erro, Em andamento, Pendente, Gerado, Ignorado, Fora do monitor, com contagem) filtram pela situação na lista principal.
- **Tabela.** Revisão, data (hoje, ontem ou dd/MM), autor, versão em etiqueta (a mesma regra do monitoramento; vazia se
  o commit não tocou numa pasta de versão), **No monitor** (Erro, Em andamento, Pendente, Gerado, Ignorado ou
  *Fora do monitor*, com "· DDL!" se houver DDL pendente) e a mensagem em até 2 linhas. As colunas ordenam (a ordem fica lembrada na sessão), há a coluna **Arq.** (arquivos do commit), o dia de hoje fica em negrito e
  **Agrupar por dia / por versão** cria grupos recolhíveis. Dá para
  selecionar vários commits; **Copiar / exportar a lista ▾** copia revisões ou linhas e exporta CSV (só grava o arquivo escolhido).
- **Detalhe do commit** embaixo da tabela: mensagem completa e **arquivos alterados** (com a ação A, M ou D), lidos da
  própria consulta, com etiquetas A/M/D/R e busca por caminho. **Ver alterações** abre o
  `svn diff` do commit (só leitura, colorido, até 4.000 linhas na tela; **Copiar tudo** leva o diff inteiro).
  **Mais ▾ → Ver no monitor** seleciona a revisão na lista principal. **Por pasta** agrupa os arquivos; duplo clique (ou Enter)
  num arquivo abre só o diff dele. As setas **◀ ▶** ao lado do título (**Alt+←/→**) navegam entre os commits
  da mesma versão. Com **2 commits selecionados**, aparece **Alterações entre as 2**, que mostra o diff acumulado (`svn diff -r`, só
  leitura). O menu **Copiar ▾** (revisão, mensagem, linha de chat e arquivos do commit) gera a linha de chat "r514471 · versão · autor · hora ·
  mensagem". Um divisor entre a tabela e o detalhe se arrasta, e **Esconder detalhe** (**Ctrl+D**) lembra o estado na sessão.
- **Duplo clique na linha** abre as alterações do commit (como **Ver alterações**); **Ctrl+C** ou **Copiar ▾ → Copiar revisão** copia o número, e o rodapé confirma.
  **Mais ▾ → Abrir no Jenkins…** abre a página do job da versão do commit no navegador (se o commit tem mais de uma versão,
  pergunta qual; sem versão reconhecida, fica desabilitado). Não dispara build.
- Mostra no máximo os **200 commits mais novos**; se passar disso, o aviso logo abaixo da tabela oferece **Carregar mais** (500, depois 1.000) ou pede para afinar a busca.
- Se um diretório falhar (URL errada, sem acesso), aparece *Falhou em: …* e os demais continuam respondendo.
- A busca por texto usa o `svn log --search`, que exige o cliente `svn` na versão 1.8 ou mais nova.
- A consulta usa a URL e os diretórios que estão na tela, mesmo que ainda não tenham sido salvos.

### Scripts a rodar

Menu **Consultas → Scripts a rodar**. Varre os scripts `.sql` das pastas de versão e mostra o que há para rodar,
sem repetir o que aparece em mais de uma versão. Se você informar o MySQL do banco modelo, confere também o que **já
existe lá** e deixa só o que falta.

Como a Consulta SVN, abre **sem bloquear a janela principal**, uma por vez; fechar a principal com ela aberta pergunta
se fecha tudo e cancela a varredura em andamento. A leitura da estrutura do banco usa consultas simples ao
`information_schema` (tempo de até 10 minutos cada); se uma falhar, o aviso diz qual.

**Fluxo guiado.** Uma faixa mostra as etapas *Versões → Banco → Varrer → Revisar → Gerar .sql* e um botão de próximo
passo (Varrer, **Gerar .sql único (N)**, Marcar como rodados). A lista de versões vem da mais nova para a mais antiga,
com filtro, contador, **Só as novas** e **Inverter**. O cartão **A rodar** mostra "N scripts · M comandos" e gera o
.sql direto. A tabela tem as colunas ⚠, Banco e A rodar, seleção múltipla (copiar comandos e **Marcar selecionados
como rodados**) e agrupamento opcional por versão. O detalhe tem as abas **Comandos a rodar** (destrutivos em
vermelho, Copiar por comando), **Conferência** (esperado × encontrado) e **Script completo**.

**Gerar .sql** mostra antes uma **prévia por banco** (comandos e destrutivos) e só então pede onde gravar; depois
oferece Abrir pasta, Copiar caminho e Marcar como rodados (**Desfazer** por 15 s). Nada é executado em banco algum:
a prévia só mostra o texto, e "marcar como rodados" é um registro local do app. Avisos (tabelas ausentes, arquivos
não lidos, pasta sem .sql) aparecem em faixa com ação; a varredura mostra o tempo decorrido e o Cancelar.
Atalhos: **F5** varrer, **Ctrl+G** gerar .sql, **Ctrl+Shift+C** copiar comandos, **Enter** abrir, **F1** ajuda.

**Novidades da tela.**
- **Rodar em ordem…**: assistente com um script por vez (versão mais antiga primeiro, depois o número; quem cria uma tabela
  vem antes de quem a usa). Mostra banco, comandos e a barra "7 de 23"; **Copiar comandos**, cole no Workbench e
  **Marcar como rodado e ir para o próximo**. O app não roda nada: só copia texto e guarda o registro local.
- **Ordem e dependências**: a coluna *Ordem* (⛓ depende) e o detalhe avisam "Rode antes: SCRIPT_X (cria TABELA)".
  O .sql único **não** é reordenado por isso.
- **Desde a última varredura**: ao varrer de novo as mesmas versões e bancos, o aviso conta novos, que viraram *Já
  aplicado* e que mudaram de situação; o progresso mostra o tempo restante estimado. Cada varredura relê tudo.
- **Conjuntos de versões**: *Salvar seleção como…* e *Conjuntos ▾* guardam as versões marcadas e o banco de cada uma
  (`ScriptsSets` em `settings.json`, sem senhas).
- **Agrupar** por versão, situação, banco ou tabela principal; **Colunas ▾** esconde Banco, A rodar, Tamanho e Comandos
  (vale até fechar o app).
- **Busca**: além do texto livre, `tabela:PEDIDO`, `situação:divergente`, `banco:…`, `versão:…` e `texto:DROP`
  (Enter lê o conteúdo dos .sql, com Cancelar; o trecho achado aparece no detalhe).
- **Prévia do .sql**: lista de scripts à esquerda (destrutivos em vermelho) e comandos à direita, contagem por tipo
  (ALTER, INSERT, DROP…), **Só destrutivos** e **Copiar esta seção**.

- **Pasta das versões.** Informe (ou use **Procurar…**) a pasta que tem **uma subpasta por versão**, por exemplo
  `\\servidor\Modem\VERSOES\379_Versoes\379.48.02\379.48.2.30`. As subpastas aparecem com caixa de seleção;
  marque as versões que entram. Pastas que não são versão (como `_Dlls`) ficam desmarcadas. **Marcar todas** e
  **Desmarcar todas** ajudam em listas grandes. A escolha, o servidor, o usuário e o banco ficam salvos para a próxima vez, e o banco salvo já vem selecionado: o
  **Varrer** usa o servidor e a senha salvos, e o **Conectar** serve só para trocar de banco.
- **Subpasta dos scripts.** Vem como `SCRIPTS` (sem diferenciar maiúscula de minúscula). A varredura lê os `.sql` dessa
  subpasta **e de todas as pastas abaixo dela**. Vazio = a própria pasta da versão. Versão sem essa subpasta aparece
  no aviso embaixo da tela.
- **Ordem.** Pelo número no fim do nome (`SCRIPT_2845.SQL` vem antes de `SCRIPT_2846.SQL`).
- **Duplicado.** Um script com o **mesmo nome e o mesmo tamanho** de outro que já apareceu é marcado como
  *Duplicado*; os demais, como *Rodar*. Mesmo nome com tamanho diferente **não** é duplicado.
- **`ScriptNT.SQL`** é sempre ignorado.
- **Exportar ▾** (menu) grava o CSV das linhas que estão na tabela (respeita o filtro e a ordem da tela; veja *Filtro e busca*).
  **Gerar .sql único** junta, na ordem, só os scripts *Rodar*, com um comentário no início de cada um. O conteúdo de cada script é mantido byte a byte (só o BOM é retirado).
- **Sem banco escolhido**, *Rodar* só significa "não é repetição de outra versão marcada"; o app não sabe o que o
  banco já executou. Para isso, use a comparação abaixo.

**Comparar com o banco modelo (MySQL).** Na parte de baixo da tela, informe o **servidor (IP)**, a **porta**, o **usuário**
e a **senha** e clique em **Conectar**. O app lista os bancos do servidor (sem `mysql`, `sys`, `information_schema` e
`performance_schema`); escolha o **banco modelo da versão**. Ao clicar em **Varrer**, cada script é conferido com a
estrutura desse banco. A opção *(não comparar com o banco)* volta ao modo sem comparação.

- **Só leitura.** O app executa apenas `SHOW DATABASES` e `SELECT`: no `information_schema` (colunas, índices, rotinas,
  triggers e views) e, se a conferência de dados estiver ligada, nas tabelas (sessão somente leitura). Nunca roda
  script nem altera o banco. A senha fica protegida pelo Windows, como a do Jenkins.
- **O que é conferido.** Cada comando do script é comparado com a estrutura do banco:

  | Comando | Já existe quando… |
  |---|---|
  | `ADD [COLUMN] coluna tipo(tamanho)` | a coluna existe e o **tipo, o tamanho e a escala batem** (`DECIMAL(12,2)` contra `decimal(12,2)`). Se existe com outro tamanho ou tipo, é *Diverge* |
  | `MODIFY` e `CHANGE COLUMN` | a coluna já está com o tipo pedido (e, no `CHANGE`, com o novo nome) |
  | `DROP COLUMN` | a coluna já foi removida |
  | `CREATE TABLE` | a tabela existe **com todas as colunas do script** (mesmo tipo e tamanho; `PRIMARY KEY`, `KEY` e `CONSTRAINT` não entram). Se existe mas falta coluna ou o tipo é outro, é *Diverge* e o detalhe lista as colunas. `CREATE TABLE … LIKE` e `AS SELECT` só conferem a existência |
  | `DROP TABLE` | a tabela já não existe |
  | `CREATE INDEX`, `ADD INDEX`, `ADD UNIQUE [KEY]` e `DROP INDEX` | o índice existe (com as **mesmas colunas, na mesma ordem**; tamanho de prefixo e `ASC/DESC` são ignorados) / já não existe. Mesmo nome com outras colunas = *Diverge*, com a sugestão `DROP INDEX` + `CREATE` |
  | `CREATE PROCEDURE`, `FUNCTION` e `TRIGGER` | existe **com o mesmo corpo** (comparado sem diferenciar espaços e maiúsculas). Com corpo diferente é *Diverge* |
  | `CREATE VIEW` | a view existe (o conteúdo da view não é comparado) |
  | `ADD [CONSTRAINT nome] FOREIGN KEY (colunas) REFERENCES tabela(colunas) [ON UPDATE …] [ON DELETE …]` | a chave estrangeira existe **igual**: mesmas colunas, **mesma tabela e colunas de destino** e **mesmas regras** `ON UPDATE` / `ON DELETE`. Qualquer diferença é *Diverge*, e o detalhe diz o que está diferente (ex.: *ON DELETE CASCADE no banco e SET NULL no script*) |
  | `ADD [CONSTRAINT] PRIMARY KEY (colunas)` | a tabela já tem essa chave primária, com as mesmas colunas e na mesma ordem. Se tem outra, é *Diverge* |
  | `ADD CONSTRAINT nome UNIQUE …` | o índice único existe |
  | `ADD CONSTRAINT nome CHECK (…)` | a constraint existe pelo nome (a condição não é comparada) |
  | `DROP FOREIGN KEY`, `DROP CONSTRAINT` e `DROP PRIMARY KEY` | a constraint já não existe |

  Tipo escrito sem tamanho (`VARCHAR`) só confere o tipo; nos inteiros a largura de exibição (`int(11)`) é ignorada.
  Nomes de tabela, coluna e índice não diferenciam maiúscula de minúscula. Um `ALTER TABLE` com várias cláusulas
  (`ADD a …, ADD b …, DROP COLUMN c`) é conferido **cláusula por cláusula**. O `DELIMITER` é entendido, então procedures
  e triggers são conferidas e voltam ao arquivo com o `DELIMITER` certo.
- **Chave estrangeira sem nome** (`ADD FOREIGN KEY (…) REFERENCES …`): como o banco dá um nome automático, ela é
  procurada pelas **colunas e pela tabela de destino**, não pelo nome.
- **`DROP` seguido do `ADD`/`CREATE` do mesmo objeto** (padrão de recriar tabela, view, procedure, índice, coluna ou
  constraint) segue a situação do `ADD`/`CREATE`. Assim o `DROP` nunca vai sozinho para o arquivo e apaga o que já
  estava certo (por exemplo, `DROP FOREIGN KEY x` seguido de `ADD CONSTRAINT x FOREIGN KEY …` já aplicado).
- **Situação de cada comando:** *Já existe*, *Falta*, *Tabela ausente*, *Diverge*, *Repetido* (veja abaixo) ou *Não verificável* (qualquer
  outro comando que não dá para conferir só pela estrutura; com a opção abaixo, `INSERT`, `UPDATE` e `DELETE` simples
  passam a ser conferidos nos dados).
- **Tabela ausente.** Coluna, índice ou constraint numa tabela que **não existe no banco modelo** falharia ao rodar
  (erro 1146), então não conta como *Falta*: o comando fica como *Tabela ausente*, não entra no corpo do `.sql` único e
  aparece só como comentário numa seção no fim do arquivo. Se um `CREATE TABLE` da mesma tabela vier **antes** na ordem da
  lista (no mesmo script ou em outro), o comando volta a ser *Falta*, pois rodando em ordem ele funciona.
- **Situação do script:** *Rodar* (falta algo), *Tabela ausente* (só há comandos em tabela que não existe), *Já aplicado* (tudo existe), *Divergente* (só há divergências),
  *Repetido* (o que falta já entra por outro script), *Não verificável* ou *Vazio*. A coluna **Comandos** resume
  (ex.: *36 comando(s): 30 já existem, 6 faltam*) e, ao clicar na linha, o painel de baixo lista cada comando com o motivo.
- **Gerar .sql único** leva **só os comandos que faltam**, na ordem; script *Já aplicado* fica de fora. Todo comando sai
  terminado em `;`.
  - **Comando que diverge** não entra (o `ADD` daria erro) e aparece como comentário `-- DIVERGE (nao incluido)`. Para
    consertá-lo, veja *Sugestões* abaixo.
  - **Comando repetido entre scripts.** Se o mesmo comando que falta aparece em mais de um script, ele entra só pelo
    primeiro; nos demais fica o comentário `-- REPETIDO (ja incluido por SCRIPT_2850)`. Sem isso, a segunda execução
    falharia com "coluna duplicada".
  - **Comandos que não dá para conferir** vão numa **seção própria, no fim do arquivo**, com o aviso para revisar antes
    de rodar (podem já ter sido executados). A caixa **Incluir no .sql os comandos que não dá para conferir** (marcada
    por padrão) controla isso; desmarcada, eles ficam de fora e o arquivo termina com a contagem dos não incluídos.
  - **`USE` do banco.** Com um banco escolhido, o arquivo abre com `-- Banco modelo: nome` e `` USE `nome`; ``, para não
    rodar no banco errado.
  - Os scripts originais nunca são alterados (nem o conteúdo, nem a data); só o arquivo novo é gravado.
- **Sugestões para o que diverge.** A caixa **Incluir sugestões para o que diverge (revise)** (desmarcada por padrão)
  acrescenta ao `.sql` uma **seção à parte, com aviso para revisar**, com os comandos que consertariam o que existe
  diferente no banco:
  - coluna com tipo ou tamanho diferente: `ALTER TABLE t MODIFY COLUMN <definição completa do script>` (mantém
    `DEFAULT`, `NOT NULL` etc. como no script);
  - tabela que existe, mas com colunas faltando ou de tipo diferente: `ADD COLUMN …` para as que faltam e
    `MODIFY COLUMN …` para as diferentes;
  - procedure ou trigger com corpo diferente: `DROP … IF EXISTS` e o `CREATE` de novo, com o `DELIMITER`;
  - chave estrangeira diferente: `DROP FOREIGN KEY nome` e o `ADD CONSTRAINT` do script; chave primária diferente:
    `DROP PRIMARY KEY` e o `ADD PRIMARY KEY`.

  **Mudar o tipo de uma coluna que já existe pode perder dados**, e recriar uma procedure troca a versão que está no
  banco: por isso as sugestões nunca entram sozinhas. A mesma sugestão em dois scripts sai uma vez só, e script marcado
  como rodado não gera sugestão. O painel de detalhes mostra a sugestão abaixo do comando mesmo com a caixa desmarcada.
- **Codificação.** Cada script é lido como UTF-8 (com ou sem BOM) ou ANSI, conforme o arquivo. Assim, uma procedure com
  `ação` num arquivo UTF-8 bate com a do banco, e o `.sql` único grava cada comando na codificação do script de origem
  (os comentários que o app escreve saem sem acento).
- **CSV por comando.** O botão grava **uma linha por comando**, com situação do script, versão, script, situação do
  comando, o comando, o objeto (`tabela.coluna`, índice, procedure…), o **tipo que o script pede**, o **tipo que o banco
  tem**, o detalhe e, se for o caso, em qual script o comando já entra. Serve para investigar divergências em planilha
  (por exemplo, achar um padrão como o banco guardar `double` e o script pedir `FLOAT`). Termina com o **tipo de
  divergência** e o **banco** usado. Exige um banco escolhido e respeita o filtro da tela. O CSV por script também
  traz a coluna **Banco**.
- **Um banco por versão.** Cada versão da lista tem um combo de banco. *Automático* usa o banco **sugerido pelo nome**
  (`48.2.30.72` → `BANCO_AUTCOM_379_48_02_30_72`; o `379` vem do nome da pasta das versões, e cada parte da versão é
  completada para dois dígitos) **se ele existir no servidor**; senão, usa o **banco padrão**. A sugestão pode ser
  desligada em *Sugerir o banco pelo nome da versão*. A escolha manual de cada versão sempre vale e é lembrada
  (`ScriptsDatabases`). Cada banco tem a estrutura lida uma vez, e a detecção de comandos repetidos vale só dentro do
  mesmo banco. Com mais de um banco, o **.sql único** sai em **um arquivo por banco** (o nome escolhido ganha
  `_NOMEDOBANCO`, cada um com o seu `USE`) e **Marcar como rodados** grava por banco. Com *(não comparar com o
  banco)* no padrão e todas as versões no automático, nada é comparado.
- **Tabelas ausentes.** O botão lista as tabelas que não existem no banco e que comandos pendentes usam: quantos
  comandos e scripts, e qual script tem o `CREATE TABLE` (ou que nenhum tem, o que indica banco desatualizado).
  Ao fim da varredura, se há tabelas ausentes, o app procura o `CREATE TABLE` delas em **todas as versões** da pasta
  (não só nas marcadas) e abre um alerta com o `CREATE` mais recente de cada tabela, de onde veio e onde mais aparece,
  com **Copiar tudo** e **Salvar .sql**. O app só mostra o texto: nunca executa nada no banco.
- **Divergências.** O detalhe de cada comando mostra *Pede* e *Tem* e o **tipo da divergência**: *Tipo diferente*,
  *Tamanho / precisão*, *Sinal (unsigned)*, *NULL / DEFAULT*, *Chave estrangeira*, *Chave primária*, *Corpo de
  procedure/função/trigger* ou *Colunas da tabela*. A caixa **Divergência**, ao lado de *Mostrar*, filtra por um deles
  (com a contagem de scripts).
- **Comparar também NULL e DEFAULT** (opcional, desligado). Coluna que existe com o tipo certo, mas com NULL/NOT NULL ou
  DEFAULT diferente, passa a divergir (num `ADD COLUMN`) ou a faltar (num `MODIFY`/`CHANGE`, que ainda mudaria a
  coluna). `0` e `0.00` são iguais; `DEFAULT NULL` equivale a não ter default; sem `DEFAULT` no script, o default não é
  comparado. Vale para `ADD`, `MODIFY` e `CHANGE` de coluna, não para as colunas de um `CREATE TABLE`.
- **Conferir INSERT/UPDATE/DELETE com SELECT** (caixa, ligada por padrão). Consulta os **dados** do banco para saber se
  o comando já foi aplicado:
  - **INSERT** pela chave primária (uma consulta por até 100 linhas): todas as linhas existem = *Já existe*; nenhuma =
    *Falta* (entra no `.sql`); só algumas = *Diverge* (*Dados (INSERT parcial)*), pois rodar tudo daria chave duplicada.
  - **UPDATE** `SET coluna = valor … [WHERE …]`: conta as linhas do `WHERE` que ainda não têm os valores; zero = já
    aplicado. **DELETE**: conta as linhas que ainda existem; zero = já aplicado.
  - Continuam *Não verificáveis*: `INSERT … SELECT`, `ON DUPLICATE KEY`, tabela sem chave primária ou chave não
    informada/não literal, `SET` com expressão (`ID = ID + 1`, `UPPER(…)`), `UPDATE` com `JOIN`/`LIMIT`/`ORDER BY` e
    `INSERT` com mais de 500 linhas. Se a consulta falhar, o detalhe diz o motivo.
  - **Só leitura:** o app envia apenas `SELECT`, e a sessão abre com `SET SESSION TRANSACTION READ ONLY` (o servidor
    recusa qualquer escrita). Deixa a varredura mais lenta; desligue a caixa se não precisar.
    Um `WHERE` que sai da própria condição (`;`, `INTO`, parênteses ou aspas sem par) não é enviado ao banco e o comando
    fica *Não verificável*. Como proteção extra, use um usuário MySQL que só tenha permissão de `SELECT`.
- **Comandos destrutivos.** `DROP TABLE`, `DROP COLUMN`, `DROP DATABASE`, `TRUNCATE`, `DELETE` e `UPDATE` sem `WHERE`
  ganham um aviso: *⚠ N destrutivo(s)* no resumo do script, *ATENÇÃO* no detalhe, a coluna *Atenção* no CSV por comando e
  um comentário `-- ATENCAO: …` antes do comando no `.sql` único. Só contam os que ainda rodariam (um já aplicado não
  conta). A caixa **Só com comandos destrutivos**, na barra do filtro, mostra só esses scripts.
- **Abrir e copiar.** Duplo clique na linha (ou **Abrir script**) abre o `.sql` no programa padrão. **Copiar comandos**
  copia para a área de transferência só os comandos que faltam do script selecionado, para colar no Workbench.
- **Marcar como rodados.** Os `INSERT`, `UPDATE` e outros comandos que não dá para conferir voltariam a cada varredura.
  Depois de gerar o `.sql` e rodá-lo, clique em **Marcar como rodados** (pede confirmação): os scripts do arquivo
  gerado ficam registrados e, nas próximas varreduras **desse banco**, aparecem como *Já rodado* (com a data) e não
  entram mais no arquivo. O registro é **só deste computador** (`scripts_rodados.json`, na pasta de dados), por servidor,
  banco, nome e tamanho do script; nada é executado nem alterado no banco. **Desmarcar selecionado** tira a marca de um
  script. Só vale com um banco escolhido.
- **Janela e leitura da tabela.**
  - Ela se ajusta ao tamanho da tela; quando é baixa, a configuração (pasta, versões e MySQL) rola e o resultado e os
    botões continuam visíveis.
  - **Depois de varrer, a configuração recolhe** e a tabela ganha o espaço. A barra *Configuração* no topo resume a pasta,
    as versões marcadas e o banco; clique nela para abrir de novo.
  - A coluna **Situação** é colorida: *Rodar* e *Não verificável* em amarelo, *Divergente* e *Tabela ausente* em vermelho, *Já aplicado* e
    *Já rodado* em verde, *Repetido* e *Duplicado* em cinza.
  - **Cards de resumo.** No topo da lista, um card por situação (*Todos*, *A rodar*, *Tabela ausente*, *Divergentes*,
    *Não verificáveis*, *Já aplicados*) com a contagem. Clicar num card filtra a tabela; clicar de novo volta a *Todos*.
  - **Filtro e busca.** O botão **Filtros ▾** abre a linha com **Situação** (com a contagem de cada uma, por
    exemplo, *Divergente (234)*), **Divergência**, **Só com comandos destrutivos**; o botão mostra
    quantos filtros estão ativos e, havendo algum, aparece **Limpar filtros** ao lado. O campo de busca (*Script, versão ou comando*), sempre visível, procura no nome do script (digitar `2856` acha o `SCRIPT_2856.SQL`),
    na versão e no resumo dos comandos. Ao lado aparece *mostrando N de M*. Clicar no cabeçalho ordena a tabela (a coluna
    Script ordena pelo número). O filtro vale para a tabela e para os CSV, **não para o .sql único**, que sempre leva
    tudo o que falta.
  - **Resumo.** A linha de status separa as situações: scripts *com comando(s) que falta(m)*, *só com comandos não
    verificáveis*, *já aplicados*, *divergentes*, repetidos, já rodados e duplicados.
  - **Progresso e cancelamento.** A conferência lê vários scripts ao mesmo tempo (até 6) e mostra uma barra com
    *N de M*. O botão **Cancelar**, ao lado do **Varrer**, interrompe a listagem e a conferência. O tamanho de cada
    arquivo vem junto da listagem da pasta, sem uma consulta à rede por arquivo.
  - A divisória entre a tabela e o painel de detalhes pode ser arrastada para dar mais espaço a um ou ao outro. Os
    botões ficam em duas linhas: as opções do arquivo e o **Varrer** à esquerda; as ações (CSV, .sql, marcar) à direita.
  - **Botões.** Os que valem para o script selecionado (**Abrir script**, **Copiar comandos**, **Desmarcar como rodado**)
    ficam acima do detalhe, com o nome do script (desmarcar e marcar como rodado ficam no **Mais ▾**). Embaixo: **Varrer**, **Mais ▾** (**Gerar .sql único**, **Rodar em ordem…**, **Marcar como rodados**, CSV, CSV por comando, o que entra no .sql único e **Tabelas ausentes…**) e **Fechar**; o botão principal é o do passo, **Próximo passo**.
    **▾ Esconder detalhe** (**Ctrl+D**) dá o espaço à tabela. Os cartões de contagem recebem foco do teclado (Enter ou Espaço filtram).
    As opções de conferência (sugerir o banco, NULL/DEFAULT, conferir dados) ficam em **Opções de conferência**, recolhida.
  - **Tabelas ausentes e CREATE TABLE.** Ao fim da varredura, se há tabelas que não existem no banco, o app procura o
    `CREATE TABLE` delas em **todas as versões** da pasta (não só nas marcadas) e abre um alerta com o mais recente de
    cada uma, de onde veio e onde mais aparece, com **Copiar tudo** e **Salvar .sql**. O botão **Tabelas ausentes** reabre.
    O relatório do botão diz onde está o `CREATE` de cada tabela, mesmo fora da varredura. Nomes `DEL_*` e `*_DEL`
    (histórico de exclusão, em geral criados pelo próprio sistema) ficam numa seção à parte, "Prováveis tabelas de
    histórico"; o alerta só abre sozinho quando falta alguma tabela comum.
  - **Requisitos do Diário.** Na configuração, a seção **Diário** (servidor, porta, banco `diariomsql`, usuário e senha
    próprios, protegida pelo Windows) permite **Carregar versões** e **Conferir requisitos do Diário**: o app lê no
    dicionário de DDL do Diário (`scrger`/`scrcam`) os campos novos (e renomeados) dos requisitos da versão e confere com
    o banco modelo. A **primeira mensagem** resume (requisitos, campos que faltam, em tabela ausente, já existentes); se
    você aceitar, a **segunda** mostra os `ALTER TABLE ... ADD` por requisito, montados como o Diário monta. Só leitura:
    nada é executado em nenhum banco. Alterações de campo existente (editar/remover) só entram na contagem.
    A versão do DDL carrega sozinha (a marcada na lista de pastas, se existir no Diário; senão a mais recente), e a
    configuração recolhe depois de uma leitura bem-sucedida. O usuário precisa de `SELECT` em `scrger` e `scrcam`.
    O campo opcional **requisito** (o `PEN_CODIGO`, o mesmo da aba *Scripts DDL da Alteração* do Diário) confere só aquele
    requisito, e aí a versão do DDL pode ficar vazia; serve para testar.
  - **Layout.** A tabela ocupa 2/3 da altura e o detalhe 1/3 (o divisor é arrastável). Mensagens de erro no rodapé
    aparecem em vermelho. O tooltip de cada combo de banco mostra o nome completo.


#### Layout da janela

- **Configuração em abas:** Versões, MySQL (banco modelo) e Diário, com os campos em grade e rótulo em cima. Recolhida, a barra de resumo mostra pasta, versões marcadas, banco e os servidores (✓ ou ✗).
- **Selo de estado** do MySQL e do Diário: Não conectado, ✓ Conectado ou ✗ Falhou. Os botões de senha têm um olho para mostrar ou ocultar o que foi digitado; o armazenamento da senha não muda.
- **Situação** é uma etiqueta colorida; os cartões de contagem filtram a tabela (inclui Já rodados e Destrutivos).
- **Botões:** Varrer à esquerda; à direita **Mais ▾** (Gerar .sql único, Rodar em ordem, Marcar como rodados, CSV e opções) e Fechar. Botão desabilitado explica o motivo no tooltip.
- **Faixa de status** embaixo com progresso, mensagem e Cancelar. **Enter** na tabela abre o script e **Ctrl+F** foca a busca.
- A janela só lê: nada é executado no banco.

### Tela e barra de status

As janelas do app seguem o mesmo padrão visual (cabeçalho, cartões, rodapé com status e Fechar) e as independentes fecham com **Esc**. A janela principal cabe em telas menores (largura mínima de 1100 px). Com a janela estreita, as colunas *Início*, *Término* e *Hora* da lista somem sozinhas e voltam quando há espaço.

A **barra de status** no rodapé mostra, à esquerda, a mensagem da varredura (com progresso) e, à direita: builds em andamento, versões com erro (em vermelho quando houver), situação da conferência de DDL (em dia, a aplicar, problemas, falhou ou desligado, com a hora; clique abre a *Conferência de DDL*), se esta instância está *Monitorando* ou em *Somente leitura* e a versão do app (clique abre o *Sobre*).

### Atalhos, acessibilidade e tamanho da interface

| Atalho | O que faz |
|---|---|
| **F5** | Forçar monitoramento |
| **Ctrl+F** | Buscar na lista (abre a aba Monitor) |
| **Ctrl+1** / **Ctrl+2** | Aba Monitor / aba Configurações |
| **Ctrl+E** | Só erros sem solução (liga e desliga) |
| **Ctrl+L** | Limpar filtros da lista (hoje, sem busca e sem cartão) |
| **Ctrl+Shift+C** / **S** / **D** / **A** | Consulta SVN / Scripts a rodar / Conferência de DDL / Central de avisos |
| **Ctrl++** / **Ctrl+-** / **Ctrl+0** | Aumentar / diminuir / restaurar o tamanho da interface (100% a 150%, salvo) |
| **F1** | Sobre (que também lista os atalhos) |
| **Esc** | Fecha as janelas independentes (consultas, DDL, avisos) |

Ctrl+C, Ctrl+V e digitar letras continuam normais. Para leitor de tela, botões só de ícone usam o tooltip como nome e campos usam o rótulo que vem antes deles. O cinza do texto secundário do tema claro foi escurecido para atingir o contraste mínimo (4,5:1); um teste confere os dois temas.

### Sobre e aviso de versão nova

O botão **Sobre** (ou **F1**, também em **Ferramentas ▾**) tem quatro abas (as teclas **1** a **4** trocam de aba fora dos campos de texto; a última aba aberta fica lembrada na sessão).

- **Informações:** ícone, versão em etiqueta, data de compilação, desenvolvedor e máquina, e a seção *Arquivos* com o caminho do executável, o **SHA-256** (calculado na hora, com o botão Copiar liberado quando termina) e as pastas de dados e de logs. Cada caminho tem **Copiar** e **Abrir** (o texto longo é cortado; o inteiro aparece no tooltip).
- **Diagnóstico:** ambiente (.NET, Windows, tela, escala), cliente SVN (executável e versão), configuração (URLs do SVN e do Jenkins, pasta de atualização, diretórios, intervalo, instância) e pastas de dados e logs (existe, quantos arquivos, o mais novo), com **Copiar diagnóstico**. Só leitura; senhas nunca aparecem e usuário e senha embutidos em URLs são removidos. No topo, uma faixa de **resumo** diz "Tudo certo" ou lista os problemas (SVN não encontrado, endereços de exemplo, pasta de atualização inacessível, logs acima de 200 MB, app rodando de pasta temporária), cada um com **Ver** para ir à seção. **Mais ▾ → Salvar como…** grava o diagnóstico num .txt (com versão e hora no nome) no lugar que você escolher; **Verificar conexões** testa SVN, Jenkins, pasta de atualização e destinos de cópia em paralelo, mostrando o tempo de cada um, com **Cancelar testes** (só leitura); **Mais ▾ → Ver fim do log** mostra as últimas 40 linhas do log mais novo.
- **Novidades:** o que mudou em cada publicação, da mais nova para a mais antiga; a da versão em uso leva a etiqueta *Esta versão*. A mais nova mostra os 6 primeiros itens com **Ver todos (N)**; as antigas ficam recolhidas.
- **Atalhos:** lista com busca, chips por grupo (que combinam com a busca), clique numa tecla copia a tecla, agrupada por tema (Monitor, Janelas, Tamanho da interface, Geral) e por janela (Consulta SVN, Resumo, Incluir/Remover lib), com "N de M" e **Copiar lista**.
- **SHA-256:** o cálculo mostra o percentual, o resultado vem em blocos de 8 caracteres e o link **Comparar com…**, abaixo do hash, diz se o valor colado confere, confere só até aqui ou não confere.
- No alto fica uma **faixa de atualização**: amarela quando há versão nova (passo a passo, **Abrir pasta** e **Copiar caminho**, mais versão, data e tamanho do arquivo novo e o botão **SHA-256 do arquivo novo**, que só lê o arquivo quando clicado), verde quando não há, cinza quando a pasta de atualização não está configurada (com **Ir para Configurações**). **Verificar de novo** relê a pasta de atualização (só leitura). O cabeçalho mostra a situação da versão, com a idade da compilação ("há 3 dias") e **Copiar** ao lado da versão. A janela abre onde foi fechada da última vez (enquanto o app está aberto).
- **Copiar informações** (ou **Ctrl+C**, fora de campos de texto) copia versão, máquina, executável e SHA-256 para mandar ao suporte. **Esc** fecha.

Os avisos por e-mail e Chat levam a versão do app no rodapé.

Para ser avisado de versão nova, preencha **Pasta de atualização** (aba *Configurações*, cartão *Pastas*) com a pasta de rede onde fica o `MonitorSVN.exe` novo. Ao abrir o app e depois de cada varredura ele lê a versão desse arquivo (só lê; nunca copia nem executa). Se for mais nova, aparece **Nova versão vX** no rodapé (clique abre o *Sobre*) e um aviso na *Central de avisos*. A atualização é manual: feche o app e copie o arquivo.

### Cancelar, lista vazia e copiar detalhes

- **Cancelar:** durante a varredura aparece **Cancelar** na barra de status. Ele interrompe a leitura do SVN e a conferência de DDL; o disparo de builds já iniciado termina (parar no meio faria o mesmo commit disparar de novo). Cancelada, a varredura não avança a marca da última verificação: a próxima rodada repete. Na *Conferência de DDL*, **Explicar** vira **Cancelar** enquanto roda, e na *Consulta SVN*, **Consultar** também.
- **Lista vazia:** diz o motivo e o que fazer (sem configuração, outra data, busca sem resultado, nenhum erro sem solução, nenhum commit ainda).
- **Copiar detalhes:** a faixa vermelha de aviso, o painel de detalhe do erro (*Copiar detalhes*) e a *Conferência de DDL* (**Mais ▾ → Copiar resultado**) têm botão para copiar o texto, que sai com a versão do app, a máquina e a hora, para mandar ao suporte.

### Abas Monitor e Configurações

A janela principal tem duas abas. **Monitor** mostra a lista de monitoramentos na largura toda; **Configurações** reúne tudo que antes ficava na coluna da esquerda (repositório SVN e diretórios, Jenkins, geração e cópia, scripts DDL). No primeiro uso, sem repositório ou diretórios, o app já abre em *Configurações*. Cada bloco tem **Testar conexão**, que só lê e usa o que está na tela, mesmo sem salvar:

| Teste | O que confere |
|---|---|
| SVN | O repositório e cada diretório monitorado (diz quais falharam e por quê). |
| Jenkins | Usuário e senha/token na API, sem disparar build. Diferencia acesso recusado (use o token de API), URL que não é a raiz do Jenkins e falha de rede; avisa se a URL é HTTP. |
| Pastas | Pasta raiz de geração e pasta de controle acessíveis. |
| MySQL | Conexão e quantos bancos modelo `BANCO_AUTCOM_*` existem. |
| Diário | Conexão e leitura de `scrger`, `scrcam` e `movalt`. |

O MySQL e o Diário continuam sendo configurados em Consultas → Scripts a rodar.

### Erros de geração: o que falta resolver

O rodapé mostra **Erros sem solução: n**. Um erro é dado como resolvido quando existe, na mesma versão, uma revisão mais nova que gerou com sucesso; só os que continuam sem isso são contados. **Clique no indicador** para filtrar a lista só com esses erros (de todos os dias); um ✕ aparece enquanto o filtro está ativo e outro clique volta à lista normal. Na coluna *Status*, os erros já superados aparecem em cinza como **Erro resolvido · rNNN**. Ao selecionar uma linha com erro, uma faixa sob a lista mostra o motivo, o provável responsável, se já foi resolvido (e por qual revisão) e o que fazer se não foi: corrigir e fazer novo commit, **Reprocessar** (botão direito) ou **Excluir**.

### Central de avisos

Menu **Consultas → Central de avisos** (ou clicar em "Avisos: n novo(s)" na barra de status). Guarda por 30 dias (até 300) tudo que o app avisou: build com erro ou demorando, DDL a aplicar, varredura parada, fechamento com erro e avisos da varredura. Avisos novos ficam em negrito e com um ponto azul; abrir um aviso o marca como lido. O mesmo aviso não se repete em 6 horas. Cartões no topo filtram por Não lidos, Erros, Build, DDL e Monitor/fechamento, com a contagem de cada um; a lista é agrupada por dia (Hoje, Ontem…) e tem busca no título e no texto (**Ctrl+F**). Há marcar todos como lidos, limpar lidos (mostra quantos), copiar texto e excluir; limpar e excluir têm **Desfazer**. Teclado: **Delete** exclui e **Enter** alterna lido/não lido. Nos avisos de DDL, **Explicar req** abre a Conferência de DDL já explicando o requisito. O histórico fica em `%APPDATA%\MonitorSVN\avisos.json`.

Melhorias da janela:
- **Layout:** lista e detalhe lado a lado a partir de 1080 px (5:4; a janela abre com 1140), empilhados abaixo disso; indicadores e filtros quebram de linha em janela estreita; título e prévia do aviso quebram linha (texto completo no tooltip); sem rolagem horizontal; botões do detalhe em linha abaixo do título; dica no detalhe quando nada está selecionado.
- **Resumo e navegação:** a hora do último aviso ao lado do contador, o botão **Próximo não lido** (tecla **N**) e a contagem no título da janela ("Central de avisos (5)").
- **Filtros combináveis:** cartões (tipo; o escolhido ganha ✓) + **gravidade** + **período** (hoje ou 7 dias) + busca, com "N de M aviso(s)" e **Limpar filtros** (**Ctrl+L**).
- **Seleção múltipla** (Ctrl/Shift): marcar lido, copiar e excluir valem para todos os selecionados, todos com **Desfazer** (15 s, com contagem regressiva).
- **Linhas:** "há 12 min" (hora exata no tooltip), gravidade com símbolo (✕ ⚠ ℹ) e prévia de uma linha do texto; nos avisos de DDL a prévia começa com "REQ …".
- **Detalhe:** um botão **Explicar req N** para cada requisito citado, **Copiar ▾** (título, texto ou tudo) e a opção **Marcar como lido ao abrir** (ligada por padrão; lembrada até fechar o app).
- **Agrupar** por dia, tipo ou gravidade (ou sem grupos); grupos recolhíveis, com contagem, não lidos e **Marcar o grupo como lido**.
- **Limpeza:** rodapé "Usando X de 300 avisos; ficam guardados por 30 dias", confirmação quando vai apagar mais de 20 e um único **Limpar ▾** (lidos, ou mais antigos que 1, 3, 7 ou 15 dias).
- **Teclado e layout:** **N** próximo não lido, **M** alterna lido, **F6** alterna lista/detalhe, **Ctrl+F** busca. A janela lembra tamanho e posição até fechar o app e anuncia quando chegam avisos novos.
- O formato do `avisos.json` não mudou; as gravações continuam só no histórico de avisos (lido/não lido e excluir).

### Conferência dos scripts DDL dos requisitos

A cada varredura o Monitor SVN também confere, **sem você pedir**, se o script DDL de cada requisito commitado já foi aplicado nos bancos modelo, e avisa onde ainda falta. É o [DdlMonitor](DdlMonitor/README.md) rodando por dentro do app: **não há nada a configurar à parte**. Ele usa o que já está preenchido:

- as pastas do SVN (os diretórios monitorados), o `svn.exe` e a URL do SVN;
- o MySQL e o Diário da tela **Scripts a rodar** (usuário e senha protegidos pelo Windows).

Como funciona: pega o número do req na mensagem do commit (`Req. 474378`), descobre em quais pastas de versão ele saiu, lê o DDL do req (primeiro a pasta `scripts` do DdlMonitor, depois o dicionário de DDL do Diário), e confere no `information_schema` do banco modelo da versão: tabela, coluna, índice e tipo de `MODIFY`/`CHANGE`. Comando que não dá para conferir (INSERT, UPDATE, DROP...) vai para conferência manual; nunca é dado como aplicado. **Só lê: nunca executa DDL.**

- O banco modelo é achado pelo nome da versão, tentando primeiro o nome inteiro e depois sem a última parte (a build): `379.48.2.30.74.150.100` → `BANCO_AUTCOM_379_48_02_30_74_150_100` e `379.48.2.30.74.150.100.21` → o mesmo banco. Pasta de cliente (`379.48.02.40_MENIL_11092024`) usa o banco da versão mais o cliente, sem a data: `BANCO_AUTCOM_379_48_02_40_MENIL`. Se o banco não existe no servidor, o req dessa pasta não é conferido e o aviso diz qual banco era esperado.
- O aviso sai uma vez, pelos mesmos canais dos outros (bandeja, e-mail e Chat; no Chat, numa conversa própria só dos avisos de DDL, separada das de build, **uma nova a cada dia**), com a frase `REQ 474378 saiu nas versões ... Aplicar em: BANCO (faltam: TCOCMD, IDX_TCOCMD_02)`. Rodar de novo sem novidades não repete. Avisa de novo se sair outro commit do mesmo req ou se o resultado mudar; quando tudo foi aplicado, o req sai da lista sozinho.
- **Cada pasta só confere o DDL da sua versão.** O Diário guarda o DDL por versão do DDL (`SCR_VERSAO`): a pasta `379.48.2.30.74.150.100.21` usa o DDL `379.48.02.30`, a `379.48.2.40.5` usa o `379.48.02.40`, e uma pasta de cliente (`379.48.02.40_MENIL_11092024`) usa o da linha mais o do cliente (`48.02.40.MENIL`). Um req que só tem DDL para a linha 30 não é cobrado nas pastas da linha 40 (e some do acompanhamento sozinho). Scripts livres (antes/depois do DDL) e arquivos da pasta `scripts` não têm versão e valem para todas as pastas.
- Do Diário vêm o DDL do dicionário (`scrger`/`scrcam`) e também os **scripts livres** do req, "antes do DDL" e "depois do DDL" (`movalt.ALT_SCRIPT` e `ALT_SCRAPO`). `INSERT`, `UPDATE` e `DELETE` desses scripts entram em "Não verificável: conferir manualmente", com o texto do comando; `CREATE`/`ALTER` escondidos ali são conferidos normalmente. Precisa de `SELECT` em `movalt`; sem ele a conferência segue só com o DDL do dicionário e avisa.
- Se o Diário **não responder** (rede, permissão) para um req, isso **não** vira "sem script cadastrado": o req fica em acompanhamento e é tentado de novo a cada varredura, sem aviso. Só se a falha persistir por 3 varreduras seguidas aparece um aviso único, com o motivo (por exemplo, "peça SELECT em movalt"). O aviso de DDL também traz as primeiras mensagens de configuração/leitura.
- Req que o Diário diz **não ter DDL** (a maioria dos requisitos) não gera aviso: fica em silêncio por 14 dias, caso o DDL seja cadastrado depois do commit, e então sai da lista. Só aparece como **sem script cadastrado** se o Diário não estiver configurado ou não responder; nesse caso cole o DDL em `%APPDATA%\MonitorSVN\DdlMonitor\scripts\<req>.sql` (arquivos `<req>.sql` ou `<req>_02.sql`, UTF-8 ou Latin1).
- **Situação da alteração:** quando a alteração do req ainda não está baixada no Diário (aberta, em andamento ou a corrigir), o aviso e o Explicar dizem "a alteração no Diário está em andamento; o DDL pode mudar". O DDL continua sendo conferido normalmente.
- **Mazza:** o banco é `BANCO_AUTCOM_379_48_02_40_MAZZA`, mas o DDL no Diário está como `48.02.40.MAZA`; os dois nomes são aceitos.
- **Conferência de DDL (menu Consultas):** tela para **explicar** um requisito (commits, DDL encontrado e de qual versão, banco modelo usado, objetos aplicados/pendentes e o que o monitor faria; só lê, não grava nada) e para **ignorar** alarmes falsos: um req em todas as pastas ou só numa pasta de versão, com motivo opcional. Req ignorado não é conferido nem avisado e sai do acompanhamento; dá para voltar a conferir na mesma tela. Ignorar só altera o `state.json`, nunca os bancos.
- Relatórios `.txt` e `.csv` em `%APPDATA%\MonitorSVN\DdlMonitor\reports\`. O estado (última revisão e o que já foi avisado) fica em `state.json` na mesma pasta; apague-o para reavisar tudo.
- Liga e desliga em **Configurações → Conferir os scripts DDL dos requisitos a cada varredura** (vem ligado). Só roda quando o MySQL (host e usuário) e ao menos um diretório estão configurados, e só na máquina que monitora. Falha da conferência vira aviso e nunca atrapalha a varredura.

### Menu do botão direito na linha

| Item | O que faz |
|---|---|
| Abrir no Jenkins | Abre no navegador o build exato (`.../job/<versão>/<nº>/`) quando o número é conhecido; senão, a página do job. |
| Copiar nº da revisão | Copia o número da revisão para a área de transferência. |
| **Ver pastas da versão** | Abre uma janela com uma linha para a pasta Local e outra para a Cloud: FileVersion, ProductVersion, Autcom MB, Origem (ZIP OK ou Somente EXE), Status e Fechamento. Pasta que não existe aparece como *Pasta não encontrada*. |
| **Fechar versão: Local** / **Fechar versão: Cloud** | Inicia o fechamento da pasta Local ou da pasta Cloud da versão (compacta os arquivos). Só em linhas **Gerado**. O item fica desligado se a pasta não existir. |
| **Cancelar fechamento** | Cancela os fechamentos da versão que estão na fila ou em andamento (Local e/ou Cloud). |
| **Copiar para a rede: Local** / **Copiar para a rede: Cloud** | Abre a janela que copia os ZIPs da pasta Local ou Cloud para o destino na rede. Só em linhas **Gerado**. |
| **Limpar pasta: Local** / **Limpar pasta: Cloud** | Esvazia a pasta Local ou Cloud da versão, **menos a `comandosCMD`**. Veja [Limpar uma versão](#limpar-uma-versão). |
| Reprocessar | Dispara o build de novo (use se o build travou ou se perdeu no Jenkins). |
| Excluir (somente com erro) | Remove a linha com erro da lista. |

O app pode ser minimizado para a bandeja do Windows e continua monitorando. Ao tentar fechar a janela com um
fechamento em andamento, o app pergunta antes, porque sair cancela os fechamentos.

---

## Tela de Configurações

- **Visual:** textos de no mínimo 12,5 px; botões de teste com 28 de altura e **Salvar** com 34; as listas (diretórios, usuários ignorados, destinos e regras de cópia) crescem conforme o conteúdo e têm os botões **+ Incluir** e **Remover** com texto; o resultado de cada teste só ocupa espaço quando existe; "Tudo salvo" aparece em verde, e o índice lateral explica cada símbolo (⚠ ● ✗ ✓) no tooltip.
- **Barra no topo:** mostra "Tudo salvo" ou "Alterações não salvas (N seções)" e tem **Salvar** (Ctrl+S), **Descartar** (volta os campos de texto e caixas ao último valor salvo; as listas já gravam na hora) e **Testar tudo**. O cartão alterado ganha borda de destaque. Os demais gatilhos de salvamento (incluir/remover item, fechar o app etc.) continuam como antes.
- **Índice à esquerda** (Repositório SVN, Jenkins, Pastas, Tempos e automação, Cópia, Scripts DDL): clique para rolar até a seção; a seção em tela fica em destaque e cada item mostra ✓ (testado), ✗ (falhou), ● (alterado) ou ⚠ (campo inválido). **Alt+1 a Alt+6** vão direto à seção; **Ctrl+F** busca (acentos e maiúsculas não importam; filtra por seção). Em janela estreita o índice encolhe.
- **Selos de status** nos cartões: SVN, Jenkins, Pastas, MySQL e Diário mostram hora e tempo do teste (ex.: "✓ Conectado · 14:32 · 230 ms") e viram "Alterado desde o teste" se o campo mudar depois. Tempos mostra se os valores são válidos; Cópia, quantos destinos e regras (e quantos destinos estão sem acesso).
- **Testar tudo** roda SVN, Jenkins, Pastas, MySQL e Diário em sequência (somente leitura), com indicador de progresso e **Cancelar testes**. O resumo ("4 de 5 OK; Jenkins falhou") leva à primeira seção que falhou ao clicar.
- **Procurar…** ao lado das pastas de geração, de controle e de atualização.
- **Validação ao digitar:** URLs inválidas, minutos fora de 5 a 1440 e pastas que não existem (ou não respondem em 4 s) ficam com borda vermelha e "⚠ mensagem" embaixo, cerca de 0,7 s depois de parar de digitar. **Salvar** e **Testar tudo** não seguem com campo inválido: rolam até o primeiro erro e focam nele. Abaixo dos minutos aparecem as próximas verificações.
- **Listas** (diretórios, usuários ignorados, destinos de cópia, regras de cópia ignorada): contagem e dica quando vazia, **Delete** remove, **duplo clique** edita, o botão de incluir aceita vários itens separados por `;` e recusa duplicados. Os destinos de cópia mostram quais pastas estão acessíveis.
- **Scripts DDL:** selos separados de MySQL e Diário, resumo somente leitura do servidor/banco/versão (nunca a senha) e o botão **Abrir Scripts a rodar**, onde essas conexões são configuradas.
- **Senha do Jenkins:** o botão de olho mostra ou oculta o que foi digitado. A senha continua guardada protegida pelo Windows (DPAPI), só com **Lembrar** marcado.
- Nada disso muda o que o app lê ou grava: os testes só leem e nenhum script é executado em banco algum.

## Lista de monitoramentos

- **Cabeçalho:** **Forçar monitoramento** fica em destaque, com o estado da varredura ao lado ("Verificado às 14:32 · próxima às 15:00 (em 20 min)"). Modelos, Avisos, Resumo e Sobre ficam no menu **Ferramentas ▾**.
- **Cartões** acima da lista, com a contagem em destaque: Erros, DDL pendente, Em andamento, Pendentes, Prontos para copiar e Todos. Clique de novo no cartão ativo para voltar a Todos. Os cartões olham todos os dias, até você escolher **Hoje**, **Ontem** ou uma data: aí o cartão vale só para esse dia (**Todos os dias** volta a mostrar tudo). A seta de expandir de um grupo revela também os commits que o cartão esconderia.
- **Filtros:** **Hoje**, **Ontem** e **Todos os dias** ao lado do calendário, **Limpar filtros** (**Ctrl+L**) e o contador "N de M" sob o título. Um aviso diz quando a busca ou um cartão faz o filtro de data deixar de valer; com a lista vazia por causa de filtro, o estado vazio traz o botão Limpar filtros.
- **Colunas ▾** mostra ou oculta Autor, Commit, Geração, DDL, Pastas, Destino e Fechamento e liga **Linhas compactas** (só aparência, vale enquanto o app está aberto). A coluna Revisão fica fixa ao rolar para o lado. A lista é agrupada por versão e por isso não ordena por coluna.
- **Novos:** revisões detectadas depois de a janela abrir aparecem em negrito e na cor de destaque por 5 minutos.
- **Detalhe sob a lista** para qualquer linha selecionada: linha do tempo (commit → geração → fechamento → pastas → destino) e o que falta ("Falta fechar a pasta Cloud", "destino não encontrado"). O erro mantém o painel vermelho; **Copiar detalhes** copia o texto.
- **Várias linhas:** Ctrl/Shift+clique seleciona várias; o botão direito oferece só **Copiar revisões selecionadas** e **Abrir no Jenkins** (uma página por versão, no máximo 8). Fechar, copiar para a rede, limpar e reprocessar valem para uma linha por vez.
- **Desfazer:** depois de **Excluir** um registro com erro, a barra de status mostra **Desfazer** por 12 segundos.
- **Colunas:** Revisão, Autor, Versão, **Status**, **Commit** (dia e hora), **Geração** (início → término e duração; some em janela estreita), DDL, Pastas, Destino, Fechamento e **Ações**.
- **Ações:** o botão "Ações ⋯" abre o mesmo menu do botão direito; o que não vale naquele momento fica desabilitado, com o motivo no tooltip. O **próximo passo** da linha aparece como botão: **Fechar** quando há pasta aberta, **Copiar** quando a versão está pronta para a rede e **Reprocessar** num erro sem solução (pede a confirmação de sempre; com Local e Cloud prontas, abre o menu para escolher). O botão **Fechar** aparece quando há pasta aberta (com Local e Cloud abertas, abre o menu para escolher). As confirmações não mudaram.
- **Legenda** da coluna Pastas no botão **Legenda ▾**, ao lado de Colunas, com ✗, ● e ✓ coloridos (a faixa fixa do rodapé saiu).
- **Filtros:** o chip ativo e o dia ativo (Hoje, Ontem, Todos os dias) aparecem com ✓ e fundo suave; a busca mostra a dica "Revisão, autor ou versão" quando vazia; botões 28 e campos 32 de altura; textos de no mínimo 12,5 px nas linhas. Lista vazia por causa da data oferece **Todos os dias**.
- Commits recuados de um grupo aparecem em cinza e com fonte menor.
- Teclado: Enter ou Espaço na linha selecionada abre o menu de ações. Botões e filtros têm nome para leitor de tela.

## Fechar uma versão

O fechamento roda o `comandosCMD\_FechamentoArquivos.bat` da pasta da versão. Ele compacta cada `.exe`, `.dll` e
`.bpl` em um `.zip` e apaga o original.

**Passo a passo**

1. Na tabela, clique com o botão direito numa linha com status **Gerado**.
2. Escolha **Fechar versão: Local** ou **Fechar versão: Cloud** e confirme. Cada versão tem as duas pastas, e cada
   uma é fechada separadamente.
3. Acompanhe a coluna **Fechamento**:

   | Texto | Significado |
   |---|---|
   | Na fila | Aguardando vaga. Rodam até **2 fechamentos ao mesmo tempo**. |
   | Em andamento 42% | O BAT está compactando. O percentual vem do tamanho dos arquivos que ainda faltam. |
   | Concluído 03:12 | Terminou, no tempo indicado. |
   | Erro / Erro em 80% | Sobraram arquivos sem compactar ou o BAT passou de **1 hora**. O detalhe está no log. |
   | Cancelado | Você cancelou. |

4. Ao terminar, aparece um aviso na bandeja (e uma faixa vermelha, se deu erro).

**Build novo limpa o Fechamento.** Quando um novo build da versão é disparado (commit novo ou **Reprocessar**), o
resultado do fechamento anterior (Local e Cloud) sai da coluna **Fechamento**, que fica vazia até o próximo
fechamento. O fechamento automático também volta a valer para a linha. Um fechamento em andamento não é mexido.

**Como o app decide se deu certo.** O fechamento só é considerado concluído quando **não sobra nenhum `.exe`, `.dll`
ou `.bpl`** na raiz da pasta. O código de saída do BAT não é usado, porque ele não é confiável.

**Local e Cloud.** Cada versão gerada tem duas pastas irmãs na pasta raiz de geração: `379.48.2.30.74.150` (Local) e
`379.48.2.30.74.150_CLOUD` (Cloud). A linha da tabela é uma só, e o menu tem um item para cada pasta. Os dois usam
o mesmo BAT. Se uma das pastas não existir, o item dela fica desligado (passe o mouse para ver o caminho esperado).
Quando as duas têm fechamento, a coluna **Fechamento** mostra os dois: `Local: Concluído 02:57` e, na linha de baixo, `Cloud: Em andamento 40%`.

A coluna **Pastas** mostra a situação de cada pasta, com uma cor para cada lado (Local e Cloud):

| Cor | Significa |
|---|---|
| **Vermelho ✗** | A pasta não existe ou está vazia. |
| **Amarelo ●** | A pasta tem os arquivos, mas ainda não passou pelo fechamento (sobrou .exe, .dll ou .bpl solto, ou o fechamento está rodando). |
| **Verde ✓** | Fechada: passou pelo fechamento e tudo está em ZIP. |

A legenda também aparece embaixo da tabela. Passe o mouse para ver o motivo de cada lado. **Clique em "Local" ou "Cloud"** para abrir aquela pasta no Explorer.

**O que o app confere antes de iniciar** (se algo falhar, ele mostra o motivo e não inicia):
- a pasta existe e tem a pasta `comandosCMD` com o `_FechamentoArquivos.bat`;
- os nomes dos ZIPs batem com o arquivo que contêm (`autcom.zip` guarda `autcom.exe`);
- ninguém mais está usando a pasta (veja [Vários operadores](#vários-operadores-no-mesmo-servidor));
- não há outro fechamento da mesma versão na fila.

**Cancelar.** Botão direito → **Cancelar fechamento**. Na fila, sai na hora. Em andamento, o BAT e tudo o que ele
abriu são encerrados em até 1 segundo. Os arquivos que ainda não foram compactados ficam na pasta, e a versão precisa
ser fechada de novo.

**Linha amarela (menos ZIPs que o normal).** O app lembra, por pasta, o maior total de ZIPs que ela já gerou. Se um
fechamento gera menos que isso, a linha fica amarela e a coluna mostra, por exemplo, `Concluído 03:12 (12/15 ZIPs)`.
Passe o mouse no status para ver a mensagem e **confira se não falta algum arquivo**. O alerta não some sozinho; se a
versão passou a ter menos ZIPs de propósito, remova a entrada da pasta no `zip_memory.json` (veja
[Onde ficam os dados](#onde-ficam-os-dados-e-os-logs)).

**Padrão de arquivos.** A cada fechamento, antes de rodar o BAT, o app aprende quais arquivos aquela versão deve ter
(por projeto, separando Local e Cloud). Esse padrão é usado depois para validar a cópia.

---

## Copiar uma versão

A cópia envia os `.zip` da versão para a pasta de destino na rede, confere cada arquivo e limpa a origem.

**Passo a passo**

1. Feche a versão (seção anterior) e espere a coluna **Fechamento** mostrar *Concluído*.
2. Clique com o botão direito na linha → **Copiar para a rede: Local** ou **Copiar para a rede: Cloud**, conforme a
   pasta que está fechada.
3. A janela procura a pasta de destino com o nome da versão nas pastas de rede. Se achar **mais de uma**, escolha a
   correta na lista. Se **não achar**, ela oferece criar a pasta nova em
   `_VERSOES_INDIVIDUAIS\<versão>\<nome>`, por exemplo `02.30.74-150\379.48.2.30.74.150_LOCAL`.
4. Confira as **validações de segurança** mostradas na janela. O botão **Copiar e limpar a origem** só fica ativo se todas estiverem OK (com tudo OK a lista fica recolhida em **Ver detalhes**; o destino escolhido aparece com ✓):

   | Validação | O que confere |
   |---|---|
   | Tipo do projeto | A ação (Local/Cloud) combina com a pasta. |
   | Fechamento concluído | Não sobrou `.exe`, `.dll` ou `.bpl` e existe pelo menos um ZIP. |
   | Status do projeto | Todos os arquivos do padrão da versão estão presentes e com a versão certa. |
   | Nome do destino | O destino tem o nome esperado (`<nome>` ou, na cópia Local, `<nome>_LOCAL`). |
   | Destino dentro da raiz configurada | O destino está numa das pastas de rede permitidas. |
   | FileVersion / ProductVersion | O Autcom tem as versões que o nome da pasta indica. |
   | Autcom MB | O tamanho do Autcom foi lido. |
   | Limite Local / Limite Cloud | **Local:** Autcom abaixo de 100 MB. **Cloud:** Autcom a partir de 150 MB. |
   | Nome dos ZIPs | Os nomes dos ZIPs batem com o conteúdo. |

   As validações leem o disco na hora, não uma verificação antiga. Um Autcom entre 100 e 150 MB não passa em nenhuma
   das duas cópias.
5. Clique em **Continuar**. A janela mostra o andamento e dá para **Cancelar** (até o último passo, sem alterar nada).
6. No fim, a janela mostra o resultado e **copia o caminho do destino para a área de transferência**.

**Como é a janela**
- No alto, o projeto com a etiqueta **Local** ou **Cloud** e a origem (com **Copiar caminho**). Uma linha de etapas mostra onde você está: *Destino → Validações → Cópia → Resultado*.
- Cada destino encontrado é um cartão selecionável, com a etiqueta *Existente* ou *Pasta nova (será criada)*, o aviso de release quando houver e **Abrir pasta**.
- Os avisos viram faixas coloridas: a regra da última release, a falha ao consultar o Jenkins e, em vermelho, a cópia marcada para ser ignorada.
- As validações são uma lista com **✔ OK** ou **✖ Bloqueado**, um resumo ("N de N validações OK" ou "N bloqueio(s)") e **Validar de novo**. Com o **Continuar** desabilitado, o tooltip diz qual validação bloqueia.
- Durante a cópia aparecem a barra, a porcentagem, os arquivos já vistos e o tempo. O **Cancelar** não altera nada no destino; a janela só fecha por ele enquanto copia.
- O resultado mostra o destino com **Abrir pasta de destino** e **Copiar caminho**. O que continua na origem, o que já existia no destino e uma eventual falha na limpeza aparecem em seções separadas.
- **Enter** aciona o Continuar (quando liberado) e **Esc** cancela. As regras de segurança e a auditoria no log não mudaram.

**O que a cópia faz, por dentro (para você confiar nela)**
- Copia para uma pasta temporária dentro do destino e confere o **SHA-256** de cada arquivo.
- Move o que já existia no destino para um backup, coloca os arquivos novos e, **se algo falhar, desfaz tudo**,
  restaurando o que estava antes.
- Só então apaga da origem **os ZIPs que foram copiados e não mudaram** desde a cópia. A pasta `comandosCMD` é sempre
  preservada. O que não for ZIP continua na origem e é listado na janela (use [Limpar uma versão](#limpar-uma-versão), se quiser removê-los).
- Se a origem mudar durante a cópia, ela falha e nada é alterado no destino.
- ZIPs que já estavam no destino e não fazem parte desta cópia **não são apagados**; a janela os lista.

---

## Limpar uma versão

Esvazia a pasta **Local** ou **Cloud** da versão, mantendo a pasta **`comandosCMD`** (com o BAT de fechamento) e tudo o
que há dentro dela. A pasta da versão continua existindo. Serve, por exemplo, para tirar da origem o que sobrou
depois de uma cópia.

**Como usar.** Na tabela, selecione a versão e use **Ações ⋯ → Limpar pasta: Local / Cloud** (ou botão direito na linha →
**Limpar pasta: Local / Cloud**). Não há botões de limpar na própria linha, para evitar cliques sem querer.

O app mostra o que vai ser apagado (arquivos, pastas e tamanho) e pede confirmação. **Não dá para desfazer.**

**Proteções**
- Só limpa pasta que esteja **diretamente dentro da pasta raiz de geração**. A própria raiz, pastas mais fundas e
  qualquer outro lugar são recusados.
- Não limpa enquanto a versão tem **build em andamento** no Jenkins (ele escreve na pasta) nem durante um
  **fechamento** na fila ou rodando.
- Usa a mesma **trava por pasta** do fechamento e da cópia: se outro operador está usando a pasta, o app avisa quem é
  e não limpa.
- Atalhos de pasta (links) são removidos sem apagar o que eles apontam.
- Arquivo somente leitura é apagado normalmente. Se algum item estiver **em uso** ou sem permissão, ele fica, a
  limpeza segue com o resto e o app lista o que não foi apagado.
- A limpeza fica registrada no log (usuário, pasta, quantos arquivos e pastas, falhas). Depois dela, a coluna
  **Fechamento** daquela pasta volta a ficar vazia.

---

## Coluna Destino

Nas versões **prontas para copiar** (geradas e com a pasta Local ou Cloud já em ZIP), a coluna **Destino** mostra, sem copiar nada, em qual subpasta de rede cada uma vai cair:

- `Local ✓ 74.150\...`: uma pasta de destino encontrada (a dica tem o caminho completo).
- `⚠ 2 destinos`: há mais de uma pasta com o nome; ao copiar você escolhe.
- `✗ sem pasta de destino`: não existe; a dica avisa que a cópia vai propor criá-la em `_VERSOES_INDIVIDUAIS`.
- `✗ destino inacessível`: a rede não respondeu.

Nas pastas de rede as versões novas não têm o `379.` e usam `_` no cliente (`379.48.2.30.74.111.196` → `48.2.30.74_111_196_LOCAL` / `_CLOUD`); a busca aceita os dois nomes, na coluna e na janela Copiar. A busca é a mesma da janela Copiar, só lê as pastas, roda em segundo plano com cache e se atualiza ao abrir, após varredura/fechamento e a cada 5 minutos. Em telas estreitas (menos de 1100 px) a coluna some, e Início/Término/Hora só aparecem em telas largas.

## Última release de cada versão

Na janela **Copiar** vale a regra: a **última release** de cada versão vai para a pasta **VERSOES**; as anteriores vão para **_VERSOES_INDIVIDUAIS**. Em `379.48.2.30.74.150.100.21`, o `.21` é o build e `379.48.2.30.74.150.100` é a versão; a última release é o maior build entre os jobs do Jenkins com esse prefixo (`_CLOUD`/`_LOCAL` são ignorados).

- A janela consulta o Jenkins (só leitura, até 15 s) e mostra se a pasta é a última release e para onde deve ir.
- Destino existente na contramão fica marcado com ⚠ e vai para o fim da lista; nada é bloqueado.
- Destino inexistente: a última release é proposta ao lado das releases anteriores em VERSOES (se não achar, em _VERSOES_INDIVIDUAIS, com aviso); as demais em _VERSOES_INDIVIDUAIS.
- Sem build no nome (cópias específicas), Jenkins sem URL ou fora do ar: a janela funciona como antes e avisa que a regra não foi aplicada.
- Mover releases antigas que já estão em VERSOES não faz parte desta regra.
- O **Resumo** tem a seção **Releases**: no período escolhido, quantas versões tiveram a última release gerada e quantas releases anteriores, e uma tabela por versão (última release, quantas foram geradas e o destino de cada uma). A lista de jobs vem do Jenkins em segundo plano (15 s, só leitura); sem Jenkins, a última release é estimada pelo que foi gerado no período e a seção avisa.
- A coluna **Destino** da lista usa a mesma regra (jobs do Jenkins com cache de 10 min): `✓` quando a pasta está onde a regra manda, `⚠ … · não é a última` / `⚠ … · é a última release` quando está no lugar errado; a dica explica. Sem Jenkins, a coluna funciona como antes.

## Ignorar cópia por cliente ou versão

Em **Configurações → Copiar: avisar que a cópia deve ser ignorada**, cadastre regras no formato `trecho = rótulo`, por exemplo `74.150.100 = Mazza` ou `40.05 = Cópia específica` (o rótulo é opcional). O trecho casa por partes inteiras do nome da versão, sem importar zeros à esquerda (`40.05` casa com `379.48.2.40.5`; `74.150.100` não casa com `174.150.100`; `_CLOUD`/`_LOCAL` são ignorados).

Quando a versão casa com uma regra, a janela **Copiar** mostra no topo "Esta cópia está marcada para ser ignorada: Mazza (regra 74.150.100)" e grava o aviso no log de auditoria. É só um aviso: nada é bloqueado e a coluna Destino não muda.

## Scripts DDL pendentes em arquivo

A cada relatório de DDL com pendência, o monitor grava ao lado dele uma pasta `AAAA-MM-DD_HHmm_scripts` (em `reports`) com **um `.sql` por banco modelo**. Cada arquivo tem o `USE` do banco e, por req, um bloco entre `-- >>> REQ n` e `-- <<< REQ n` com versão, revisão, autor, o que está pendente e os comandos DDL (o comando completo do script; se um `ALTER` tem partes já aplicadas, confira antes de rodar). Se a alteração no Diário não está baixada, o bloco avisa que o DDL pode mudar. O aviso de DDL cita a pasta.

A **Conferência de DDL** (Consultas → Conferência de DDL) tem o campo **Requisito** (Enter ou Ctrl+Enter explica; o botão ▾ lista os últimos consultados nesta sessão; a dica *Nº do req* aparece dentro do campo). A contagem de cada aba fica no título dela, e a coluna de objetos estica para a tabela caber sem rolar e as ações **Explicar** e **Gerar ▾** (menu com *Gerar script deste requisito* e *Gerar todos pendentes*). **Ignorar este requisito…** fica na aba Resultado (abre uma janelinha com pasta e motivo). Enquanto uma operação roda há barra de progresso e **Cancelar**, e os botões ficam desligados. Os avisos aparecem numa faixa colorida perto da ação (com **Abrir pasta** depois de gerar). Acima das abas, **cartões** mostram quantos requisitos estão pendentes, aplicados e ignorados (clicar leva à aba). A área de baixo tem quatro abas (com a contagem; um ponto amarelo marca pendências):

- **Resultado**: uma etiqueta com a situação do req (pendente, tudo aplicado, ignorado, sem script, sem commit...) e um **cartão por pasta de versão**, com o banco, as contagens (pendentes, aplicados, para conferir à mão) e os objetos pendentes. Abaixo vem o **próximo passo** (*Gerar script deste requisito*, *Ver em Aplicados*, *Ir para Ignorados* ou a orientação de conferir à mão). O texto completo da análise fica num bloco recolhível, para copiar; no rodapé ficam **Copiar resumo** e o menu **Mais ▾** (*Copiar resultado* e *Abrir pasta do último script*). Depois de **Gerar**, um cartão mostra a pasta e cada `.sql` (tamanho e número aproximado de comandos), com **Abrir arquivo**, **Copiar caminho** e **Abrir pasta**; o app só grava o arquivo, para você revisar e rodar no Workbench.
- **Não aplicados** e **Aplicados**: tabelas com req, versão e banco em etiquetas, objetos (os dois primeiros e "+N"), autor e data, com **busca** (Ctrl+F). Embaixo, o **detalhe** da linha com a lista completa de objetos; em *Não aplicados* há Explicar, Gerar script deste req e Ignorar para a linha escolhida, e em *Aplicados* o Explicar. Clique duplo também explica.
- **Ignorados**: tabela com req, pasta, motivo e data, com **busca** (Ctrl+F) e contagem. Selecione um ou vários e use **Voltar a conferir** (ou **Delete**), com **Desfazer** por 10 segundos. Ao ignorar, a faixa oferece **Desfazer** por 15 segundos, que devolve o req ao acompanhamento do jeito que estava.
- **Filtros e exportação** (*Não aplicados* e *Aplicados*): botões por banco, com a contagem, quando há mais de um banco; os pendentes aparecem do mais antigo ao mais novo. O menu **Copiar e exportar ▾** (copiar linhas selecionadas, copiar nº dos req, copiar detalhe e **Exportar CSV…** da lista mostrada, com filtro e busca) só grava o que você escolher. O filtro ligado aparece com ✓ e fundo suave. Em *Não aplicados* dá para selecionar várias linhas e **Ignorar N…**, em lote, com um só motivo (cada req é ignorado só na pasta da sua linha) e **Desfazer** por 15 segundos.
- **Resumo e idade**: numa linha com o botão **Ver os mais antigos**, uma frase ("12 não aplicados em 3 bancos · o mais antigo tem 9 dias · …") e o botão **Ver os mais antigos**. Em *Não aplicados* a coluna **Idade** mostra "hoje", "ontem" ou "há N dias" (amarelo com mais de 3 dias, vermelho com mais de 7).
- **Busca e atalhos**: as buscas têm dica dentro do campo e, quando o filtro esvazia a tabela, aparece **Limpar filtros**. Além do texto livre, `req:`, `banco:`, `autor:`, `versão:` e `objeto:`. Os atalhos **Hoje**, **Meus** (usa o usuário SVN da Consulta SVN), **Atrasados** (só em Não aplicados) e **Sem autor** mostram a contagem. **Agrupar** por requisito, versão ou banco (cabeçalhos recolhem; vale para as duas abas até fechar o app).
- **Em lote**: em *Não aplicados*, **Gerar scripts (N)** gera um `.sql` por requisito selecionado e **Copiar nº dos req** (no menu Copiar e exportar) copia "1234, 1240" para o chat. Só grava arquivos e texto; nada roda no banco.
- **Resultado e detalhe**: cada pasta ganha uma etiqueta (Não aplicado, Conferir à mão, Aplicado, Sem DDL), **Copiar resumo** (uma linha por pasta) e **Copiar detalhe** nas abas. Com a janela em 1300 px ou mais, a tabela fica à esquerda e o detalhe à direita, com divisor arrastável.
- **Campo do requisito**: aceita colar "Req 12345", "Req.: 12345" ou "#12345" (vira 12345), mostra o erro ao sair do campo, tem **✕** para limpar e botões com os últimos 5 requisitos. Durante a conferência o rodapé mostra os segundos correndo e, no fim, "conferido às HH:mm em N s".
- **Ajuda**: o botão **?** explica as abas e os atalhos. A janela lembra a aba e o tamanho enquanto o app está aberto.

**Teclado:** **F5** (ou o botão **Atualizar**) relê os acompanhamentos e o rodapé mostra a hora; **Ctrl+1** a **Ctrl+4** trocam de aba; **Delete** na lista de ignorados volta a conferir.

Detalhes das ações:

Em **Consultas → Conferência de DDL**:

- **Gerar script**: digite o req e o app confere em cada pasta de versão (só leitura) e grava o `.sql` dos pendentes por banco em `reports\manual\<data>_req<N>_scripts`, abrindo a pasta. Serve para req que já foi avisado e não gera relatório novo.
- **Script na tela:** depois de gerar, o cartão mostra cada `.sql` com **Ver script** (conteúdo na própria janela, até 60 mil caracteres; abre sozinho quando há um arquivo só) e **Copiar script** (o arquivo inteiro). É só leitura do arquivo recém-gravado; nada é executado no banco.
- **Gerar todos pendentes**: confere de uma vez todos os reqs que o monitor tem como não aplicados e grava um `.sql` por banco com todos juntos (`reports\manual\<data>_pendentes_scripts`). Os reqs ficam na **ordem do commit** (revisão mais antiga primeiro); dentro de cada req vale a ordem do Diário (Scripts Antes do DDL, DDL, Scripts Após o DDL). Comandos que o monitor não consegue conferir (INSERT, UPDATE etc.) entram **comentados** com "CONFERIR A MAO": descomente só se ainda não foram rodados.
- **Acompanhamento**: lista o que **ainda não foi aplicado** (req, versão, banco, objetos) e o que **já foi aplicado** nos últimos 90 dias (o monitor registra a data em que percebe que o script pendente foi aplicado).

**Velocidade:** a busca do req no SVN (`svn log --search`, que anda pelo histórico inteiro da pasta) fica guardada por 5 minutos: Explicar e depois Gerar script do mesmo req, ou gerar de novo, não repetem a busca. **Gerar todos pendentes** não busca no SVN (usa as pastas que o monitor já acompanha para cada req) e confere até 3 reqs ao mesmo tempo, mantendo a ordem do commit. Explicar e Gerar script consultam o SVN em até 4 pastas ao mesmo tempo, leem cada banco modelo uma vez só (todos os bancos em paralelo) e guardam a lista de bancos do MySQL por 5 minutos. O Explicar termina com a linha "Tempo: X s (consulta ao SVN: Y s)".

Na lista de monitoramentos, a coluna **DDL** mostra um **!** nas versões com script ainda não aplicado; a dica lista req, banco e objetos e o clique abre a Conferência de DDL naquele req. O **!** vale só para a revisão cujo commit tem o req pendente; a linha-pai de um grupo recolhido mostra um **!** apagado quando outra revisão do grupo tem script pendente.

O arquivo é só para rodar manualmente no Workbench: o monitor nunca o executa nem altera banco. **Decisão:** por ora o app não roda nada sozinho no banco, nem manual nem automático; qualquer execução (mesmo com acompanhamento) só será criada se for pedida de novo. Os marcadores por req deixam o formato pronto para uma execução automatizada com acompanhamento no futuro. A coluna **Autor** da lista foi alargada para caber nomes como `scheila.dornelles`.

## Fechamento automático

Marque **Fechar a versão automaticamente ao gerar** (seção GERAÇÃO). Aí, a cada versão que passa para **Gerado**:

1. o fechamento começa sozinho, nas **duas pastas** da versão (Local e Cloud, as que existirem), na instância que está
   monitorando;
2. ao concluir cada uma com sucesso, o app **pergunta** *"Iniciar a cópia agora?"* (uma pergunta para a Local e outra
   para a Cloud). Se responder **Sim**, abre a janela de cópia com todas as validações de sempre.

A **cópia nunca começa sozinha**, porque ela apaga os ZIPs da origem. Se a janela estiver na bandeja, a pergunta
aguarda e aparece quando você abrir o app.

Só fecham automaticamente as versões que terminaram nos últimos 30 minutos, e cada linha tenta uma única vez. Ligar a
opção não fecha o histórico antigo. Se o fechamento automático for bloqueado (por exemplo, ZIP com nome errado ou
projeto em uso), o app mostra o motivo.

---

## Vários operadores no mesmo servidor

Cada usuário do Windows abre o seu próprio Monitor SVN, com a sua lista. Sem cuidado, os dois consultariam o SVN e
disparariam o **mesmo build** no Jenkins, e um abortaria o do outro. Para evitar isso, só **uma instância por vez
monitora**; as outras ficam em **somente leitura**.

**Configuração (em cada operador, uma vez):**

1. No painel **Monitorar**, seção **GERAÇÃO**, preencha **Pasta de controle (vários operadores)** com a pasta de rede
   compartilhada, por exemplo `\\citel-fileserve\Modem\_CONTROLE_VARREDURA`. Ao sair do campo, o app salva e avisa que a
   mudança só vale depois de reabrir (e alerta se não conseguir acessar a pasta agora).
2. Feche e abra o Monitor SVN de novo.
3. Confira a **senha do Jenkins** no seu usuário (ela é protegida por usuário do Windows, então cada operador precisa
   ter a sua).

Para desligar o recurso, apague o conteúdo do campo e reabra o app.

**Como funciona**
- Quem abrir primeiro passa a **monitorar**. O título da janela fica *Monitor SVN*.
- Os outros ficam em **somente leitura**: o título vira *Monitor SVN — somente leitura*, o texto da barra de status
  mostra quem está monitorando, e *Forçar monitoramento*, *Reprocessar* e a verificação automática ficam bloqueados.
  Eles continuam vendo a lista (atualizada a cada ciclo) e **podem fechar e copiar versões normalmente**.
- Se quem monitora fechar o app, o papel é liberado na hora. Se o programa ou a rede cair, outra instância assume em
  até 3 minutos. Nada é disparado em dobro, porque quem assume continua do histórico que o outro publicou.
- Fechamento e cópia usam uma **trava por pasta** (`.varredura.lock`): se outro operador está fechando ou copiando a
  mesma versão, você vê quem é e desde quando, e a ação é bloqueada. A trava expira sozinha em 3 minutos se o programa
  que a segurava fechar de forma inesperada.
- O padrão de arquivos e a memória de ZIPs ficam nessa mesma pasta e são **compartilhados**: o que um operador
  aprende vale para todos.

Se a pasta de controle estiver indisponível, a instância fica em somente leitura, em vez de arriscar um build duplicado.
Deixar o campo **Pasta de controle** vazio desliga o recurso (a instância sempre monitora, como antes).

Se as versões também ficam em outras pastas de rede, além das duas padrão, inclua-as em **Destinos de cópia extras**
(botão verde **+**; o vermelho remove). Digite o caminho completo, como `\\servidor\pasta`. Esse campo vale na hora, sem
reabrir o app, e cada operador tem a sua lista.

---

## Avisos, Modelos e Resumo

- **Avisos** (botão no topo): manda aviso por **e-mail** e/ou **Google Chat** quando uma versão termina com erro ou
  passa do tempo, com mensagem personalizável. Dá para incluir também as versões geradas com sucesso. Os mesmos avisos
  aparecem no balão da bandeja. Os botões **Testar e-mail** e **Testar Chat** da janela enviam uma mensagem de
  exemplo com a configuração da tela, antes de salvar.
  - **Layout.** Abas E-mail e Google Chat, cada uma com selo Ativado/Desativado e o botão de teste com o resultado ao
    lado (vira "Testando…" durante o envio). A opção de avisar também os sucessos fica numa linha "Todos os canais" acima das abas. Canal desativado fica esmaecido e mostra "Desativado: os campos continuam editáveis, mas nada é enviado" (dá para configurar antes de ligar). O título vira "Avisos — alterado" enquanto há mudança não salva. Textos de no mínimo 12,5 px. A senha do SMTP e o webhook têm
    botão de olho. Porta, e-mails e webhook são conferidos ao sair do campo (só avisa; o Salvar mantém as regras).
    Os campos do modelo se inserem com um clique. **Ctrl+S** salva e **Esc** cancela.
  - **Modelo da linha.** Cada aviso é uma linha montada por um modelo, com campos entre chaves: `{versao}`,
    `{revisao}`, `{autor}`, `{tipo}`, `{situacao}`, `{responsavel}`, `{tempo}`, `{hora}`, `{maquina}`, `{link}` e
    `{erro}` (o trecho do erro em uma linha, até 200 caracteres). Um trecho entre colchetes só aparece se todos os
    seus campos tiverem valor. O modelo padrão inclui o erro e o link do build; quem já salvou um modelo próprio
    continua com ele.
  - **Reenvio.** Os avisos passam por uma fila: se o envio falhar (rede, SMTP fora, limite do Chat), o app tenta
    de novo depois de 2, 4, 8, 16 e 30 minutos e desiste após 6 tentativas ou 6 horas, quando aparece uma faixa com o
    motivo. Falha que repetir não resolve (configuração inválida, endereço recusado, webhook que não existe mais)
    não é repetida. A fila fica só na memória: fechar o app com envios pendentes os descarta.
  - **Chat por versão.** Cada versão vira uma mensagem separada, na mesma conversa (*thread*) do espaço. Erro, demora
    e sucesso da mesma versão ficam juntos. Em espaço sem threads, chegam como mensagem normal.
  - **Vigia do monitor.** Se, de segunda a sexta, das 7h às 19h, passar 2 horas (ou 2 intervalos, se maior) sem uma
    varredura completa (SVN inacessível, rede caída), o app avisa uma vez pela faixa, pelo log, por e-mail e pelo
    Chat. Uma varredura completa rearma o aviso. Ao abrir o app, a contagem começa na abertura.
  - **E-mail.** O envio usa STARTTLS (normalmente a porta 587). SSL implícito, como na porta 465, não é suportado.
- **Modelos**: lista as libs de cada job-modelo do Jenkins e permite **incluir** ou **remover** uma lib nos modelos.
  - Com até 5 modelos, eles aparecem como botões com a quantidade de libs de cada um; com mais, numa lista suspensa. O caminho da pasta do modelo aparece no alto, com **Abrir pasta**.
  - A lista é ordenada, tem **busca** (**Ctrl+F**, mostra "N de M libs" e destaca o trecho) e **Copiar nome** (duplo clique ou **Ctrl+C**). **Delete** ou **Enter** na lib selecionada abre a remoção já com ela escolhida.
  - Se a pasta do modelo não puder ser lida, uma faixa mostra o motivo com **Tentar de novo**. A janela é redimensionável.
  - **Visual:** o modelo escolhido aparece com ✓ e fundo suave; o cartão mostra **Abrir pasta** e um menu **Mais ▾** (copiar caminho e atualizar, F5); o rodapé tem **Copiar ▾** (nome ou lista), **Remover lib…** e **Incluir lib…**; **Comparar com outro modelo** começa recolhido e mostra "✓ Comparando com X" quando ativo; a busca mostra a dica "Buscar lib (Ctrl+F)"; textos de no mínimo 12,5 px.
  - **Ícone do .exe:** os tamanhos pequenos (16 e 24 px, barra de tarefas, Alt+Tab e bandeja) mostram um "S" grande com o selo verde, para ficar legível; os maiores mantêm "SVN" e o pulso.
  - **Cartão do modelo:** pasta, selo de acesso ("✓ Acessível · 230 ms" ou "✗ Sem acesso"), "lido às 14:32 · arquivo alterado em 12/01 09:10", **Abrir pasta**, **Copiar caminho** e **Atualizar** (**F5**). A leitura é feita fora da tela, com progresso e **Cancelar leitura**; o erro explica a causa provável (pasta inexistente, `.bat` ausente ou duplicado, sem permissão, rede sem resposta).
  - **Comparar com outro modelo** (com 2 ou mais modelos): "N só neste · M só em X · K em comum", marcas "só neste" / "só em X" na lista (as que faltam aparecem em cinza, só para ler) e **Só as diferentes**. Só lê as pastas.
  - **Lista:** seleção múltipla com **Copiar nomes** (um por linha), **Copiar lista** (**Ctrl+Shift+C**), ordem A→Z / Z→A, busca com várias palavras (todas precisam aparecer), **✕** para limpar, **↓** vai para a lista e **Recentes ▾** guarda as últimas buscas da sessão. O botão direito oferece **Copiar nome(s)**, **Remover lib…**, **Em quais modelos existe?** e, nas libs que só existem no outro modelo, **Incluir neste modelo…**.
  - **Incluir/Remover:** **Ctrl+N** abre a inclusão, já com o nome da área de transferência se parecer o nome de uma lib que o modelo ainda não tem. Depois de gravar, a lista é relida, rola até a lib e um aviso oferece **Desfazer**, que só reabre a janela oposta já preenchida (nada é executado sozinho). As setas trocam de modelo nos botões de modelo, e a janela lembra tamanho e posição até fechar o app.
  - Esta janela só lê as pastas dos modelos; quem grava continua sendo Incluir/Remover lib, com confirmação, backup e atualização do Jenkins.
  - **Incluir lib** tem quatro seções numeradas: **Lib** (nome validado ao sair do campo e **Tipo** em botões: Cartões, Boletos, Tintas, Outro), **Pastas** (calculadas e travadas, só editáveis em "Outro", com **Procurar…**), **Onde aplicar** (modelos em botões com contador, **Marcar todos**, **Limpar** e busca quando há mais de 8; versões de hoje; atualizar o job no Jenkins) e **Conferir**.
  - A prévia mostra quantos destinos serão alterados, já têm a lib ou deram erro, com uma linha por destino e o detalhe ao selecionar (**Copiar prévia**). Se algo mudar depois da prévia, aparece o aviso "prévia desatualizada" e o **Aplicar** só libera após visualizar de novo. Atalhos: **F5** visualiza, **Ctrl+Enter** aplica, **Esc** fecha.
  - Há barra de progresso ("Planejando N de M") com **Cancelar** na visualização; durante a gravação a janela não fecha. O resultado aparece num banner com **Abrir pasta de backups** e **Copiar caminho**. A confirmação antes de gravar, o backup dos originais e a reversão do Jenkins em caso de falha continuam iguais. Sem URL do Jenkins configurada, a opção de atualizar o job fica desabilitada.
  - **Remover lib** segue o mesmo padrão, em três seções: **Lib a remover** (nome em destaque com **Copiar nome**, lista do que sai e o aviso de que não apaga a DLL nem o projeto no SVN), **Onde remover** (modelos em botões, versões de hoje, Jenkins) e **Conferir** (contadores "Será alterado / Não tem a lib / Erro", uma linha por destino e **Copiar prévia**). Se a lib não estiver em nenhum destino marcado, um aviso diz que não há o que remover. O botão **Remover** é vermelho e só libera após a prévia; os atalhos são os mesmos (**F5**, **Ctrl+Enter**, **Esc**). A confirmação, o backup dos originais (inclusive o `.cmd`) e a reversão do Jenkins continuam iguais.
  - **Novidades em Incluir e Remover lib:** o rodapé mostra as pendências ("✓ nome válido · ✓ 3 destinos · ✗ falta visualizar"), o botão desligado explica o motivo e cada seção ganha ✓ quando concluída. Os modelos aparecem em **grupos** recolhíveis (pela família do nome, com Marcar/Limpar por grupo), a última escolha fica lembrada na sessão e há **Marcar onde falta** (Incluir) e **Marcar onde existe** (Remover). A **prévia** tem a lista de destinos à esquerda e o **diff** à direita (+ verde, − vermelho, contagem "+3 −1" por destino) e o filtro **Só os que mudam**. A confirmação resume destinos, Jenkins e backup; no Remover, com o Jenkins marcado, é preciso **digitar o nome da lib**. O nome é validado enquanto se digita (avisa "já existe em N modelos" e nomes parecidos). Depois de gravar: **Copiar relatório**, **Como restaurar** (só explica; não restaura sozinho) e a lista "Últimas alterações nesta sessão". **Ctrl+A** marca todos os modelos. Nada muda no que é gravado.
  - **Ajustes de layout:** as duas janelas têm 900 px de largura (até caber na tela). Em *Incluir lib*, as pastas calculadas ficam recolhidas atrás de **Ver pastas ▾** (abertas só no tipo "Outro"). O tipo e os modelos escolhidos aparecem com ✓ e fundo suave (o botão azul é só o Aplicar; no Remover, o vermelho é só o Remover). **Marcar ▾** reúne Todos os visíveis, Nenhum e **Onde falta a lib** (no Remover, **Onde existe a lib**). **Copiar prévia** fica na linha do "Só os que mudam", e os atalhos (F5, Ctrl+Enter, Ctrl+A) ficam no tooltip do rodapé. No *Remover lib* há **Trocar a lib**, uma lista das libs encontradas nos modelos; ao trocar, a prévia fica desatualizada e a confirmação usa a nova lib.
  - **Várias libs de uma vez (Incluir lib):** o campo do nome aceita uma lib por linha (ou lista separada por vírgula/espaço), com o mesmo Tipo para todas; cada nome é validado, a prévia mostra "modelo · lib" e a gravação é feita lib por lib: as que dão certo ficam gravadas, as que falham são listadas com o motivo (e as outras continuam). No tipo "Outro" é uma lib por vez. O Remover lib continua com uma lib por vez.
- **Resumo**: totais, taxa de erro e tempos médios do histórico (guardado por 90 dias).
  - **Indicadores** no topo, em duas linhas de três (Commits, Gerados, Erros com a taxa, Em andamento, Tempo de geração e Commit até pronto). A cor fica só no número (vermelho em Erros quando há erro, verde em Gerados) e sempre vem com texto, para a cor não ser a única informação. Os quatro primeiros abrem a lista de commits e levam uma seta ▸. O período, o modo do gráfico e o filtro de releases escolhidos aparecem com ✓ e fundo suave; **Copiar resumo** é o botão principal do rodapé. Os textos têm no mínimo 12 px.
  - **Período** em botões: Hoje, 7, 30 e 90 dias.
  - **Gráfico** de commits por dia com o dia de hoje destacado e contagens na legenda; **Por dia** e **Por autor** lado a lado (autor com barra da taxa de erro; clique no título da coluna para ordenar).
  - **Releases** com etiqueta "Última gerada" / "Só anteriores" e o destino de cada release.
  - **Comparação:** cada indicador (Commits, Gerados, Erros e os dois tempos) mostra a variação contra o período anterior de mesmo tamanho ("▲ 12% vs. 7 dias antes"); verde é melhora e vermelho é piora, sempre com a seta e o número. Só aparece quando o histórico cobre o período anterior inteiro.
  - **Clique nos indicadores** (Commits, Gerados, Erros, Em andamento): abre a lista dos commits do grupo, com **Copiar lista**, **Copiar revisão** e **Abrir no Jenkins**.
  - **Período** também em **Escolher…**: de/até dentro dos 90 dias de histórico. As teclas **1** a **4** trocam entre os períodos prontos.
  - **Gráfico** com linhas de grade, eixo com início/meio/fim e alternância **Commits / Só erros**; clicar numa barra seleciona o dia na tabela. **Por dia** destaca o dia com mais erros; **Por autor** tem busca (**Ctrl+F**); ambas mostram o total e uma mensagem quando vazias.
  - **Releases** com filtro *Todas / Última gerada / Só anteriores* (com contagem), busca por versão e **Tentar de novo** se a consulta ao Jenkins falhar.
  - **Exportar ▾** (**Ctrl+E**): commits do período, resumo por dia ou resumo por autor, em CSV. **Copiar resumo** (**Ctrl+C**) copia os indicadores em texto. O resultado aparece num aviso na janela, com **Abrir pasta** e **Copiar caminho**. **Atualizar** (**F5**) relê o histórico e consulta o Jenkins; o rodapé mostra a hora da atualização.
  - **Frase do período** no topo ("30 commits, 2 erros (taxa 6,7%), tempo médio 14 min. 3 commits a mais que 7 dias antes.") e pontos de atenção: pior dia, autor com mais erros, quantos em andamento.
  - **Cartões** com mini linha da evolução diária (Commits, Gerados, Erros) e a variação com a palavra "(melhor)" ou "(pior)".
  - **Gráfico:** caixa **Comparar com o período anterior** (linha tracejada, só quando o histórico cobre esse período), linha da média, várias datas no eixo, barras navegáveis por teclado (**← →**, **Enter** abre o dia).
  - **Tabelas:** **Só com erro** nos autores; **duplo clique** ou **Enter** numa linha de dia ou de autor abre os commits dela no painel de detalhe; botão direito copia a linha (e nas releases, a versão).
  - **Copiar resumo** (**Ctrl+C**) abre uma prévia com opções (por dia, por autor, releases) e os botões **Tabela por dia / por autor** (separadas por TAB, para colar no Excel). O CSV leva o período no nome e o menu **Exportar** lista os últimos 5 arquivos salvos.
  - **Teclado:** com foco nos períodos, **← →** trocam; **5** abre *Escolher…*. O período escolhido é lembrado até fechar o app. Em janela estreita (menos de 900 px) as tabelas ficam uma sobre a outra.
  - Tudo só lê o histórico local (e a lista de jobs do Jenkins); o único arquivo gravado é o CSV que você escolhe exportar.
  - A janela é redimensionável e rola; tem nomes para leitor de tela.
- **Consultas** (menu no topo): [Consulta SVN](#consulta-svn) e [Scripts a rodar](#scripts-a-rodar).
- **Sobre**: versão do programa (muda a cada publicação).

---

## Problemas comuns

| O que aparece | O que fazer |
|---|---|
| *Fechamento não iniciado: N ZIP(s) com nome incorreto* | Algum `.zip` tem nome diferente do arquivo dentro dele (por exemplo, `autcom_novo.zip` contendo `autcom.exe`). Renomeie o ZIP. |
| *Fechamento não iniciado: BAT não encontrado* | A pasta da versão não tem `comandosCMD\_FechamentoArquivos.bat`. Veja se o build gerou a pasta corretamente. |
| *Projeto em uso: … em andamento por fulano desde …* | Outro operador está fechando ou copiando a mesma versão. Espere terminar. Se o programa dele caiu, a trava expira em 3 minutos. |
| Fechamento terminou em **Erro: N arquivo(s) não compactado(s)** | O BAT não compactou tudo. Abra o log do fechamento (veja abaixo) e rode de novo. Se o aviso trouxer `codigo_bat=-1073741510`, o BAT foi interrompido por fora (Ctrl+C, console fechado ou sessão encerrada). |
| **Cancelado** | Os arquivos sobraram na pasta. Feche a versão de novo. |
| *Nenhum destino de rede configurado foi encontrado* | O app não alcança as pastas de rede. Confira a conexão com o servidor de arquivos. |
| *Não foi encontrada pasta de destino…* | Não há pasta com o nome da versão. Se for uma versão normal, a janela oferece criar; cópias específicas de 5 partes não têm essa regra e precisam do destino já existente. |
| Cópia bloqueada em **Status do projeto** | Falta um arquivo do padrão da versão, ou a versão dele está errada. A janela diz qual. |
| Cópia bloqueada em **Limite Local / Cloud** | O tamanho do Autcom não bate com o tipo da cópia (Local abaixo de 100 MB, Cloud a partir de 150 MB). Veja se a cópia certa foi escolhida. |
| Cópia: *Verificação pós-cópia… alterado na origem* | Um ZIP mudou enquanto era copiado (provavelmente um fechamento ainda rodando). Espere e tente de novo. Nada foi alterado no destino. |
| Título *Monitor SVN — somente leitura* | Outra instância está monitorando. Veja a barra de status. Você ainda pode fechar e copiar. |
| Linha **amarela** | Menos ZIPs que o normal. Confira se não falta arquivo. |
| *Jenkins inacessível: N disparo(s) adiado(s)…* | O app não alcançou o Jenkins (sem conexão ou tempo esgotado). Os disparos ficam Pendentes e são tentados na próxima verificação. Confira a URL e a rede. |
| Linha **Em andamento** com *Na fila do Jenkins: …* | O build ainda não começou. O motivo (por exemplo, aguardando agente livre) vem do Jenkins. |
| Erro *Jenkins: build #N terminou como FAILURE (sem erro.txt)…* | O build falhou antes de escrever o `erro.txt`. O motivo, tirado do console, vem depois da frase. Para ver o console inteiro, use **Abrir no Jenkins**. |
| Aviso por e-mail ou Chat não chegou | Veja o log do dia: cada tentativa falha é registrada, com a hora da próxima. Use **Testar e-mail** / **Testar Chat** em **Avisos**. Se o app foi fechado com envio pendente, o aviso se perdeu. |
| Nada acontece / mensagem estranha | Veja o log do dia (próxima seção). |

---

## Onde ficam os dados e os logs

Tudo fica em `%APPDATA%\MonitorSVN` (ou na pasta indicada pela variável de ambiente `MONITORSVN_DATA`).

| Arquivo | Para quê |
|---|---|
| `settings.json` | Configurações, o intervalo da varredura (`ScanIntervalMinutes`), a pasta e as versões da tela Scripts a rodar (`ScriptsRoot`, `ScriptsFolders`, `ScriptsSubfolder`) e do banco modelo (`MySqlHost`, `MySqlPort`, `MySqlUser`, `MySqlDatabase`, o banco de cada versão em `ScriptsDatabases`, `ScriptsSuggestDatabase`, `ScriptsCompareNullDefault`, `ScriptsCheckData`), `DdlWatchEnabled` (conferência dos scripts DDL a cada varredura) e a última revisão lida de cada diretório (`LastRevisions`). Senhas (Jenkins, SMTP, MySQL) e o endereço do webhook do Chat ficam protegidos pelo Windows, nunca em texto puro. |
| `entries.json` | Histórico da tabela (90 dias), com o item da fila e o número do build no Jenkins de cada linha. |
| `scripts_rodados.json` | Scripts que você marcou como rodados na tela Scripts a rodar (servidor, banco, nome, tamanho e data). Só deste computador. |
| `logs\monitorsvn-AAAAMMDD.log` | Log do dia. Registra também cada fechamento e cópia (com usuário, origem, destino e SHA-256). Apagado após 30 dias. |
| `logs\fechamentos_bat\<versão>_<data>.log` | Saída do BAT de cada fechamento. Apagado após 90 dias, ao abrir o app. |

Na **pasta de controle** (quando configurada), ficam os arquivos compartilhados:

| Arquivo | Para quê |
|---|---|
| `monitor_svn.lock` | Quem está monitorando. |
| `monitor_svn_estado.json` | Histórico publicado pelo monitor, com a última revisão lida de cada diretório (quem assume o papel continua dali). |
| `project_pattern.json` | Padrão de arquivos de cada versão. |
| `zip_memory.json` | Maior total de ZIPs de cada pasta. |

Sem pasta de controle, os dois últimos ficam na pasta de dados local. Na primeira abertura, se ainda não existir, o app
**importa o `project_pattern.json` do VarreduraSistema** (de `%LOCALAPPDATA%\VarreduraSistema`).

---

## Convivência com o VarreduraSistema

As funções de fechamento e cópia foram portadas do VarreduraSistema e usam os **mesmos formatos de arquivo**
(`.varredura.lock`, `project_pattern.json`, `zip_memory.json`). Os dois sistemas podem rodar ao mesmo tempo: a trava de
projeto vale para ambos, e o padrão e a memória de ZIPs podem ser compartilhados apontando para a mesma pasta.

**Aviso de versão pronta.** Quando uma versão termina (gerada ou com erro), o Monitor SVN acrescenta uma linha JSON ao
arquivo `_monitorsvn_eventos.jsonl`, na **pasta raiz de geração** (nunca dentro da pasta de uma versão, para a
Varredura não o tratar como projeto). O campo `origem` diz de onde veio o resultado: `arquivo` (`concluido.txt` ou
`erro.txt`) ou `jenkins` (o app leu o resultado do build). Eventos com mais de 90 dias saem do arquivo ao abrir o app, e
os que não puderam ser gravados (pasta fora do ar) são regravados depois. Falha ao gravar nunca atrapalha o monitoramento.

O que ainda é exclusivo do VarreduraSistema: o teste de abertura do Autcom, o monitor do banco modelo e a auditoria de
estrutura SQL. O Monitor SVN, em [Scripts a rodar](#scripts-a-rodar), lista os scripts das pastas de versão e confere
os `ADD` de coluna com um banco modelo escolhido, só em leitura; não executa nada no banco.

---

## Para quem desenvolve

Requer o .NET SDK (testado com o 10.0). Não precisa de Visual Studio.

```text
dotnet build MonitorSVN.slnx
dotnet test  MonitorSVN.slnx
dotnet run --project MonitorSVN.Wpf
```

Também abre no Visual Studio 2022/2026 pelo arquivo `MonitorSVN.slnx`.

**Gerar o executável**

```text
publicar.cmd              (duplo clique, ou no terminal)
.\publicar.ps1            (PowerShell)
.\publicar.ps1 -Fechar    (encerra o MonitorSVN aberto em publish\ para poder substituí-lo)
.\publicar.ps1 -SemTestes (pula os testes; não recomendado)
```

Roda os testes (aborta se algum falhar), gera **um único `.exe` autocontido e comprimido** (win-x64, não exige .NET no
destino; a compressão reduz o tamanho e deixa a primeira abertura um pouco mais lenta) e o coloca sempre em `publish\MonitorSVN.exe`. Outros arquivos da pasta `publish` (ex.: `.rar`) não são alterados. A versão
exibida em **Sobre** muda a cada execução (`1.0.AAAAMMDD.HHmm`). No computador de destino basta copiar o `.exe`
(o `.pdb` serve só para depuração).

**Estrutura**

- `MonitorSVN.Wpf/Services`
  - Consulta SVN: `SvnQuery` (consulta livre por revisão ou texto) e `ConsultaSvnWindow` (tela).
  - Monitoramento: `SvnClient`, `SvnLogParser`, `JenkinsClient`, `JobPreparer`, `MonitorService`, `MonitorRole`, `SettingsStore`.
  - Agenda: `ScanSchedule` (intervalo das varreduras) e `ScanWatchdog` (aviso de monitor parado).
  - Avisos: `AlertCollector` (o que avisar), `AlertTemplate` (modelo da linha), `AlertOutbox` (fila com reenvio), `EmailNotifier`, `ChatNotifier`, `VarreduraNotifier` (eventos para o VarreduraSistema).
  - Fechamento: `ClosingRunner` (executa o BAT), `ClosingService` (fila, trava, aprendizado do padrão e memória de ZIPs), `AutoChain`.
  - Cópia: `CopyRules` (regras e validações), `DestinationFinder`, `CopyService` (cópia transacional).
  - Scripts: `ScriptScanner` (varre os `.sql`, marca duplicados, gera CSV e o `.sql` único), `SqlScriptParser` (separa os comandos, com `DELIMITER` e `ALTER` de várias cláusulas), `ScriptChecker` (confere com a estrutura do banco e marca o que se repete entre scripts), `ScriptsRunStore` (registro dos scripts marcados como rodados), `MySqlSchema` (leitura do MySQL, pacote MySqlConnector) e `ScriptsWindow` (tela).
  - Limpeza: `FolderCleaner` (esvazia a pasta da versão, preservando a `comandosCMD`).
  - Compartilhados: `ProjectLock`, `ProjectPattern` e `ProjectAnalyzer` (padrão de arquivos), `ZipMemory`, `ZipNameValidator`, `VersionReader`.
- `MonitorSVN.Wpf/MainWindow.xaml` e `CopyWindow.cs`: telas.
- `MonitorSVN.Tests`: testes (xUnit) das regras de versão, do parser, do fechamento, da cópia, das travas e do padrão.

As regras que escolhem o job-modelo e as versões estão em `Rules`, no `settings.json`.
