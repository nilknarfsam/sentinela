# Sentinela

O Sentinela reúne em um só lugar informações sobre a proteção e a saúde do computador com Windows. Ele usa o Microsoft Defender, que já acompanha o Windows, para verificar ameaças e executar as ações de segurança disponíveis. Também ajuda a entender o que pode afetar o desempenho e a administrar tarefas comuns de manutenção.

O programa é gratuito, tem código aberto e pode ser usado sem criar conta. Você confirma as ações de limpeza e de tratamento de ameaças antes de executá-las.

[Baixar para Windows](https://github.com/nilknarfsam/sentinela/releases/latest/download/Sentinela.Instalador.msi) · [Notas de versão](https://github.com/nilknarfsam/sentinela/releases) · [Página do Sentinela](https://samfieldsoak.com.br/#/sentinela)

![Tela inicial do Sentinela](https://samfieldsoak.com.br/imagens/sentinela/inicio.webp)

## Instalação

O Sentinela roda no Windows 10 e 11, em computadores de 64 bits. O instalador inclui o .NET necessário para usar o aplicativo.

1. Baixe o arquivo `Sentinela.Instalador.msi` da [versão mais recente](https://github.com/nilknarfsam/sentinela/releases/latest).
2. Abra o arquivo e siga as etapas do instalador. O Windows pede permissão de administrador.

### Verificar o instalador

Baixe também o arquivo `SHA256SUMS` da mesma versão. Abra o PowerShell na pasta em que salvou o MSI e calcule o SHA-256.

```powershell
Get-FileHash .\Sentinela.Instalador.msi -Algorithm SHA256
```

Compare o resultado com a linha correspondente a `Sentinela.Instalador.msi` em `SHA256SUMS`. Se os valores forem diferentes, não instale o arquivo e obtenha uma cópia nova pelo release oficial.

O SmartScreen pode mostrar um aviso porque o instalador ainda está sem assinatura digital. Se você receber um aviso, confira a origem e o SHA-256 do arquivo antes de abrir o instalador.

### Migrar ou desinstalar

Se o Sentinela tiver sido instalado anteriormente pelos scripts antigos do projeto, desinstale essa instalação com `desinstalar-sentinela.bat`, executado como administrador, antes de instalar o MSI. Para remover a versão MSI, use **Configurações → Aplicativos → Sentinela → Desinstalar**. A desinstalação remove o programa e seus atalhos, mas pode manter configurações e registros locais em `%LOCALAPPDATA%\Sentinela`.

## Recursos

### Início

- Resumo do estado do Microsoft Defender, das proteções e das assinaturas.
- Atalhos para iniciar uma varredura rápida e atualizar as assinaturas do Defender.
- Visão do último resultado de Segurança e Desempenho.
- Indicadores de CPU, memória, tempo ligado e espaço dos discos.
- Cartão de atualização quando uma nova versão está disponível.

### Segurança

- Verificações de configurações de segurança do Windows, com uma nota de 0 a 100.
- Consulta de firewall, atualizações do Windows, Controle de Conta de Usuário, SmartScreen, proteção contra aplicativos indesejados, proteção contra ransomware, segurança do dispositivo, exclusões do Defender e contas locais.
- Atalhos para abrir a área correspondente do Windows quando uma configuração exige atenção.
- Avisos de ameaça detectada, proteção em tempo real desativada e mudanças suspeitas, inclusive quando o Sentinela está na bandeja.
- Aviso sobre novas exclusões do Defender e opção para reconhecer a lista apresentada.

### Desempenho

- Checkup com nota de 0 a 100 e informações sobre reinício pendente, espaço livre, drivers com problema, plano de energia, inicialização, espaço que pode ser liberado, processos em uso e saúde dos discos.
- Indicadores ao vivo de CPU e memória enquanto a janela está aberta.
- Gráfico de uso de CPU e memória na última hora e lista dos processos que mais consomem recursos.
- Opção para finalizar processos compatíveis, com proteção para processos do Windows.
- Informações de saúde dos discos, incluindo desgaste, temperatura e contadores disponíveis. Alguns detalhes dependem de abrir o Sentinela como administrador e do suporte fornecido pelo dispositivo.

### Varredura

- Varredura rápida e completa pelo Microsoft Defender.
- Verificação de uma pasta ou arquivo escolhido, além de suporte a arrastar um item para a tela quando o aplicativo não está elevado.
- Varredura offline do Defender, que reinicia o computador para verificar antes de o Windows carregar.
- Estimativa de duração baseada em varreduras anteriores, andamento e opção de cancelar quando disponível.
- Varredura completa semanal, com dia e hora configuráveis. O Sentinela precisa estar em execução e pode ficar só na bandeja. Durante a primeira hora após o horário marcado, a verificação pode começar com o PC em uso. Depois, aguarda dez minutos de inatividade.
- Integração com o menu de contexto do Explorer, chamada **Verificar com o Sentinela**. No Windows 11, ela pode estar em **Mostrar mais opções**.

### Ameaças e quarentena

- Histórico de detecções com nome, gravidade, situação, horário e local informado pelo Defender.
- Lista de itens em quarentena derivada do histórico do Defender.
- Ação para tratar ameaças ativas, solicitada ao Defender.
- Restauração de itens quando o Defender disponibiliza essa ação, com confirmação adicional.
- Atalho para abrir a Segurança do Windows para ações como excluir itens da quarentena.

A lista de quarentena é baseada nos registros do Defender. Itens restaurados ou excluídos ainda podem aparecer no histórico do sistema.

### Histórico e relatórios

- Eventos do Sentinela e do Defender acessíveis no computador, com filtros por ameaças, varreduras, proteção, desempenho e limpeza.
- Consulta dos últimos 30 dias disponíveis.
- Relatório da semana passada ou dos últimos sete dias, com informações de varreduras, ameaças, tratamentos, espaço liberado e resultados de Segurança e Desempenho.
- Exportação do relatório em HTML para abrir no navegador, imprimir ou salvar como PDF.

### Otimização

- Análise e limpeza de arquivos temporários, downloads de atualizações já instaladas, relatórios de erro e Lixeira.
- Arquivos temporários do usuário e do Windows só são considerados depois de 24 horas sem alteração. Arquivos em uso são ignorados.
- Análise de caches de desenvolvimento e sobras de compilação de projetos Flutter, Node.js, .NET e Gradle nas pastas configuradas.
- Análise de cache de navegadores quando eles estão fechados.
- Visualização de pastas maiores para ajudar a identificar o uso de espaço.
- Limpeza de componentes antigos do Windows como opção avançada.

A tela mostra os itens encontrados para você revisar antes de confirmar a limpeza.

### Inicialização

- Consulta de programas configurados para abrir com o Windows, incluindo editora, assinatura e origem quando essas informações estão disponíveis.
- Ativação e desativação de itens compatíveis, mediante confirmação.
- Consulta de tarefas agendadas e serviços de terceiros.
- Aviso quando um novo item passa a iniciar com o Windows.

### Ajustes, bandeja e ajuda

- Preferência para iniciar o Sentinela com o Windows e para mantê-lo na bandeja ao fechar a janela.
- Preferências de avisos de rotina e da consulta automática de atualizações.
- Lembretes de reinício pendente e resumo semanal, quando os avisos de rotina estão ligados.
- Configuração da rotina semanal de varredura completa e das pastas de projetos analisadas.
- Ícone da bandeja com estado visual da proteção e atalhos para ações do programa.
- Área **Sobre e ajuda** com versão, licença, informações do diário e links do criador.

### Atualizações do programa

A consulta automática ao GitHub ocorre no máximo uma vez a cada 24 horas. Em **Ajustes → Geral**, você pode desligá-la ou procurar atualizações manualmente. Quando há uma versão nova, o Sentinela mostra o que mudou. Se você decidir atualizar, ele baixa o instalador em uma pasta protegida e confere o SHA-256 antes de iniciar a instalação.

## Privacidade

O Sentinela lê informações locais necessárias às funções que você usa, como estado do Defender, discos, programas de inicialização, processos e eventos do sistema. Ele guarda configurações, diário, notas e uma referência das exclusões reconhecidas em `%LOCALAPPDATA%\Sentinela`.

O diário, os relatórios e os caminhos de arquivos ficam no seu computador. As conexões do aplicativo com o GitHub servem para consultar versões e, quando você solicita uma atualização, baixar o instalador e o arquivo de verificação.

## Compilação e testes

O projeto usa C#, WPF e .NET 9. O aplicativo e os testes têm como alvo Windows. Para compilar, use um computador Windows com o .NET 9 SDK e, na raiz do repositório, execute:

```powershell
dotnet build Sentinela/Sentinela.csproj -c Release
```

Para rodar a suíte automatizada:

```powershell
dotnet test Sentinela.Testes/Sentinela.Testes.csproj -c Release
```

O instalador MSI é construído com WiX Toolset SDK 5.0.2, restaurado pelo projeto durante a compilação. Em Windows com o .NET 9 SDK e acesso ao NuGet, gere o MSI com:

```powershell
dotnet build Sentinela.Instalador/Sentinela.Instalador.wixproj -c Release
```

O arquivo gerado fica em `Sentinela.Instalador/bin/x64/Release/Sentinela.Instalador.msi`. Para detalhes de desenvolvimento e manutenção, consulte o [LEIAME.md](LEIAME.md), o [CHANGELOG.md](CHANGELOG.md) e o [CONTRIBUTING.md](CONTRIBUTING.md).

## Permissões

O instalador configura a execução por computador e pode solicitar autorização administrativa. Algumas informações e ações, como detalhes avançados dos discos, tratamento de ameaças e limpeza de áreas do Windows, dependem de execução elevada. Sem elevação, a interface informa quando está em modo limitado.

As verificações de configuração são de leitura. Para alterar uma opção do Defender, do firewall ou do Controle de Conta de Usuário, o Sentinela abre a área correspondente do Windows.

## Licença

O Sentinela é distribuído sob a licença **GNU General Public License, versão 3 ou posterior**. Consulte o arquivo [LICENSE](LICENSE). O programa é fornecido sem garantia, conforme os termos da licença.

## Contribuição

Relatos de problemas e propostas de mudança são bem-vindos. Antes de abrir uma issue ou enviar um pull request, leia as orientações em [CONTRIBUTING.md](CONTRIBUTING.md). Não inclua senhas, dados pessoais ou o conteúdo completo do diário em issues públicas. Para falhas de segurança, siga o canal privado descrito no guia de contribuição.

[Relatar um problema](https://github.com/nilknarfsam/sentinela/issues/new/choose)
