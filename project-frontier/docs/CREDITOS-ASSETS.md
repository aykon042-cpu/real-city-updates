# Créditos dos assets — Real City (Costa Dourada)

Todos os assets abaixo têm licença livre verificada na página/API da fonte em 2026-12-23.
CC0 1.0 Universal = domínio público, uso comercial permitido, sem atribuição obrigatória
(https://creativecommons.org/publicdomain/zero/1.0/). Os créditos ficam registrados mesmo assim.
Nenhum asset é de GTA V/Rockstar/FiveM/Real City/Maré Alta nem traz marca/logo real.

## Carros (GLB, escala real em metros, +Y up, rodas separadas)

Fonte: 3DAssets.dev, kit "Car Park and Road Vehicle Fleet" (design genérico/original,
sem fabricante, emblema ou placa). Licença CC0 1.0 Universal declarada na página de cada modelo.
Otimização aplicada com glTF-Transform: weld + simplify (meshoptimizer) + dedup + dequantize
(remove `KHR_mesh_quantization`, que o Godot 4.8 rejeita). Nós de roda renomeados para
`wheel_fl`, `wheel_fr`, `wheel_rl`, `wheel_rr` (filhos `wheel_*_trim` e `wheel_*_alloy`).
Animações mantidas: `door-open`, `door-close`, `bonnet-open`, `bonnet-close`, `boot-open`,
`boot-close`, `steer`, `wheel-roll`. Sem texturas (materiais PBR por cor): `paint*`, `trim`,
`glass` (alpha 0.28), `interior`, `lightWhite`, `alloy`, `lightAmber`, `lightRed`.
Importação confirmada no Godot 4.8 headless (`--import` sem erro; GLTFDocument err=0 nos 3).

| Arquivo | Modelo original | Página (licença CC0 verificada) | Download | Tris (render) | Tamanho | Dimensões X×Y×Z (m) |
|---|---|---|---|---|---|---|
| `models/car_sedan.glb` | Four-door saloon | https://3dassets.dev/assets/car-park-and-road-vehicle-fleet-saloon-ad831b1f | https://cdn.3dassets.dev/assets/32490/v1/model.glb | 20.356 (orig. 30.280) | 521.780 B (~510 KB) | 2,00 × 1,40 × 4,82 |
| `models/car_suv.glb` | Coupe SUV | https://3dassets.dev/assets/car-park-and-road-vehicle-fleet-coupe-suv-1d7105aa | https://cdn.3dassets.dev/assets/32518/v1/model.glb | 20.952 (orig. 31.452) | 577.796 B (~564 KB) | 2,13 × 1,62 × 4,96 |
| `models/car_sport.glb` | Mid-engine sports car | https://3dassets.dev/assets/car-park-and-road-vehicle-fleet-sports-car-900de487 | https://cdn.3dassets.dev/assets/32495/v1/model.glb | 19.616 (orig. 48.688) | 560.220 B (~547 KB) | 2,14 × 1,33 × 4,62 |

Nós principais (sedan): `saloon`, `saloon_0..6`, `steering`, `door-front/rear-left/right`,
`bonnet`, `boot`, `wheel_fl/fr/rl/rr` (+`_trim`/`_alloy`), `saloon_21/22`.
SUV: idem com raiz `coupe-suv` (boot com `boot/glass` e `boot/paintE`).
Esportivo: raiz `sports-car`, só `door-front-left/right`, `bonnet`, `boot`, rodas idem.
Cores de pintura originais: sedan azul (`paintB`), SUV grafite (`paintE`), esportivo vermelho (`paintC`).

## Texturas PBR 1k (JPG 1024×1024: diffuse + normal OpenGL + roughness)

Fonte: Poly Haven (https://polyhaven.com/license — tudo CC0), via api.polyhaven.com.
Mipmaps ativados nos `.import`; mapas `_nor` marcados como normal map na importação.

| Arquivos | Asset Poly Haven | Autor | Página | Tamanhos (diff/nor/rough) |
|---|---|---|---|---|
| `textures/asphalt_*.jpg` | Asphalt 02 (`asphalt_02`) | Rob Tuytel | https://polyhaven.com/a/asphalt_02 | 731.707 / 1.240.122 / 544.032 B |
| `textures/sidewalk_*.jpg` | Concrete Pavement (`concrete_pavement`) | Charlotte Baglioni | https://polyhaven.com/a/concrete_pavement | 926.197 / 1.184.345 / 475.799 B |
| `textures/facade_*.jpg` | Beige Wall 001 (`beige_wall_001`, reboco) | Dimitrios Savva / Rico Cilliers | https://polyhaven.com/a/beige_wall_001 | 33.074 / 153.434 / 151.256 B |
| `textures/sand_*.jpg` | Coast Sand 01 (`coast_sand_01`) | Rob Tuytel | https://polyhaven.com/a/coast_sand_01 | 960.614 / 1.146.826 / 383.892 B |

## HDRI

| Arquivo | Asset Poly Haven | Autor | Página | Licença | Resolução | Tamanho |
|---|---|---|---|---|---|---|
| `hdri/sky_coast.hdr` | Golden Bay (`golden_bay`) | Greg Zaal | https://polyhaven.com/a/golden_bay | CC0 1.0 | 1k (1024×512) | 1.411.725 B (~1,35 MB) |

Baixado primeiro em 2k (2048×1024, 5,7 MB) e substituído pela versão 1k oficial da Poly Haven
para caber no orçamento mobile do Galaxy S20 FE. Mipmaps ativados no `.import`.

## Observações

- Mint (mint.gg) também foi avaliado: carros CC0 realistas texturizados (~19k tris, ~1,9 MB),
  mas são mesh única estática (sem rodas separadas/animação) e fora de escala (~1,9 m de
  comprimento) — por isso a frota da 3DAssets.dev foi preferida para gameplay.
- Os carros da 3DAssets.dev são estilizados (flat shading, sem textura); o ganho é escala real,
  rodas/portas/capô animados e arquivo leve. Se o visual pedir mais realismo, trocar por Mint
  exige separar rodas manualmente.
- `KHR_materials_transmission` (vidro) permanece no GLB como extensão opcional; o Godot ignora
  sem erro e o vidro usa alpha blend (0,28).


## Rodada 3 — Mint (híbrido)

`models/car_mint_sedan.glb`: Silver Sedan Car, https://mint.gg/free-3d-models/silver-sedan-car,
CC0 1.0 verificado na página (inclui texturas; CC0 não cobre trademark — grade reconhecível,
não usar como logo). Original: 19.736 tris, 2.008.392 B, 1 mesh/1 material, 3 texturas
2048², sem interior/portas/animações. Processado: rodas separadas por conectividade soldada
(`wheel_fl/fr/rl/rr`), escala real 4,60×2,01×1,52 m, texturas 1024/512/512, 1.037.120 B.
Usado como sedã premium estacionado e no tráfego. O carro do jogador continua o esportivo
3DAssets.dev porque tem porta animada, interior e volante (núcleo do entrar/sair).
Também avaliados e não usados: Yellow Sports Car (rodas fundidas, 1 ilha), White Crossover
SUV e Grand Tourer Coupe (5 ilhas, candidatos futuros). Critério de triagem Mint: 5 ilhas.

## Rodada 14 — modelos realistas prontos (CC0)

Personagens rigados (walk/run) Grab3D, CC0 1.0 verificado nas páginas em
2026-12-23; originais ~300 mil tris/13-14 MB, otimizados com
glTF-Transform (weld+simplify ratio 0,12 = 36 mil tris + texturas 2048 (folga de 60 FPS medida no aparelho)):
- `models/char_rafa.glb` — Man in T-Shirt: https://grab3d.com/models/characters/man-in-t-shirt/
- `models/char_lia.glb` — Business Woman: https://grab3d.com/models/characters/business-woman/
- `models/char_mecanico.glb` — Mechanic: https://grab3d.com/models/characters/mechanic/
Uso: pele realista perto da câmera (<32 m); procedural leve longe (LOD).

Carros Mint CC0 1.0 (https://mint.gg/free-3d-models/category/cars),
texturizados PBR, rodas separadas por conectividade soldada
(`wheel_fl/fr/rl/rr`), texturas 2048:
- `models/car_mint_gt.glb` — Grand Tourer Coupe (19.884 tris):
  https://mint.gg/free-3d-models/grand-tourer-coupe
- `models/car_mint_suv.glb` — Black Coupe SUV (19.318 tris):
  https://mint.gg/free-3d-models/black-coupe-suv

Prédios Grab3D CC0 1.0 (versões light, texturas 1024):
- `models/building_block.glb` — City Block Filler:
  https://grab3d.com/models/buildings/city-block-filler/
- `models/building_beach_house.glb` — Luxury Beach House:
  https://grab3d.com/models/buildings/luxury-beach-house/

Props Poly Haven CC0 1.0 (api.polyhaven.com, glTF 1k; simplify 0,25 +
texturas 512): `prop_lamp.glb` (street_lamp_01), `prop_hydrant.glb`
(fire_hydrant), `prop_bench.glb` (painted_wooden_bench),
`prop_trash.glb` (metal_trash_can). Páginas: https://polyhaven.com/a/<id>.
Avaliado e rejeitado por peso: modular_urban_apartments_facade
(kit de 147 nós/~89 mil tris após simplify) e island_tree_02 (46 MB).

## Rodada 15 — props Poly Haven CC0 novos
Baixados via api.polyhaven.com (CC0 1.0, https://polyhaven.com/license),
otimizados no Blender (decimate 0,35–0,5 + texturas 512) e exportados GLB:
- `models/prop_barrier.glb` — concrete_road_barrier: https://polyhaven.com/a/concrete_road_barrier
- `models/prop_planter.glb` — planter_box_01: https://polyhaven.com/a/planter_box_01
- `models/prop_seating.glb` — modular_street_seating: https://polyhaven.com/a/modular_street_seating
- `models/prop_table_set.glb` — outdoor_table_chair_set_01: https://polyhaven.com/a/outdoor_table_chair_set_01
Rejeitado por peso: island_tree_01 (bin de 60 MB).
Fontes avaliadas sem uso direto nesta rodada: Godot Asset Library, itch.io
gratuito, OpenGameArt, ambientCG (CC0), Kenney/Quaternius (CC0, estilo
low-poly abaixo dos modelos atuais), Sketchfab CC0/CC-BY (exige crédito
por modelo; Grab3D/Mint CC0 já cobrem personagens/carros/prédios).
