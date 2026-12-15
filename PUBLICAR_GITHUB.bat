@echo off
REM 1) Crie um repositorio VAZIO no GitHub (ex.: nexus-ai), sem README.
REM 2) Cole a URL dele abaixo e de duplo clique neste arquivo.
set REPO_URL=https://github.com/SEU_USUARIO/nexus-ai.git
git remote remove origin 2>nul
git remote add origin %REPO_URL%
git branch -M main
git push -u origin main
pause
