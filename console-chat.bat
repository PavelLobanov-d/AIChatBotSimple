@echo off
chcp 65001 >nul
title aichatbot logs
echo Подключение к 77.221.154.148, просмотр лога. Выход - Ctrl+C.
echo.
ssh -o BatchMode=yes -i "%USERPROFILE%\.ssh\id_ed25519" root@77.221.154.148 "cd /opt/aichatbot && docker compose logs -f --tail 50"
echo.
echo Сессия завершена.
pause
