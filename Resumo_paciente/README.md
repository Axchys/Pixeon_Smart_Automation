# Evolução IA (WinUI 3) by axchys

> **Aviso.** O Evolução IA não é dispositivo médico. Tudo o que ele gera com IA é um rascunho que o médico precisa ler, conferir e corrigir. A instituição que usa é responsável pela configuração, pela proteção dos dados dos pacientes (LGPD) e pela escolha do serviço de IA.

> **Licença.** Uso livre e não comercial: pode usar, copiar e modificar sem pagar nada. **Vender, cobrar pelo software ou incluí-lo em produto pago é proibido** sem autorização escrita do autor. Veja o arquivo [LICENSE](LICENSE). © 2026 Gustavo Soares Bitencourt (axchys).

O médico busca o paciente pelo registro, prontuário, CPF, CNS ou nome e vê a ficha.
A ficha é só leitura: dá para selecionar e copiar, mas não editar.
Com um clique, o app lê o prontuário, anonimiza os dados e manda para a IA escolhida (ChatGPT, Claude, Gemini ou qualquer API compatível com OpenAI).
A evolução volta no painel da direita, no formato do seu prompt.
O app só faz SELECT, nunca grava no banco.

## Abrir e rodar

1. Abra `App1.slnx` no Visual Studio 2022/2026 com a carga "Desenvolvimento para Windows App SDK / WinUI".
2. Escolha a plataforma **x64** e rode com F5. O perfil de execução é "Evolução IA", sem pacote MSIX.
3. Para distribuir, clique com o botão direito no projeto > Publicar > `win-x64`. Copie a pasta `publish` para os PCs. Não precisa de certificado nem de instalador, porque o runtime do Windows App SDK vai junto. Exige Windows 10 1809 ou mais novo.

## Telas

**Tela principal.** Tem a busca no topo e dois botões: **"Gerar relatório"** (evolução do último atendimento) e **"Histórico completo"** (um relatório com todos os atendimentos, pede confirmação antes). A busca aceita registro, prontuário, CPF, CNS ou nome; se houver homônimos, eles aparecem na própria caixa de busca para escolher. A ficha é um bloco compacto de cerca de 760 px no canto superior esquerdo, na mesma disposição da tela de cadastro do SMART: campos de 24 px, fonte 12, só leitura (dá para selecionar e copiar). Quando um valor não cabe, passar o mouse mostra o texto inteiro. Se o cadastro tem alerta (`pac_alerta`), ele aparece em vermelho na ficha e vai para a IA. Ao gerar, o relatório ocupa o espaço livre à direita, com os botões copiar, ver dados enviados e fechar. Para mudar a largura da ficha, altere `FormWidth` no topo de `Pages/PatientPage.xaml`.

**Configurações** (engrenagem no topo). É uma página no estilo do app Configurações do Windows 11, com seis seções:

- Banco de dados: servidor, login e o botão "Testar conexão".
- Inteligência artificial: provedor, chave e "Carregar" (lista só os modelos liberados para aquela chave).
- Relatório: prescrições e limites (o antigo "Período dos dados" saiu).
- Privacidade: anonimização e exames sigilosos.
- Prompt: o do relatório e o do histórico completo, cada um com "Restaurar o prompt padrão".
- Aparência: tema claro ou escuro.

Nada é aplicado antes de clicar em "Salvar".

As configurações ficam em `%LOCALAPPDATA%\EvolucaoIA\config.json`. A senha e as chaves ficam criptografadas com DPAPI.

## O que foi corrigido em relação ao script e ao prompt

| # | Problema | Solução |
|---|---|---|
| 1 | Conversor de RTF em loop T-SQL pesando a CPU do servidor | O laudo vem cru e é convertido em C# no PC (`RtfToText.cs`) |
| 2 | RTF cortado em 300 mil caracteres, podendo perder o texto | Baixa o laudo inteiro até 3 MB (configurável). Acima disso, avisa "consultar no sistema" |
| 3 | Histórico inteiro por padrão, pesando na rede e na IA | "Gerar relatório" lê só o último atendimento, filtrado no banco pelo número do HSP (ver "Versão 1.1"). Fora desse recorte só vão linhas curtas (CIDs agrupados, internações, cirurgias). O histórico inteiro só com o botão "Histórico completo", com teto de linhas. Há também um teto total de caracteres: os itens mais antigos são resumidos primeiro e as últimas 48h ficam inteiras |
| 4 | Prescrições com view e FOR XML por linha, e sem dose | Uma leitura só. Dose, via e frequência são achadas pelas colunas da `psc`. Prescrições diárias iguais viram uma linha só ("mantida igual em N prescrições") |
| 5 | Busca sem acento varrendo a `pac` sem limite | Só roda em último caso, com TOP 30. Parâmetros `varchar` evitam conversão implícita, que derrubaria o uso do índice |
| 6 | Sem timeout e esperando bloqueios | `READ UNCOMMITTED` (desligável), `LOCK_TIMEOUT` e tempo máximo por consulta |
| 7, 8 | Nome do CID errado (`cid_tip = pdg_tip`, `TOP 1` sem ordem) | Busca o CID pelo código, preferindo CID-10 |
| 9 | Campos de ficha viravam `#1234@5O` | Parser em C# com rótulos editáveis em `campos_formulario.json`. O app avisa quais campos estão sem nome |
| 10 | RTF podia cair na linha errada | O laudo é casado também por OS e item |
| 11 | Não buscava por CPF | Busca por CPF (só dígitos) e por CNS |
| 12 | Ficha incompleta | Convênio, plano, endereço, bairro e cidade por nome, contatos, tipo sanguíneo e óbito. Naturalidade: o app procura a coluna no banco; se não existir, a tela diz isso |
| 13 | SQL montado com texto digitado | Tudo parametrizado |
| 14 | Dados identificáveis indo para a IA | Anonimização (nome, mãe, CPF, CNS, RG, telefones), sem nome de profissionais e sem exames sigilosos. Botão "Ver dados que serão enviados" |
| 15 | Chaves e senha em texto puro | DPAPI |
| 16 | Títulos e numeração inconsistentes no prompt | Corrigidos ("#EXAME FÍSICO", P1 a P5, conduta 1- a 8-) |
| 17 | IA podia copiar o exame físico do exemplo | Regra explícita: sem registro, escreve "NÃO REGISTRADO NO SISTEMA"; o exemplo vale só como formato |
| 18 | Prompt em duas etapas de chat | Uma chamada só: instrução mais dados |
| 19, 20 | MSIX e trimming | Sem pacote, runtime incluído, `PublishTrimmed=false` |

## Ajustes depois do primeiro teste real

| Problema | Solução |
|---|---|
| Paciente sem internação aberta: o período "últimos 30 dias" contava de hoje e não pegava nada | Na 1.1: usa o último atendimento (HSP ou dia ambulatorial). Sem nada aberto e com o último atendimento de outro dia, o app avisa antes de gerar |
| Atendimento de PS ("tratamento") chamado de internação | Marcado como "atendimento/tratamento (não é internação)", na ficha e nos dados enviados |
| CID de causa externa (V, W, X, Y) virava problema | Marcado como causa externa; o prompt manda descrever a lesão como problema e citar o mecanismo |
| CID do cadastro da OS virava diagnóstico | Aparece como "CID DA OS"; só vira problema se o texto clínico confirmar, senão vai com "(CONFERIR)" |
| MCU confundido com receita de alta | Regra no prompt: receita aguda não é MCU; "nega uso de medicação" vale como MCU |
| Laudo guardado em PDF chegava como "PDF" | O app procura o PDF dentro do RTF, nas colunas da `rcl` (primeiro só o tamanho, para não puxar imagens) e, se configurada, numa consulta do TI. O texto é extraído no PC (PdfPig). PDF escaneado vira aviso "consultar no sistema" |
| Campo 7529@28 (64000) sem nome | Campos numéricos da ficha saem no formato normal (64000 vira 64). O 7529@28 ficou como "provável peso em kg (conferir)" |
| "SEM CID: NEGA" listado como diagnóstico | Problemas sem CID e sem conteúdo ("NEGA", "-", etc.) são descartados |

Se você editou o prompt nas configurações, clique em "Restaurar o prompt padrão" para receber as regras novas.

## Exames sugeridos

Depois de gerar o relatório do último atendimento, o botão **Exames sugeridos** fica ativo no painel (no histórico completo ele não aparece). Ao clicar:

1. O app roda a consulta da lista de exames. Ela roda a cada clique, então um exame incluído ou removido na `fdi_exm` já aparece, sem mexer no app.
2. Junto com a lista, em paralelo, o app lê o **penúltimo atendimento** na forma bruta do SQL: as linhas daquele atendimento como vêm do banco, com as fichas traduzidas, sem laudo RTF/PDF e sem contexto. Ele fica guardado por 10 minutos, então "sugerir de novo" não volta ao banco.
3. O app manda para a mesma IA do relatório o prompt do classificador, a lista fechada, as observações sobre a lista, o sexo e a idade, o relatório (do jeito que está na tela, inclusive com as edições do médico), o penúltimo atendimento e os exames já pedidos e ainda sem resultado nos últimos 7 dias. Esses pendentes saem dos dados já lidos para o relatório, sem consulta nova.
4. A IA primeiro decide se o penúltimo atendimento **tem relação** com o atual. Se tiver, usa os dados dele (ex.: creatinina alterada no anterior vira "acompanhamento"). Se não tiver, ignora o anterior e sugere só pelo atual. A conclusão aparece no topo da lista.
5. O app confere a resposta e descarta o que fugir das regras: código que não está na lista, exame "necessário" sem problema (P1, P2...) do #PROBLEMAS, exame que já está pendente e check-up acima de 10. Passando o mouse sobre o aviso, aparece o que foi descartado.
6. As sugestões vêm em **duas listas separadas**:
   - **Mais necessários**: ligados aos problemas do relatório, já marcados, com o problema, o tipo (investigação ou acompanhamento), se veio do atendimento anterior e o motivo.
   - **Check-up**: rastreamento pela idade, pelo sexo e pelas doenças crônicas, desmarcados (não é urgente), com o motivo.

   Logo abaixo, em "Outros exames da lista", fica o resto da lista desmarcado, para o médico acrescentar o que quiser.
7. **Copiar selecionados** copia no formato `EXAMES SOLICITADOS:` com um exame por linha, para colar no SMART. Nada é gravado no banco.

Em **Configurações > Exames sugeridos** dá para editar e restaurar as três peças:

- **Consulta**: a coluna 1 é o código e a coluna 2 é o nome. Para separar a lista em grupos na tela (ex.: LABORATÓRIO e IMAGEM), devolva uma coluna chamada `grupo` (ou `categoria`). O botão "Testar consulta" mostra quantos exames vieram. Exemplo com imagem, trocando 99 pelo `fdl_id` da lista de imagem:

  ```sql
  SELECT exm.exm_cod, exm.exm_nome,
         CASE fdi_exm.fdi_fdl_id WHEN 57 THEN 'LABORATÓRIO' ELSE 'IMAGEM' END AS grupo
  FROM exm
  JOIN fdi_exm ON fdi_exm.fdi_exm_cod = exm.exm_cod
  WHERE fdi_exm.fdi_fdl_id IN (57, 99)
  ORDER BY grupo, exm.exm_ordem, exm.exm_nome
  ```

  Se incluir imagem, ajuste também a primeira linha do prompt, que fala em "exames laboratoriais".
- **Observações sobre a lista** (regra 6 do prompt): explicam os nomes parecidos (Testosterona Livre e Total, TGO/TGP, PCR ultrassensível...). O texto padrão é um ponto de partida e **deve ser revisado pela equipe médica**.
- **Prompt do classificador**: o seu texto, reescrito para as duas listas e para a relação com o penúltimo atendimento. Se você tinha editado o prompt, clique em "Restaurar o prompt padrão": o prompt antigo continua funcionando, mas sem check-up e sem olhar o anterior.

## Correções desta versão

| Problema | Solução |
|---|---|
| No recorte "atual + anterior", os laudos RTF (até 3 MB cada) de tudo o que existia entre os dois atendimentos eram baixados e jogados fora no PC | O RTF só é baixado para os exames que ficaram no recorte (`ReadRtfAsync` filtra pelos ids mantidos) |
| O cache de 3 minutos ignorava "Enviar exames sigilosos", os limites por registro e de laudo e a consulta de PDF: trocar a opção e gerar de novo reaproveitava o pacote antigo | Essas configurações agora entram na chave do cache |

## Versão 1.1: último atendimento, histórico completo e exames em duas listas

**O que é "último atendimento".** É o atendimento mais recente pela data de início, aberto ou não. Um atendimento é um HSP (internação ou PS/tratamento) ou um dia de atendimento ambulatorial (OS, registro clínico ou receita sem HSP). PS seguido de internação em até 12 horas conta como um atendimento só, para a admissão sair com os dados do PS. O penúltimo é o atendimento logo antes desse.

**Histórico completo.** O botão pede confirmação (Sim/Não) num `ContentDialog`, com a explicação do que faz. Lê todos os atendimentos, do mais recente para o mais antigo: os registros clínicos mais recentes vêm em detalhe (o máximo de caracteres ÷ 300, entre 200 e 1.500; 500 no padrão), com laudo RTF/PDF só dos 80 mais recentes, as últimas 60 prescrições e as receitas de 2 anos. O prompt próprio monta: resumo, alergias e alertas, problemas (ativos/resolvidos), HPP, MCU, linha do tempo dos atendimentos, exames relevantes com a evolução dos valores e pontos de atenção. Sem conduta.

| # | Problema | Solução |
|---|---|---|
| 1 | O recorte "atual + anterior" mandava para o SQL a data de início do anterior e baixava tudo o que existia entre os dois atendimentos (evoluções de até 24 mil caracteres, prescrições), para jogar fora no PC | O filtro é feito no banco pelo número do HSP, como o próprio SMART faz (`rcl_hsp = :NHsp`). Registros gravados sem HSP entram só se caírem na janela de horário do atendimento (2 h antes e depois) |
| 2 | Prescrições com `psc.*`, trazendo `psc_txt`, `psc_obs` e `psc_txt_resumido` (4099 caracteres cada) de tudo | Só as colunas usadas. O item usa o `psc_txt`, o mesmo texto que o SMART mostra na prescrição, e marca `[SUSPENSO]` |
| 3 | Atendimento esquecido aberto virava o "atual" e puxava meses de dados | O último atendimento é o mais recente pela data, não o primeiro aberto. PS/tratamento aberto só cobre registros sem HSP até 2 dias depois da abertura; se estiver aberto há mais de 7 dias, o app avisa |
| 4 | Histórico completo baixava todas as evoluções e todos os laudos RTF (até 3 MB cada) para depois cortar | Lê do mais recente para o mais antigo e para no teto de linhas; laudos só dos 80 mais recentes; texto por registro menor; pendências só dos últimos 30 dias |
| 5 | A ficha fazia umas 10 idas ao banco em sequência para trocar códigos por nomes | Um lote só; se o lote falhar (ex.: coluna com outro nome), cai no modo antigo, um por um |
| 6 | Paciente só ambulatorial caía no "últimos 30 dias" | Dia de atendimento ambulatorial conta como atendimento |
| 7 | Os exames só viam o relatório | Os exames recebem o penúltimo atendimento em forma bruta, e a IA decide se ele tem relação com o atual |
| 8 | Código e prompt descartavam qualquer check-up | Duas listas: necessários (com problema ligado) e check-up (sem ligação obrigatória, até 10) |
| 9 | Conduta sempre começava com "SOLICITO INTERNAÇÃO CLÍNICA PARA +1 DIA" e o painel se chamava "Relatório de internação" | A linha só entra com internação aberta. O painel diz "Relatório do último atendimento" ou "Histórico completo". O histórico tem prompt próprio |
| 10 | O alerta do cadastro (`pac_alerta`) não era lido | Aparece na ficha e vai para a IA ("ALERTA DO CADASTRO DO PACIENTE"); o prompt manda colocar na admissão |

Se você editou o prompt do relatório, clique em "Restaurar o prompt padrão" para receber as regras novas (último atendimento, alerta e conduta).

## Confirme no banco (3 minutos)

Não testei contra o seu banco. Estas consultas confirmam as suposições.

```sql
-- 7: tipos de CID existentes (espera-se X = CID-10, D = CID-9)
SELECT cid_tip, COUNT(*) FROM cid GROUP BY cid_tip;

-- 12: existe coluna de naturalidade? E como são as tabelas de cidade, bairro e plano?
SELECT COLUMN_NAME FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'pac' AND COLUMN_NAME LIKE '%nat%';
SELECT TOP 1 * FROM cde;  SELECT TOP 1 * FROM bai;  SELECT TOP 1 * FROM pln;

-- Laudos em PDF: onde o SMART guarda o arquivo?
SELECT TABLE_NAME, COLUMN_NAME, DATA_TYPE FROM INFORMATION_SCHEMA.COLUMNS
 WHERE COLUMN_NAME LIKE '%pdf%' OR (DATA_TYPE IN ('image', 'varbinary') AND TABLE_NAME IN ('rcl', 'smm', 'osm'));

-- 4: a prescrição usa psc_txt, psc_stat, psc_dose, psc_unid, psc_via, psc_uso, psc_qtd, psc_obs2 e a tabela bun
SELECT TOP 1 psc_txt, psc_stat, psc_dose, psc_unid, psc_via, psc_uso, psc_qtd, psc_obs2 FROM psc;

-- 10: alerta do cadastro
SELECT TOP 1 pac_alerta, pac_alerta_dthr FROM pac WHERE pac_alerta IS NOT NULL;
```

Se as consultas de cidade, bairro ou plano falharem, o app não quebra: mostra o código no lugar do nome.

## Arquivos principais

- `MainWindow.xaml(.cs)`: janela, barra de título, tema e navegação.
- `Pages/PatientPage.xaml(.cs)`: busca, ficha no formato do SMART e painel do relatório.
- `Pages/SettingsPage.xaml(.cs)`: página de configurações.
- `Controls/SettingsCard.cs` (mais o estilo em `App.xaml`): cartão de configuração no padrão Windows 11.
- `Services/ClinicalSql.cs`: o script reescrito.
- `Services/PatientRepository.cs`: acesso ao banco.
- `Services/Ai/*`: OpenAI e compatíveis, Claude, Gemini.
- `Services/DefaultPrompt.cs`: o prompt do relatório do último atendimento.
- `Services/DefaultHistoryPrompt.cs`: o prompt do histórico completo.
- `Services/ExamSuggester.cs` e `Services/DefaultExamPrompt.cs`: exames sugeridos (mensagem para a IA com o penúltimo atendimento, conferência das duas listas, consulta, observações e prompt padrão).
- `Services/RtfToText.cs`, `FormTextParser.cs`, `PrescriptionGrouper.cs`, `Anonymizer.cs`, `ReportDataBuilder.cs`: tratamento dos dados.

---

Desenvolvido por **axchys**. A autoria aparece na barra de título, em Configurações > Sobre, nas propriedades do `EvolucaoIA.exe` (botão direito > Propriedades > Detalhes) e no cabeçalho de cada arquivo de código.
