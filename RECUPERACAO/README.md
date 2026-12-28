# Real City — análise de recuperação (ARM64/Android)

Esta pasta documenta artefatos extraídos do APK de referência para análise técnica.
Ela **não contém uma implementação pronta para execução** e não altera os pacotes PCK usados pelo atualizador.

## Artefatos recuperados

- Desassemblagens AArch64 de funções selecionadas da biblioteca nativa `libmain.so`.
- Índice de símbolos C++ exportados e agrupados por namespace.
- Assinaturas e metadados de métodos encontrados no DEX Android.
- Relatórios de análise estática.

## Funções nativas identificadas

- `re::mundo::Cena::desenharMundo`
- `re::telas::Mapa::rotaGps` e `rota3d`
- `re::veiculo::Veiculo::repousar`
- `re::veiculo::Roda::aderencia`
- `re::personagem::Personagem::matrizDoCorpo`
- `re::rede::Entrada::enviar`
- `re::som::Voip::Boca::ouvir`
- `re::base::chavePlaca`
- `re::telas::Configuracoes::modoSeguro`

## Compatibilidade e estado

O repositório contém atualizações PCK e também a pasta `project-frontier`, identificada como projeto Unity/C#. Os artefatos recuperados vêm de uma biblioteca Android nativa ARM64 e de DEX. Não são scripts Godot `.gd`, cenas `.tscn`, nem código C# compilável.

Por isso, não foram ligados ao carregamento do jogo: fazê-lo sem reconstruir as interfaces, dependências e estruturas de dados causaria falhas. Nenhum PCK, manifesto ou arquivo de atualização foi substituído.

## Próxima etapa técnica

1. Confirmar qual projeto é o runtime ativo (PCK/Godot ou Unity/C#).
2. Descompilar e validar os métodos DEX com ferramenta compatível.
3. Converter as rotinas nativas selecionadas em implementações limpas, com testes e contratos equivalentes.
4. Integrar cada implementação na engine real e executar build/QA antes de publicar uma atualização PCK.

**Status:** documentação de recuperação adicionada em branch separada; integração funcional ainda não realizada.
