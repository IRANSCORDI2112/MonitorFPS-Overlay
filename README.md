# Monitor FPS Overlay

Overlay leve para Windows que mostra FPS, latência, frame time e os sensores da GPU e da CPU por cima do jogo.

![Demonstração da overlay em The Witcher 3](docs/demo.gif)

*Os valores exibidos na demonstração são ilustrativos.* [Vídeo em qualidade maior (MP4)](../../releases/latest/download/demo.mp4)

## Download

Baixe o `MonitorFPSOverlay.zip` em **[Releases](../../releases/latest)**.

## O que mostra

- FPS e latência
- GPU e CPU: uso, temperatura, hot spot e consumo
- VRAM e RAM em uso
- Frame time, com gráfico dos últimos 6 segundos

## Instalação

1. Extraia o ZIP inteiro em uma pasta.
2. Execute `Instalar.bat` e aceite o pedido de administrador.
3. Pressione **Ctrl + F10** para mostrar ou ocultar.

O instalador copia o programa para `C:\Program Files\MonitorFPSOverlay`, cria uma tarefa agendada (para abrir sem pedir permissão toda vez), um atalho na área de trabalho e, se ainda não existir, instala o driver [PawnIO](https://pawnio.eu), usado para ler os sensores da CPU.

O executável não tem assinatura digital, então o Windows SmartScreen pode exibir um aviso.

No ícone perto do relógio dá para trocar a tecla de atalho e a posição do painel. Para remover, execute `Desinstalar.bat` (o PawnIO permanece, pois outros programas podem usá-lo).

## Requisitos

- Windows 10 ou 11 de 64 bits
- Jogo em janela ou tela cheia sem bordas (em tela cheia exclusiva o painel pode não aparecer)

Testado com placa NVIDIA e processador AMD Ryzen. Em outros modelos, os sensores disponíveis podem variar.

## Compilar

`src\compilar.ps1` usa o compilador C# que já vem no Windows e gera `app\MonitorFPSOverlay.exe`.

## Componentes de terceiros

Veja [THIRD-PARTY.md](THIRD-PARTY.md). The Witcher 3 é marca da CD PROJEKT RED; este projeto não tem ligação com ela.