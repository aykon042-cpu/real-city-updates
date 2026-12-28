# Recuperação e adaptação — Real City

## Objetivo

Registrar os artefatos obtidos por análise estática do APK Android anterior e mapear, sem substituir arquivos existentes, os comportamentos que podem ser reimplementados no projeto atual do repositório.

## Projeto-alvo encontrado

O código-fonte editável presente neste repositório é `project-frontier`, um projeto Unity 6 LTS + URP em C#. O APK Godot analisado anteriormente contém bytecode `.gdc` compilado, mas não contém o projeto-fonte Godot. Portanto, os artefatos do APK não podem ser copiados diretamente para este projeto Unity.

## Símbolos identificados no binário nativo anterior

- `re::mundo::Cena::desenharMundo`
- `re::telas::Mapa::rotaGps`
- `re::telas::Mapa::rota3d`
- `re::veiculo::Veiculo::repousar`
- `re::veiculo::Roda::aderencia`
- `re::personagem::Personagem::matrizDoCorpo`
- `re::rede::Entrada::enviar`
- `re::som::Voip::Boca::ouvir`
- `re::base::chavePlaca`
- `re::telas::Configuracoes::modoSeguro`

Os nomes acima são símbolos encontrados, não implementações-fonte recuperadas. A semântica exata de cada rotina não pode ser garantida apenas pelo nome.

## Mapeamento para os sistemas atuais

| Comportamento indicado pelo símbolo | Código atual relacionado | Situação |
|---|---|---|
| Mundo/cena | `Assets/Scripts/FrontierWorld.cs` e `Assets/Editor/Bootstrap.cs` | Mundo já é construído proceduralmente; não substituir. |
| GPS/rota | `Assets/Scripts/FrontierUi.cs` | Já possui mapa, destino e rota esquemática pelas vias principais. |
| Física/aderência de veículo | `Assets/Scripts/CarController.cs` e `FrontierVehicles.cs` | Já possui WheelColliders, curvas de fricção, torque e freio. |
| Corpo/personagem | `PlayerController.cs` e `FrontierAnimation.cs` | Movimento e animação procedural já existem. |
| Rede/entrada | Nenhuma implementação de rede equivalente confirmada na inspeção | Não integrar sem protocolo e contrato de dados. |
| Áudio/voz | `FrontierAudio.cs` | Áudio local existe; VoIP não foi confirmado. |
| Chave/placa | Nenhuma implementação equivalente confirmada | Exige especificação funcional antes de implementar. |
| Configuração/modo seguro | `FrontierUi.cs` e sistemas de configuração existentes | Não foi identificada equivalência exata para o símbolo nativo. |

## Regras de integração

1. Preservar a API pública existente de `CarController` e os contratos usados por `FrontierVehicles`, HUD e economia.
2. Não alterar os arquivos PCK nem o manifesto de atualizações durante esta adaptação.
3. Não tratar assembly ARM64, DEX ou bytecode Godot como código C# executável.
4. Reimplementar somente comportamentos cuja função possa ser definida e testada no projeto Unity.
5. Não declarar compatibilidade ou build concluído sem executar Unity 6000.3.31f1 e validar a exportação Android.

## Próximas implementações necessárias

- Revisar a rota GPS existente e validar o cálculo de caminho nas vias reais do mapa.
- Testar a física de aderência e repouso nos veículos existentes, sem duplicar o controlador.
- Definir contratos de rede/VoIP antes de criar qualquer transporte ou protocolo.
- Definir o comportamento esperado de chave/placa e modo seguro antes de codificar.

## Estado

- [x] Repositório e branch de trabalho identificados.
- [x] Projeto Unity editável identificado.
- [x] Símbolos nativos registrados.
- [x] Sistemas atuais relacionados mapeados por inspeção dos arquivos C#.
- [ ] Port de comportamento nativo implementado e validado.
- [ ] Build Android executado e testado.

Este documento é uma análise de compatibilidade e um mapa de integração; não afirma que os métodos nativos originais foram recuperados como código-fonte.
