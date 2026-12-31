# L-Advanced-Connect

Clone do L-Connect 3 em WPF/.NET 8. A disposição, as medidas e o protocolo foram estudados com o REA; o código,
os ícones e os textos são próprios. Não inclui ficheiros da Lian Li.

    dotnet build LAdvancedConnect.sln
    dotnet test tests\LAdvancedConnect.Tests
    dotnet publish src\LAdvancedConnect -c Release -o dist

`L-Advanced-Connect.exe --no-prompt` abre normalmente sem pedir administrador. Só corre uma cópia: a segunda mostra a janela da primeira.

`L-Advanced-Connect.exe --shot <pasta>` guarda uma imagem de cada página sem falar com os dispositivos.

| Parte | Estado |
|---|---|
| Informação do sistema, especificações | Feito. Ver sensores abaixo |
| Universal Screen 8.8" (sensores, relógio, imagem, brilho, 180°) | Feito; o ecrã aceitou sensores, relógio e brilho (`--screen-test <log>`). Imagem própria e rotação por testar no ecrã |
| Perfis de ventoinhas | Feito; atuam através do L-Wireless |
| Iluminação rápida (30 efeitos; OpenRGB abre com o programa) | Feito. Testado no teclado e no rato (`--light-test <log>`); e nas memórias (como administrador) |
| Temas do ecrã 8.8", com filtro horizontal/vertical e importação ZIP | Feito; os 34 temas locais abrem (`--theme-shot <pasta>`). Vídeo por testar no ecrã |
| L-Wireless: lista, velocidades, perfis | Feito com testes simulados; por testar nos dispositivos (`--wireless-list <log>` só lê) |
| Temperatura, potência e frequência do CPU, ventoinhas da motherboard | Exigem administrador, que o programa pede ao abrir (Definições); por testar |
| Luzes sem fios, luzes do ecrã 8.8", ligações ARGB da motherboard | Feito com testes simulados; por testar nos dispositivos |
| Efeitos por dispositivo ou zona, Voice, editor de temas, FPS, temperatura da água | Por fazer |
| HydroShift II LCD-C (ecrã) | Feito, por testar no ecrã real: sensores, relógio, imagem, temas 480×480, brilho e rotação |
| HydroShift II (ventoinhas do radiador) | Feito e testado no dispositivo: perfis na página L-Wireless. Mínimos, suavização, reenvio a cada segundo e 100 % sem temperatura do CPU durante 5 s são iguais aos do lian-li-linux ; mas as do radiador nunca param (mínimo 10 %). O programa envia o sinal de presença a cada segundo; sem ele, voltam à velocidade própria ao fim de uns 10 s |
| HydroShift II (velocidade da bomba) | Feito como no lian-li-linux, com testes simulados; por testar na bomba real. Desligado até escolher um perfil na página L-Wireless. 0 a 100 % são 1600 a 2500 RPM (LCD-C) ou 3200 (LCD-S); sem temperatura do CPU durante 5 s, fica no máximo. O mesmo comando leva brilho, rotação e tema do ecrã |
| Pré-visualização das luzes | Feito: mostra o dispositivo escolhido, com cada LED no seu lugar |
| Modo de emergência (azul e vermelho) | Feito, desligado por omissão: Settings, limites de CPU e GPU. Testado nas luzes com o botão de teste, não com calor real |
| RPM animadas e página About | Feito |
| Fechar a janela: fechar tudo (por omissão) ou continuar no tray | Feito e testado: Settings. Não há serviço Windows; ventoinhas, luzes e ecrãs correm no próprio programa. Fechar tudo termina também o OpenRGB |
| Arrancar minimizado | Feito, desligado por omissão: Settings. Vale para todos os arranques: abre no tray, se estiver ativo, ou na barra de tarefas. Abrir o programa outra vez mostra a janela |
| Repor o conteúdo dos ecrãs ao abrir | Feito e testado nos dois ecrãs: volta o que estava aplicado, até carregar em Stop. Se o ecrã falhar, tenta de novo a cada 15 s |
| Voltar a ligar ao OpenRGB | Feito; testado só com um servidor simulado. Se faltar ou cair, tenta de novo com intervalos de 2 s a 5 min, e o efeito volta |
| Log com limites | Feito: Settings, "Keep a log". Por omissão 256 KB e 30 linhas em 10 minutos; desligado, também desliga o log do OpenRGB |

GIF animados e vídeos são convertidos com `ffmpeg` e tocam em ciclo nos dois ecrãs (por testar no ecrã real).

`installer\build.ps1` cria `installer\output\L-Advanced-Connect-Setup.exe` (Inno Setup 6; traz o .NET e o OpenRGB).
O ffmpeg não vem incluído: se faltar, o programa pergunta ao abrir (ou em Settings), descarrega a versão 9.1 do gyan.dev, confirma o SHA-256 e instala-a. Com direitos de administrador, só usa o que está em pastas protegidas, e não o do PATH.
A pasta `components`, ao lado do instalador, é opcional: temas e letras do L-Connect 3 (só para uso próprio) e o driver PawnIO.

O L-Connect 3 já não é preciso. Se estiver instalado, tem de estar fechado, com os seus serviços. Os temas dele são lidos da
instalação ou da cópia em `%LOCALAPPDATA%\L-Advanced-Connect\l-connect`.

A iluminação usa `vendor\OpenRGB\OpenRGB-HyperX.exe`, copiado para todas as compilações (GPL-2.0), compilado a partir do repositório original,
https://gitlab.com/CalcProgrammer1/OpenRGB, com suporte acrescentado para dois dispositivos HyperX. O código alterado está em https://github.com/amr0th/OpenRGB (ramo `main`; cópia local em `D:\Projects\OpenRGB`). O nome não pode ser `OpenRGB.exe`, porque o L-Connect 3 fecha os programas com esse nome.

O repositório não inclui `vendor\` (binários), `publish\` nem `installer\output\`. Numa cópia nova é preciso repor
`vendor\OpenRGB` antes de compilar. `vendor\ffmpeg` só serve para o teste de vídeo e é opcional.

## GitHub Actions

`.github/workflows/ci.yml` corre os testes em cada pull request e, em cada push para `main`, gera também o instalador, que fica nos
artefactos dessa execução durante 30 dias. Actions > CI > Run workflow faz o mesmo a partir de qualquer ramo.

Para publicar uma release: subir `<Version>` no `LAdvancedConnect.csproj`, fazer commit e enviar uma tag igual, por exemplo
`git tag v0.9.0` e `git push origin v0.9.0`.

O OpenRGB vem do ficheiro `OpenRGB.win.amd64.zip` de uma release de https://github.com/amr0th/OpenRGB/releases.
Para usar a mais recente, `installer\update-openrgb.ps1` (ou `-Release <tag>` para outra): atualiza o `ci.yml`, o SHA-256 e
`vendor\OpenRGB`, e guarda a pasta anterior em `vendor`. Numa cópia nova,
`installer\restore-openrgb.ps1 <OpenRGB.win.amd64.zip>` repõe `vendor\OpenRGB`. O teste de vídeo não verifica nada se o runner não tiver `ffmpeg`.

As falhas de arranque e as quedas do OpenRGB ficam em `%LOCALAPPDATA%\L-Advanced-Connect\log.txt`; o estado do OpenRGB aparece no fundo do menu.
A interface é em inglês.

## Licença

O código deste repositório tem a licença MIT (ver [LICENSE](LICENSE)). O OpenRGB, o FFmpeg e as bibliotecas mantêm as suas próprias
licenças, indicadas em [THIRD-PARTY.txt](THIRD-PARTY.txt).
