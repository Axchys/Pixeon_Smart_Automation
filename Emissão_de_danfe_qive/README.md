<picture><source media="(prefers-color-scheme: dark)" srcset="../assets/hero-qive-dark.svg"><img src="../assets/hero-qive-light.svg" alt="Smart Qive" width="100%"></picture>
<br><br>
<picture><source media="(prefers-color-scheme: dark)" srcset="../assets/label-qive-01-dark.svg"><img src="../assets/label-qive-01-light.svg" alt="01 O que faz" width="100%"></picture>

Lê no **Qive** (antiga Arquivei) as NF-e recebidas pelo hospital num período e lança cada uma no **Pixeon Smart**, em *Tesouraria › Lançamentos de Compromissos a Pagar*, como compromisso **temporário**, até alguém identificar a compra:

| Campo da tela | O que o script grava |
|:--|:--|
| Id. | `QIVE` |
| Classificação | CFO `322 · LANÇAMENTOS A IDENTIFICAR` |
| Forma de pagamento, Pag. e conta | as mesmas das compras do cartão |
| Parcelas e vencimentos | as duplicatas da nota (`<cobr><dup>` do XML) |
| Anexo | o DANFE do Qive ou, se ele não vier, um DANFE simplificado gerado do XML |
| Auditoria | no formato da tela, marcada com `aud_modulo = 'smart_qive'` |

Fornecedor que ainda não está no Smart é cadastrado sozinho com os dados da Receita (BrasilAPI ou ReceitaWS), na mesma transação do compromisso: se a nota não for lançada, o cadastro também não fica.

<br>

<picture><source media="(prefers-color-scheme: dark)" srcset="../assets/label-qive-02-dark.svg"><img src="../assets/label-qive-02-light.svg" alt="02 Como usar" width="100%"></picture>

Precisa de **Python 3.8+**.

```bash
pip install pyodbc requests
pip install lxml cryptography     # opcional: confere a assinatura digital do XML
```

```bash
# simula: faz tudo, mas não grava nada no Smart
python smart_qive.py --de 01/11/2026 --ate 30/11/2026 --usuario SEU_LOGIN --simular

# lança de verdade
python smart_qive.py --de 01/11/2026 --ate 30/11/2026 --usuario SEU_LOGIN

# lista o que este script já lançou
python smart_qive.py --listar

# cancela, do jeito da tela, o que o script lançou e ainda não foi pago
python smart_qive.py --cancelar --usuario SEU_LOGIN --simular
python smart_qive.py --cancelar --usuario SEU_LOGIN
```

Cada execução gera `qive_dados/relatorio_qive_AAAAMMDD_HHMMSS.csv` com a situação de cada nota: **LANÇADA**, **CONFERIR** ou **FORA**, sempre com o motivo.

<br>

<picture><source media="(prefers-color-scheme: dark)" srcset="../assets/label-qive-03-dark.svg"><img src="../assets/label-qive-03-light.svg" alt="03 Configuração" width="100%"></picture>

Copie `smart_qive.config.example.json` para `smart_qive.config.json` e preencha:

```json
{
  "qive": { "api_id": "…", "api_key": "…" },
  "sql":  { "servidor": "…", "banco": "smart_hml", "usuario": "…", "senha": "" },
  "cnpj_hospital": "…"
}
```

- A senha do SQL pode ficar na variável de ambiente `SMART_SQL_SENHA`. Sem ela, o script pede na hora.
- As chaves do Qive também podem vir de `QIVE_API_ID` e `QIVE_API_KEY`.
- Com `servidor` vazio, a conexão vem do `Smart.ini` do próprio Smart.
- O `smart_qive.config.json` está no `.gitignore`. **Nunca faça commit dele.**

<br>

<picture><source media="(prefers-color-scheme: dark)" srcset="../assets/label-qive-04-dark.svg"><img src="../assets/label-qive-04-light.svg" alt="04 O que fica de fora" width="100%"></picture>

Não são lançadas, e vão para o relatório com o motivo:

- nota que **já está no Smart**: mesma chave de acesso, mesmo fornecedor + número, ou entrada no Estoque;
- compra do **Mercado Livre, paga no cartão ou feita por marketplace**: essas vão pelo [Smart CPG](../Emiss%C3%A3o_de_danfe_MercadoLivre/);
- nota **sem duplicata**, ou com duplicatas que não fecham com o valor: ficam como **CONFERIR**;
- devolução, remessa, bonificação, nota não autorizada pela SEFAZ, **XML alterado** depois de assinado, ou nota para outro destinatário;
- fornecedor com retenção de impostos no cadastro, ou que não dá para cadastrar sozinho (CNPJ inativo na Receita).

<br>

<picture><source media="(prefers-color-scheme: dark)" srcset="../assets/label-qive-05-dark.svg"><img src="../assets/label-qive-05-light.svg" alt="05 Segurança" width="100%"></picture>

- **Só roda no banco de teste** (`smart_hml`). Outro banco só com `--liberar-banco NOME`, e cada banco tem o próprio registro do que foi lançado.
- O lançamento é anotado como **pendente** antes do commit. Se o script cair no meio, a próxima execução confere no Smart e acerta o registro.
- O cancelamento repete o que a tela faz, aprendido de um cancelamento real na auditoria, e nunca mexe em parcela paga.
- Nunca lê o histórico inteiro do Qive: se o filtro por data falhar, ele para e mostra a resposta da API.

<br>

<br><br>
<a href="https://www.linkedin.com/in/gustavo-soares-bitencourt/"><picture><source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/Axchys/Axchys/main/assets/btn-linkedin-dark.svg"><img src="https://raw.githubusercontent.com/Axchys/Axchys/main/assets/btn-linkedin-light.svg" alt="LinkedIn"></picture></a>&nbsp;&nbsp;<a href="https://axchys.com.br"><picture><source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/Axchys/Axchys/main/assets/btn-site-dark.svg"><img src="https://raw.githubusercontent.com/Axchys/Axchys/main/assets/btn-site-light.svg" alt="axchys.com.br"></picture></a>
<br><br>
<picture><source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/Axchys/Axchys/main/assets/signoff-dark.svg"><img src="https://raw.githubusercontent.com/Axchys/Axchys/main/assets/signoff-light.svg" alt="Same dog, higher goals" width="100%"></picture>
