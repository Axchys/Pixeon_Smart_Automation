<picture><source media="(prefers-color-scheme: dark)" srcset="../assets/hero-cpg-dark.svg"><img src="../assets/hero-cpg-light.svg" alt="Smart CPG" width="100%"></picture>
<br><br>
<picture><source media="(prefers-color-scheme: dark)" srcset="../assets/label-cpg-01-dark.svg"><img src="../assets/label-cpg-01-light.svg" alt="01 O que faz" width="100%"></picture>

Programa para Windows que leva as **compras do Mercado Livre pagas no cartão** para o **Pixeon Smart**, em *Tesouraria › Lançamentos de Compromissos a Pagar*:

1. **Baixa as notas** das compras pela API do Mercado Livre: XML e PDF de cada uma.
2. **Confere no Smart** o que já foi lançado: pela chave de acesso, pelo fornecedor + número e pela entrada no Estoque.
3. **Cadastra o fornecedor** que falta, com os dados da Receita.
4. **Lança o compromisso** no padrão da tela: duplicata com vencimento na fatura do cartão, classificação, competência, o PDF da nota anexado e a auditoria.

A classificação (CFO) e a observação de cada compra podem ser sugeridas por **IA**: um modelo local no LM Studio ou o Gemini, a partir dos itens da nota. Classes marcadas como **não autorizadas** nunca são sugeridas nem lançadas.

Os compromissos ficam **registrados e não autorizados**, em nome de quem rodou. A autorização continua sendo feita no Smart, por quem tem essa função.

<br>

<picture><source media="(prefers-color-scheme: dark)" srcset="../assets/label-cpg-02-dark.svg"><img src="../assets/label-cpg-02-light.svg" alt="02 Como usar" width="100%"></picture>

Abra `SmartCpgApp.slnx` no Visual Studio (com *Desenvolvimento de aplicativos WinUI*), escolha **x64** e rode. Para levar a outro computador, rode `gerar_instalador.bat`: ele compila, instala o Inno Setup se faltar e gera `instalador\Output\SmartCpg_Setup_<versão>.exe`.

| Aba | Para quê |
|:--|:--|
| **Configuração** | Banco (ou *Ler do Smart.ini*), usuário do Smart, app do Mercado Livre, IA e os dados do hospital: Id. do cartão, forma de pagamento, conta, CNPJ, dia de vencimento da fatura. |
| **▶ Rodar** | Escolhe o período e roda tudo de uma vez: baixar, conferir, cadastrar e lançar. |
| **Conferir e lançar à mão** | O que não foi lançado, com o motivo, para ajustar e lançar daqui. |
| **Reclassificar** | Reavalia compromissos lançados numa classe errada e troca CFO, setor, conta e Obs., com auditoria. |
| **Registro** | Tudo o que o programa fez, com o número de cada compromisso. |

Pagamento que cai no sábado ou no domingo vai para a segunda. O vencimento fica no dia da fatura.

<br>

<picture><source media="(prefers-color-scheme: dark)" srcset="../assets/label-cpg-03-dark.svg"><img src="../assets/label-cpg-03-light.svg" alt="03 Linha de comando" width="100%"></picture>

O mesmo `.exe` roda sem janela (`SmartCpgApp.exe --cli --ajuda`), com um fluxo em três passos:

```bash
# 1) simula e gera conferencia_AAAAMMDD_HHMMSS.xlsx (só lê o banco)
SmartCpgApp.exe --cli --usuario SEU_LOGIN --dias 30

# 2) alguém abre a planilha, confere CFO, setor, conta, Obs. e vencimento
#    e marca S na coluna CONFIRMA

# 3) grava só as notas confirmadas
SmartCpgApp.exe --cli --gravar --conferencia conferencia_....xlsx --usuario SEU_LOGIN

# alternativa oficial: gera o .txt da tela "Importar Lançamentos" do Smart
SmartCpgApp.exe --cli --arquivo-importacao --conferencia conferencia_....xlsx --usuario SEU_LOGIN
```

Outras opções úteis: `--inspecionar` (confere tudo sem gravar), `--so-baixar`, `--xmls PASTA`, `--sem-ia`, `--reclassificar`.

<br>

<picture><source media="(prefers-color-scheme: dark)" srcset="../assets/label-cpg-04-dark.svg"><img src="../assets/label-cpg-04-light.svg" alt="04 Onde ficam os dados" width="100%"></picture>

Tudo fica em `Documentos\SmartCpg`, fora da pasta do programa, e continua lá ao atualizar:

| Arquivo | Conteúdo |
|:--|:--|
| `SmartCpg.config.json` | banco, usuário, IA e dados do hospital |
| `ml_app.json` · `ml_tokens.json` | Client ID / Secret do app do Mercado Livre e os tokens de acesso |
| `notas_ml\` | XML e PDF das notas baixadas |
| `conferencia_*.xlsx` | as planilhas de conferência |
| `lancados_smart.json` | o que já foi lançado, para nunca lançar duas vezes |

Nenhum desses arquivos vai para o repositório. **As credenciais do Mercado Livre não ficam no código:** vêm do `ml_app.json` ou das variáveis `ML_CLIENT_ID`, `ML_CLIENT_SECRET` e `ML_REDIRECT_URI`.

<br>

<picture><source media="(prefers-color-scheme: dark)" srcset="../assets/label-cpg-05-dark.svg"><img src="../assets/label-cpg-05-light.svg" alt="05 Segurança" width="100%"></picture>

- **Banco de teste por padrão** (`smart_hml`). Para outro banco, é preciso digitar o nome dele de novo no campo de liberação.
- Antes de gravar, cada nota é conferida de novo contra o XML e o PDF da simulação. Se o arquivo mudou, a nota é pulada.
- Numeração pelo contador do próprio Smart. Coluna que o programa não sabe explicar faz ele **parar**, até alguém dizer a regra.
- A assinatura digital de cada NF-e é conferida antes do lançamento.

<br>

<br><br>
<a href="https://www.linkedin.com/in/gustavo-soares-bitencourt/"><picture><source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/Axchys/Axchys/main/assets/btn-linkedin-dark.svg"><img src="https://raw.githubusercontent.com/Axchys/Axchys/main/assets/btn-linkedin-light.svg" alt="LinkedIn"></picture></a>&nbsp;&nbsp;<a href="https://axchys.com.br"><picture><source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/Axchys/Axchys/main/assets/btn-site-dark.svg"><img src="https://raw.githubusercontent.com/Axchys/Axchys/main/assets/btn-site-light.svg" alt="axchys.com.br"></picture></a>
<br><br>
<picture><source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/Axchys/Axchys/main/assets/signoff-dark.svg"><img src="https://raw.githubusercontent.com/Axchys/Axchys/main/assets/signoff-light.svg" alt="Same dog, higher goals" width="100%"></picture>
