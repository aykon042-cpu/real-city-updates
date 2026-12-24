# PROJECT FRONTIER — Frontier County

Jogo 3D de mundo aberto original (Unity 6000.3 LTS + URP), mistura de
liberdade urbana e simulação/imersão, sem assets de terceiros protegidos.
Alvo Android (Galaxy S20 FE), escala real, cidade não quadrada.

## Como jogar
- Toque: joystick esquerdo, arrastar direita = câmera, botões contextuais.
- Teclado/mouse: WASD, Shift correr, Espaço pular/freio de mão, E entrar/
  sair do carro, K clima, L avançar hora, Esc menu.
- Missões: siga o objetivo no HUD (posto → fazenda → galpão industrial,
  depois capítulos 4-8, empregos, eventos e minigames).
- Progresso salva automaticamente (dinheiro, missão, hora, posição).
- Combate: 1/2/3 armas, botão direito mirar, clique atirar, R recarregar
  (botões touch MIRAR/ATIRAR). Mapa grande: Tab. Pausa: P. Mudo: M.
- Presets gráficos F1-F5, G ciclo, F3 overlay FPS, F7 gradação,
  F8 layout mobilador, F9 ajuda/diagnóstico, F10 QA. Gamepad suportado.

## Estrutura
- `Assets/Scripts/` núcleo (personagem, câmera, carro, HUD, touch,
  FrontierGame, NpcWalker/TrafficCar/PoliceAI/Animal/MissionMarker) e
  sistemas autoinstaláveis Frontier*: Combat, Interiors, Story, Audio,
  Animation, Performance, Vehicles, World, NpcAI, Weather, Ui, Controls,
  Economy, Minigames, Qa, Art.
- `Assets/Editor/Bootstrap.cs` monta a cena Frontier County por código.
- `tools/build-apk-manual.sh` monta o APK sem Gradle.
- Docs: TECHNICAL_DECISIONS.md, ROADMAP.md, CHANGELOG.md,
  docs/CREDITOS-ASSETS.md.
