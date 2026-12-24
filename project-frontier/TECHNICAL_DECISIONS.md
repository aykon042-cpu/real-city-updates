# Decisões técnicas — PROJECT FRONTIER

## Engine: Unity 6000.3.31f1 LTS + URP
Comparado com Godot 4 (Mobile/Compatibility):
- **Gráficos**: URP entrega PBR, sombras suaves, bloom/ACES e céu procedural
  com desempenho mobile comprovado; Godot Mobile é bom, mas o teto visual
  com modelos CC0 realistas foi maior na Unity neste projeto.
- **Física**: WheelColliders/PhysX para veículos; CharacterController para
  o protagonista. Godot (Jolt) também serve, mas a frota já estava validada.
- **Animação**: Animator/blend trees e IK nativos para evolução futura.
- **Android**: exportação IL2CPP arm64; Gradle não comunica neste ambiente,
  então o APK é montado manualmente (aapt2/javac/d8/zipalign/apksigner)
  a partir do projeto Android exportado — rota reproduzível em
  `tools/build-apk-manual.sh`.
- **Licença**: Unity Personal gratuita, ativada na conta do autor.
- HDRP descartado para Android (pesado demais para o Galaxy S20 FE).

## Identidade
Mundo original **Frontier County**: metrópole costeira, subúrbios, interior/
fazenda, montanhas e zona industrial. Nenhum asset, mapa, personagem ou
missão de GTA V/RDR2 — apenas inspiração de gênero. Modelos/texturas CC0
creditados em `docs/CREDITOS-ASSETS.md`.

## Escala e desempenho
Escala real (personagem 1,8 m, carro ~4,8 m), materiais compartilhados,
LOD por distância planejado, resolução dinâmica e presets de qualidade.
Alvo: Galaxy S20 FE.
