#!/bin/bash
set -e

echo "🚀 Оновлення LoopMarket до останнього коміту..."
cd /opt/loopmarket

git pull origin main

echo "🔨 Перезбірка додатку в Docker..."
docker build -t loopmarket-app .

echo "🔄 Перезапуск сервісу..."
docker stop loopmarket-container 2>/dev/null || true
docker rm loopmarket-container 2>/dev/null || true
docker run -d --name loopmarket-container --restart always -p 127.0.0.1:8080:8080 --env-file /opt/loopmarket/.env -e ASPNETCORE_ENVIRONMENT=Production loopmarket-app

echo "✅ Сайт успішно оновлено та працює!"
