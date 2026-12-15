# Arquitetura (v0.2)

    src/Nexus.Core   (net8.0, multiplataforma, testado)
      Db · Embed (vetores esparsos por hash) · MemoryStore (4 tipos) · Learner (demos, rotinas, padrões,
      previsão, Naive Bayes incremental, métricas) · Security (Guard/modos/permissões/redação/auditoria) · NexusEngine
    src/Nexus.App    (net8.0-windows, WPF)
      MainWindow (8 abas funcionais) · UiaExecutor (UI Automation) · ActivityTracker (janela ativa, taxa adaptativa)
      Native (user32: janela ativa, atalho global Ctrl+Alt+F12)
    tests/Nexus.Tests  xUnit (22 testes: memória, aprendizado, segurança)
    python-core/       protótipo original validado em Linux (24 testes), mantido como referência

Memória ≠ treinamento de classificador ≠ treinamento de LLM: o app guarda fatos (memória), atualiza
contagens/Naive Bayes (classificadores) e **não** altera pesos de nenhum modelo de linguagem.

## Fora do escopo desta versão (não implementado, não simulado)
LLM local (llama.cpp), OCR, visão computacional (OpenCV), voz (Vosk/Piper), avatar animado, limite de CPU configurável,
criptografia do banco, assinatura digital do .exe.
