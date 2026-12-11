<picture><source media="(prefers-color-scheme: dark)" srcset="../assets/hero-evolucao-dark.svg"><img src="../assets/hero-evolucao-light.svg" alt="Evolução IA" width="100%"></picture>
<br><br>
<picture><source media="(prefers-color-scheme: dark)" srcset="../assets/label-evolucao-01-dark.svg"><img src="../assets/label-evolucao-01-light.svg" alt="01 O que faz" width="100%"></picture>

Programa para Windows que ajuda o médico a escrever a evolução a partir do que já está no **Pixeon Smart**:

1. **Busca o paciente** pelo registro, prontuário, CPF, CNS ou nome, e mostra a ficha só para leitura, na mesma disposição do cadastro do Smart, com o alerta do cadastro em vermelho.
2. **Gerar relatório:** lê o último atendimento (internação, pronto-socorro ou ambulatório), com evoluções, fichas, prescrições, laudos em RTF e em PDF, e escreve a evolução no formato do serviço: `#PROBLEMAS`, `#ADMISSÃO`, `#HPP`, `#MCU`, exames, `#EVOLUÇÃO`, exame físico e `#CONDUTA`.
3. **Histórico completo:** um relatório com tudo o que o paciente já passou no hospital, com linha do tempo, problemas ativos e resolvidos, evolução dos exames e pontos de atenção.
4. **Exames sugeridos:** a partir do relatório e do penúltimo atendimento, a IA sugere exames **só da lista do próprio hospital**, em duas listas: os mais necessários (cada um ligado a um problema) e os de check-up. O médico marca o que quiser e copia no formato para colar no Smart.

O app **só faz SELECT**: nunca grava nada no banco. Tudo o que a IA devolve aparece num painel ao lado, para o médico ler, editar e copiar.

<br>

<picture><source media="(prefers-color-scheme: dark)" srcset="../assets/label-evolucao-02-dark.svg"><img src="../assets/label-evolucao-02-light.svg" alt="02 Privacidade" width="100%"></picture>

- **Anonimização antes de enviar:** nome, nome social, nome da mãe, CPF, CNS, RG, telefones e e-mail saem do texto. Nomes de profissionais e exames sigilosos também ficam de fora.
- **Ver dados que serão enviados:** um botão mostra exatamente o que vai para a IA, antes de enviar.
- **IA local, se preferir:** com Ollama ou LM Studio rodando num computador do hospital, nenhum dado sai da rede.
- **Senhas e chaves criptografadas** pelo Windows (DPAPI), presas ao usuário daquele computador.

<br>

<picture><source media="(prefers-color-scheme: dark)" srcset="../assets/label-evolucao-03-dark.svg"><img src="../assets/label-evolucao-03-light.svg" alt="03 Como usar" width="100%"></picture>

Abra `App1.slnx` no Visual Studio (com *Desenvolvimento para Windows App SDK / WinUI*), escolha **x64** e rode. Para levar a outros computadores, publique o perfil `win-x64` e copie a pasta: o runtime vai junto e não precisa de instalador. Funciona no Windows 10 1809 ou mais novo.

Na engrenagem ficam as configurações, no estilo do Windows 11:

| Seção | O que tem |
|:--|:--|
| **Banco de dados** | servidor, login e o botão *Testar conexão* |
| **Inteligência artificial** | ChatGPT, Claude, Gemini ou qualquer API no formato da OpenAI, com a lista de modelos liberados para a sua chave |
| **Relatório e privacidade** | prescrições, limites de tamanho, anonimização e exames sigilosos |
| **Prompts** | o do relatório, o do histórico e o dos exames, cada um com *Restaurar o padrão* |
| **Exames sugeridos** | a consulta da lista de exames do hospital e as observações para a IA |

Tudo fica em `%LOCALAPPDATA%\EvolucaoIA\config.json`. Os detalhes de como cada parte funciona estão em [DETALHES-TECNICOS.md](DETALHES-TECNICOS.md).

<br>

<picture><source media="(prefers-color-scheme: dark)" srcset="../assets/label-evolucao-04-dark.svg"><img src="../assets/label-evolucao-04-light.svg" alt="04 Uso clínico" width="100%"></picture>

> O Evolução IA **não é dispositivo médico** e não substitui o julgamento do profissional de saúde.

Tudo o que ele gera é um **rascunho**. O prompt manda a IA não inventar nada e escrever *"NÃO REGISTRADO NO SISTEMA"* quando falta informação, mas a IA ainda pode errar. O médico precisa ler, conferir e corrigir antes de usar. A instituição que usa é responsável pela configuração, pela proteção dos dados dos pacientes (LGPD) e pela escolha do serviço de IA.

<br>

<picture><source media="(prefers-color-scheme: dark)" srcset="../assets/label-evolucao-05-dark.svg"><img src="../assets/label-evolucao-05-light.svg" alt="05 Licença" width="100%"></picture>

Licença própria de **uso livre e não comercial** ([LICENSE](LICENSE)):

| Pode, de graça | Não pode, sem autorização escrita do autor |
|:--|:--|
| usar, inclusive em hospitais e clínicas | vender, alugar ou sublicenciar |
| ler, copiar e modificar o código | cobrar pela cópia, instalação ou acesso |
| distribuir de graça, com a licença junto | incluir em produto ou serviço pago |

Para uso comercial, fale com o autor pelo [GitHub](https://github.com/Axchys). © 2026 Gustavo Soares Bitencourt (axchys).

<br>

<br><br>
<a href="https://www.linkedin.com/in/gustavo-soares-bitencourt/"><picture><source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/Axchys/Axchys/main/assets/btn-linkedin-dark.svg"><img src="https://raw.githubusercontent.com/Axchys/Axchys/main/assets/btn-linkedin-light.svg" alt="LinkedIn"></picture></a>&nbsp;&nbsp;<a href="https://axchys.com.br"><picture><source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/Axchys/Axchys/main/assets/btn-site-dark.svg"><img src="https://raw.githubusercontent.com/Axchys/Axchys/main/assets/btn-site-light.svg" alt="axchys.com.br"></picture></a>
<br><br>
<picture><source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/Axchys/Axchys/main/assets/signoff-dark.svg"><img src="https://raw.githubusercontent.com/Axchys/Axchys/main/assets/signoff-light.svg" alt="Same dog, higher goals" width="100%"></picture>
