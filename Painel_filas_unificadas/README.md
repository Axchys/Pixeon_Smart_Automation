<picture><source media="(prefers-color-scheme: dark)" srcset="../assets/hero-painel-dark.svg"><img src="../assets/hero-painel-light.svg" alt="Painel de Filas" width="100%"></picture>
<br><br>
<picture><source media="(prefers-color-scheme: dark)" srcset="../assets/label-painel-01-dark.svg"><img src="../assets/label-painel-01-light.svg" alt="01 O que faz" width="100%"></picture>

Mostra **várias filas de espera do Pixeon Smart ao mesmo tempo**, numa tela pensada para a TV da recepção.

- **Cada fila numa coluna**, com quantos estão esperando, o tempo máximo e quem está em atendimento.
- **Cada paciente** com a posição, o que a recepção lançou (ex.: *RX TORAX PA E PERFIL*), a hora do lançamento e há quanto tempo espera.
- **Atraso em vermelho** quando passa do tempo máximo da fila.
- **Pedidos médicos num clique:** abre os PDFs anexados às OS e os pedidos de exames feitos no sistema. Dá para girar cada página, e o painel avisa quando o arquivo parece ter sido enviado errado: nome de outra pessoa, arquivo repetido, Word no lugar de PDF.
- **Pacientes já atendidos hoje**, separados por fila, com quem iniciou e quem deu baixa.
- Tema claro e escuro, tela cheia (**F11**) e a cor dos cabeçalhos escolhida pela clínica.

Feito para pesar pouco no banco: uma ida só para todas as filas, sem segurar bloqueio, e desiste em 3 segundos se encontrar tabela travada.

<br>

<picture><source media="(prefers-color-scheme: dark)" srcset="../assets/label-painel-02-dark.svg"><img src="../assets/label-painel-02-light.svg" alt="02 Instalar" width="100%"></picture>

Baixe o instalador mais recente em **[Releases](https://github.com/Axchys/Pixeon_Smart_Automation/releases)** e rode no computador da TV.

- Leva junto o .NET e o Windows App SDK: **não precisa instalar mais nada**.
- Cria o atalho na área de trabalho e oferece **abrir o painel junto com o Windows**.
- Para atualizar, é só instalar a versão nova por cima. A configuração continua.

> O instalador não tem assinatura digital, então o Windows pode mostrar *"O Windows protegeu o computador"*. Clique em **Mais informações › Executar assim mesmo**.

<br>

<picture><source media="(prefers-color-scheme: dark)" srcset="../assets/label-painel-03-dark.svg"><img src="../assets/label-painel-03-light.svg" alt="03 Primeira configuração" width="100%"></picture>

1. Peça à TI um **usuário do SQL Server só de leitura** no banco do Smart.
2. Abra o painel e clique em **Abrir configurações**. Na primeira vez, você cria o usuário e a senha que protegem as configurações.
3. Preencha servidor, banco, usuário e senha e clique em **Testar conexão**.
4. Em **Filas mostradas no painel**, clique em **Carregar do banco**, escolha as filas e salve.

A configuração fica em `%LOCALAPPDATA%\PainelFilas`, com a senha do banco criptografada pelo Windows.

<br>

<picture><source media="(prefers-color-scheme: dark)" srcset="../assets/label-painel-04-dark.svg"><img src="../assets/label-painel-04-light.svg" alt="04 Atender pelo painel" width="100%"></picture>

Opcional, e vem **desligado**. Com ele ligado, dois cliques no paciente iniciam o atendimento, e depois dá para dar baixa ou voltar para a espera.

- Toda ação pede o **usuário e a senha do Smart** de quem está fazendo, e grava os mesmos campos que o Smart grava.
- Só muda o paciente se ele ainda estiver no status esperado. Se alguém já mexeu pelo Smart, nada é sobrescrito.
- Para ligar, o usuário do banco precisa de permissão para alterar a fila: **combine com a TI e com o suporte do Smart.**

<br>

<picture><source media="(prefers-color-scheme: dark)" srcset="../assets/label-painel-05-dark.svg"><img src="../assets/label-painel-05-light.svg" alt="05 Privacidade" width="100%"></picture>

O painel pode ser visto por qualquer pessoa. Só as configurações pedem senha. Se a TV fica onde pacientes passam, **desligue a opção de abrir pedidos e PDFs** nas configurações, ou ative *mostrar só o primeiro nome*.

O documento do paciente é desenhado só na memória e nunca é gravado no disco. O popup fecha sozinho depois de 5 minutos sem uso.

<br>

<br><br>
<a href="https://www.linkedin.com/in/gustavo-soares-bitencourt/"><picture><source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/Axchys/Axchys/main/assets/btn-linkedin-dark.svg"><img src="https://raw.githubusercontent.com/Axchys/Axchys/main/assets/btn-linkedin-light.svg" alt="LinkedIn"></picture></a>&nbsp;&nbsp;<a href="https://axchys.com.br"><picture><source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/Axchys/Axchys/main/assets/btn-site-dark.svg"><img src="https://raw.githubusercontent.com/Axchys/Axchys/main/assets/btn-site-light.svg" alt="axchys.com.br"></picture></a>
<br><br>
<picture><source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/Axchys/Axchys/main/assets/signoff-dark.svg"><img src="https://raw.githubusercontent.com/Axchys/Axchys/main/assets/signoff-light.svg" alt="Same dog, higher goals" width="100%"></picture>
