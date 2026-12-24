# Changelog
## 1.2.0 — auditoria e expansão profissional (8 frentes)
- Mundo/arte: fachadas com profundidade, ruas com faixas/meio-fio,
  praia com quiosques, vegetação natural, tiling em metros reais,
  gradação mais clara, emissão de fachada só à noite.
- Veículos: física reescrita (curva de torque, arrasto, Ackermann,
  drift com freio de mão touch, anti-rolagem), entrada/saída segura,
  dano por impulso, trânsito/polícia justos (busca, última posição).
- Personagem/câmera/combate: movimento FPS-independente, agachar,
  vault, nadar, câmera cinematográfica com colisão, hitmarker, mãos.
- NPCs/animais: rotinas, travessia olhando, fuga correta, manada.
- História/save: save v2 atômico com checksum e restauração de
  posição, capítulos balanceados (casa alcançável no Cap. 6).
- Interiores/economia: garagem, vida nos interiores, exploits de
  juros/reparo corrigidos, neon/aerofólio/fumê.
- UI/controles: toque sem atravessar botões, mapa que bloqueia,
  pausa touch completa, joystick flutuante, gamepad Start/Select.
- Performance/QA/clima/áudio: startup escalonado, presets Mali-G77,
  modo seguro sem briga de renderScale, áudio com motor touch.
## 1.1.0 — equipe completa + correção de abertura
- CORREÇÃO: scripts de atores (NPC/trânsito/polícia/animal/missão)
  estavam num arquivo único com nome divergente e viravam "missing
  script" na cena; separados em arquivos próprios e cena reconstruída.
- CORREÇÃO: prédios internos com altura negativa (módulo de negativo).
- Estabilidade: OpenGLES3 antes de Vulkan no Android (Mali), rebuild
  limpo exportação+IL2CPP+APK, QA runtime com modo seguro após
  aberturas mortas, log de exceções e watchdog de startup.
- 16 frentes novas: combate/armas, interiores/propriedades, história
  Cap. 4-8 + empregos + eventos, áudio espacial sintetizado, animações
  procedurais, presets/resolução dinâmica, frota/semáforos/helicóptero,
  mundo/vegetação/rio/ponte/letreiro FRONTIER, NPCs com rotina e
  testemunha, clima dinâmico, mapa grande/GPS/pausa, gamepad/mobilador,
  economia/tuning/banco/roupas, minigames, QA, direção de arte/PBR.
- Testes: FrontierTests 42/42, FrontierQaTests OK (60 pass).
## 1.0.0 — PROJECT FRONTIER (entrega final desta etapa)
- Identidade Frontier County sobre a base Unity validada.
- Regiões novas: subúrbios, zona industrial, fazenda com celeiro/silo.
- Vida: 16 pedestres com rotina/fuga, 8 carros de trânsito que freiam,
  viatura policial com patrulha/perseguição/prisão, 5 cavalos.
- História: Cap. 1-3 jogáveis com recompensas e procurado.
- Economia, estrelas de procurado com despiste, salvamento automático JSON.
- Ciclo dia/noite de 24h e clima dinâmico (chuva/neblina, tecla K/L teste).
- APK Android arm64 v1.0.0 (com.frontier.project).
## 0.3.0 — base Real City Unity (menu/clique/HUD corrigidos)
