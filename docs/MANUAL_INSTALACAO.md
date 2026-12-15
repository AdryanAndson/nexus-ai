# NEXUS AI — Manual de instalação

## Requisitos
- Windows 10 (versão 1809 ou mais nova) ou Windows 11, 64 bits.
- ~250 MB livres para o programa + o espaço que você definir para os dados (padrão: limite de 500 MB).
- Não precisa instalar .NET: o executável já vem completo.
- Opcional: llama.cpp + um modelo GGUF pequeno, se quiser conversa livre (veja o fim deste manual).

## Opção 1 — Instalador (recomendado)
1. No GitHub do projeto, abra **Actions → build-windows**, clique na execução mais recente com ✔ verde.
2. Em **Artifacts**, baixe **NexusAI-Setup** e extraia o `.zip` baixado.
3. Execute `NexusAI-Setup.exe`. Não pede administrador (instala só para o seu usuário).
4. Se o Windows SmartScreen avisar "editor desconhecido": o programa não tem assinatura digital paga.
   Clique em **Mais informações → Executar assim mesmo**.

## Opção 2 — Versão portátil (sem instalar)
1. Baixe o artifact **NexusAI-portatil**, extraia numa pasta (pode ser pendrive).
2. Abra `NexusAI.exe`. Os dados ficam na subpasta `dados` ao lado do programa
   (por causa do arquivo `portable.flag`; apague-o para usar `%LOCALAPPDATA%\NexusAI`).

## Opção 3 — Compilar você mesmo
1. Instale o **.NET 8 SDK**.
2. Na pasta do projeto, no PowerShell:
   `powershell -ExecutionPolicy Bypass -File scripts\build.ps1`
3. Resultado em `publish\NexusAI.exe` e `dist\NexusAI-portatil\`. Com o Inno Setup 6 instalado, também gera o instalador.

## Primeira execução
O NEXUS abre no modo **Observador**, com a observação **desligada** e nenhum aplicativo autorizado.
Nada é capturado até você autorizar apps e clicar em **Iniciar observação**. Veja o Manual de uso.

## Recursos opcionais do Windows
- **OCR em português**: Configurações → Hora e idioma → Idioma → Português (Brasil) → Opções →
  instale "Reconhecimento óptico de caracteres" (normalmente já vem).
- **Voz em português**: no mesmo lugar, instale "Conversão de texto em fala". A voz "Maria" aparece em Configurações do NEXUS.
- **Reconhecimento de fala offline**: o Windows só traz reconhecedores clássicos (SAPI) para alguns idiomas.
  Se não houver um em português, o botão "Falar" avisa — a síntese de voz continua funcionando.

## Modelo de linguagem local (opcional)
1. Baixe o llama.cpp em github.com/ggml-org/llama.cpp → Releases → arquivo `...-bin-win-cpu-x64.zip`
   (ou `...-vulkan-x64.zip` para usar a Vega 11). Extraia; o arquivo usado é `llama-server.exe`.
2. Baixe um modelo GGUF pequeno, por exemplo **Qwen2.5-1.5B-Instruct Q4_K_M** (~1 GB) ou
   **Qwen2.5-0.5B-Instruct Q4_K_M** (~400 MB, mais leve).
3. No NEXUS: **Configurações → Modelo de linguagem local**: marque "Usar", aponte os dois arquivos, **Salvar**, **Testar**.
   Com 8 GB de RAM, mantenha o modelo até ~1,5 GB. O NEXUS recusa carregar se não houver RAM livre suficiente.

## Desinstalar
- Instalado: Configurações do Windows → Aplicativos → NEXUS AI → Desinstalar.
- Portátil: apague a pasta.
- Seus dados ficam em `%LOCALAPPDATA%\NexusAI` (ou `dados\`). Apague a pasta para remover tudo.
  Antes, se quiser, use **Privacidade → Exportar memórias**.
