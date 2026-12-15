# NEXUS AI

IA pessoal **100% local** para Windows 10/11, inspirada no JARVIS: observa só o que você autoriza, aprende sua rotina,
memoriza, aprende tarefas por demonstração e executa rotinas aprovadas — sem nuvem, sem APIs pagas, sem telemetria.

**Baixar:** aba **Actions → build-windows** → execução mais recente com ✔ → **Artifacts**:
`NexusAI-Setup` (instalador), `NexusAI-portatil` (zip), `NexusAI-exe`, `NexusAI-codigo-fonte`, `relatorio-autoteste`.

| | |
|---|---|
| Instalação | [docs/MANUAL_INSTALACAO.md](docs/MANUAL_INSTALACAO.md) |
| Uso | [docs/MANUAL_USO.md](docs/MANUAL_USO.md) |
| Técnica | [docs/DOCUMENTACAO_TECNICA.md](docs/DOCUMENTACAO_TECNICA.md) |

## Recursos
- **Memória** de curto/longo prazo, episódica e semântica (SQLite nativo + busca por similaridade), com consulta, edição,
  correção, consolidação, exportação e esquecimento. Texto criptografado (AES-256 + DPAPI).
- **Aprendizado contínuo real**: demonstrações → rotinas; padrões recorrentes; hábitos por horário; previsão da próxima
  atividade com confiança; classificador de comandos incremental; aprendizado com erros; métricas medidas.
- **Visão**: só a janela ativa de apps autorizados; detecção de mudança; OCR do Windows; botões/menus/campos via UI Automation;
  reconhecimento de telas já vistas; frequência adaptativa.
- **Automação** (UI Automation + arquivos em pastas permitidas), 4 modos, confirmação de ações importantes,
  **parada de emergência Ctrl+Alt+F12**.
- **Voz** offline do Windows (síntese com voz/velocidade/volume; ditado quando há reconhecedor; palavra-chave).
- **LLM opcional** via llama.cpp (GGUF pequeno), carregado sob demanda e descarregado quando ocioso.
- **Interface** preto/azul neon com núcleo holográfico animado e 12 páginas; dashboard com dados reais.

## Compilar
`powershell -ExecutionPolicy Bypass -File scripts\build.ps1` (requer .NET 8 SDK) — ou deixe o GitHub Actions fazer.
Testes: `dotnet run --project tests/Nexus.Tests -c Release`.
