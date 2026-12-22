@echo off
chcp 65001 >nul
title aichatbot deploy config
cd /d "%~dp0"

echo Проверка appsettings.json...
powershell -NoProfile -Command "try { Get-Content -Raw 'appsettings.json' | ConvertFrom-Json | Out-Null; exit 0 } catch { exit 1 }"
if errorlevel 1 (
    echo Ошибка: appsettings.json не является валидным JSON. Загрузка отменена.
    pause
    exit /b 1
)

echo Резервная копия на сервере...
ssh -o BatchMode=yes -i "%USERPROFILE%\.ssh\id_ed25519" root@77.221.154.148 "cp /opt/aichatbot/appsettings.json /opt/aichatbot/appsettings.json.bak"
if errorlevel 1 (
    echo Не удалось подключиться к серверу.
    pause
    exit /b 1
)

echo Загрузка конфига...
scp -o BatchMode=yes -i "%USERPROFILE%\.ssh\id_ed25519" appsettings.json root@77.221.154.148:/opt/aichatbot/appsettings.json
if errorlevel 1 (
    echo Ошибка загрузки.
    pause
    exit /b 1
)

echo Перезапуск бота...
ssh -o BatchMode=yes -i "%USERPROFILE%\.ssh\id_ed25519" root@77.221.154.148 "chmod 600 /opt/aichatbot/appsettings.json && cd /opt/aichatbot && docker compose restart && sleep 3 && docker compose logs --tail 10"

echo.
echo Готово. Для отката: скопируйте appsettings.json.bak обратно.
pause
