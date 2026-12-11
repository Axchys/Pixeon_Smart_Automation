<picture><source media="(prefers-color-scheme: dark)" srcset="assets/hero-root-dark.svg"><img src="assets/hero-root-light.svg" alt="Pixeon Smart Automation" width="100%"></picture>
<br><br>
<picture><source media="(prefers-color-scheme: dark)" srcset="assets/label-root-01-dark.svg"><img src="assets/label-root-01-light.svg" alt="01 Projetos" width="100%"></picture>

| | Projeto | O que resolve | Feito com |
|:--|:--|:--|:--|
| **01** | [**Smart Qive**](Emiss%C3%A3o_de_danfe_qive/) | Busca no Qive as NF-e recebidas e lança cada uma no Smart como compromisso a pagar temporário, com as parcelas da nota e o PDF anexado. | Python |
| **02** | [**Smart CPG**](Emiss%C3%A3o_de_danfe_MercadoLivre/) | Baixa as notas das compras do Mercado Livre feitas no cartão e lança no Smart o que ainda não foi lançado, no mesmo padrão da tela de Tesouraria. | C# · WinUI 3 |
| **03** | [**Painel de Filas**](Painel_filas_unificadas/) | Mostra várias filas de espera do Smart ao mesmo tempo, na TV da recepção, com tempo de espera, atrasos e os pedidos médicos de cada paciente. | C# · WinUI 3 |
| **04** | [**Evolução IA**](Resumo_paciente/) | Lê o prontuário no Smart, anonimiza e gera com IA a evolução do último atendimento, o histórico completo e sugestões de exames, para o médico revisar. | C# · WinUI 3 · IA |

<br>

<picture><source media="(prefers-color-scheme: dark)" srcset="assets/label-root-02-dark.svg"><img src="assets/label-root-02-light.svg" alt="02 Como eles trabalham" width="100%"></picture>

Os quatro conversam direto com o banco SQL Server do Smart. Três deles gravam (lançamentos na Tesouraria e o status da fila); o Evolução IA só lê. Todos seguem as mesmas regras:

- **Gravam como a tela grava.** Antes de lançar, cada programa olha os últimos registros feitos pela própria tela do Smart e copia o padrão: numeração pelo contador do Smart, mesmas colunas, auditoria no mesmo formato. Se aparece uma coluna que ele não sabe preencher, ele para e avisa em vez de chutar.
- **Banco de teste por padrão.** O Smart Qive e o Smart CPG só rodam no banco de homologação. Outro banco precisa ser liberado de propósito, digitando o nome dele.
- **Simular antes de gravar.** Dá para ver tudo o que seria lançado sem gravar nada, com um relatório nota por nota.
- **Nunca lançam duas vezes.** Cada programa confere chave de acesso, fornecedor + número da nota e entrada no estoque antes de lançar, e guarda um registro do que já fez.
- **Não travam o Smart.** Leituras curtas, sem segurar bloqueio, e transações que só confirmam quando tudo deu certo.
- **Cuidam dos dados do paciente.** O Evolução IA tira nome, CPF, CNS, telefones e o nome da mãe antes de mandar qualquer coisa para a IA, e mostra exatamente o que vai sair. O Painel de Filas abre os pedidos médicos só na memória, sem gravar nada no disco.

<br>

<picture><source media="(prefers-color-scheme: dark)" srcset="assets/label-root-03-dark.svg"><img src="assets/label-root-03-light.svg" alt="03 Antes de usar" width="100%"></picture>

- Windows 10 1809 ou mais novo.
- Acesso ao SQL Server do Smart. Para o Painel de Filas, um usuário só de leitura basta.
- Para o Smart Qive, uma chave da API do Qive. Para o Smart CPG, um app cadastrado no Mercado Livre Developers. Para o Evolução IA, uma chave de IA (ChatGPT, Claude ou Gemini) ou um modelo local (Ollama, LM Studio), que mantém os dados dentro da rede.
- **Nenhuma credencial fica neste repositório.** Chaves, senhas e o CNPJ do hospital vão em arquivos de configuração locais, que estão no `.gitignore`.

Cada projeto tem o próprio README com instalação, configuração e uso.

<br>

<picture><source media="(prefers-color-scheme: dark)" srcset="assets/label-root-04-dark.svg"><img src="assets/label-root-04-light.svg" alt="04 Aviso" width="100%"></picture>

Projeto independente, sem vínculo com a Pixeon, com o Qive ou com o Mercado Livre. *Pixeon* e *Smart* são marcas dos seus donos e aparecem aqui só para dizer com qual sistema as ferramentas funcionam.

Estas ferramentas leem e gravam no banco de um sistema de gestão hospitalar. Teste no banco de homologação, combine com a TI e com o suporte do Smart antes de usar em produção, e use por sua conta e risco. O Evolução IA não é dispositivo médico: tudo o que ele gera é rascunho para o médico revisar.

O Evolução IA tem [licença própria](Resumo_paciente/LICENSE): uso livre e não comercial, venda proibida sem autorização do autor.

<br>

<br><br>
<a href="https://www.linkedin.com/in/gustavo-soares-bitencourt/"><picture><source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/Axchys/Axchys/main/assets/btn-linkedin-dark.svg"><img src="https://raw.githubusercontent.com/Axchys/Axchys/main/assets/btn-linkedin-light.svg" alt="LinkedIn"></picture></a>&nbsp;&nbsp;<a href="https://axchys.com.br"><picture><source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/Axchys/Axchys/main/assets/btn-site-dark.svg"><img src="https://raw.githubusercontent.com/Axchys/Axchys/main/assets/btn-site-light.svg" alt="axchys.com.br"></picture></a>
<br><br>
<picture><source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/Axchys/Axchys/main/assets/signoff-dark.svg"><img src="https://raw.githubusercontent.com/Axchys/Axchys/main/assets/signoff-light.svg" alt="Same dog, higher goals" width="100%"></picture>
