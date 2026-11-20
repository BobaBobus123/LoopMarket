#!/bin/bash
set -e

echo "=========================================================="
echo "🚀 LoopMarket Automated Production Deployment for VPS"
echo "=========================================================="

DOMAIN="loopmarket.in.ua"
EMAIL="loopmarketua@gmail.com"

# 1. Налаштування файлу підкачки (Swap 2GB), щоб серверу вистачало пам'яті
if [ ! -f /swapfile ]; then
    echo "📦 Налаштування 2GB Swap пам'яті..."
    fallocate -l 2G /swapfile || dd if=/dev/zero of=/swapfile bs=1M count=2048
    chmod 600 /swapfile
    mkswap /swapfile
    swapon /swapfile
    echo '/swapfile none swap sw 0 0' >> /etc/fstab
    echo "✅ Swap успішно активовано."
fi

# 2. Оновлення та встановлення системних пакетів
echo "📥 Встановлення системних пакетів (Docker, Nginx, Certbot, Git)..."
export DEBIAN_FRONTEND=noninteractive
apt update -y
apt install -y docker.io docker-compose git nginx certbot python3-certbot-nginx curl ufw

systemctl enable --now docker
systemctl enable --now nginx

# 3. Налаштування брандмауера (UFW)
ufw allow 22/tcp || true
ufw allow 80/tcp || true
ufw allow 443/tcp || true
ufw --force enable || true

# 4. Клонування або оновлення репозиторію
APP_DIR="/opt/loopmarket"
echo "📂 Підготовка коду проєкту в $APP_DIR..."
if [ -d "$APP_DIR/.git" ]; then
    cd "$APP_DIR"
    git fetch origin main
    git reset --hard origin/main
else
    mkdir -p "$APP_DIR"
    git clone https://github.com/BobaBobus123/LoopMarket.git "$APP_DIR"
    cd "$APP_DIR"
fi

# 5. Створення робочого appsettings.Production.json
echo "🔐 Налаштування підключення до бази даних та сервісів..."
cat << 'EOF' > "$APP_DIR/TradeStorm.Api/appsettings.Production.json"
{
  "DatabaseProvider": "PostgreSQL",
  "ConnectionStrings": {
    "PostgreSqlConnection": "Host=ep-red-poetry-be9ugz1v-pooler.c-9.us-east-2.aws.neon.tech;Port=5432;Database=neondb;Username=neondb_owner;Password=npg_rW4pUfEG6PBS;SSL Mode=Require;Trust Server Certificate=true;"
  },
  "Authentication": {
    "Google": {
      "ClientId": "161918319902-p7th2a7ntsijpa1986jg4nklp3984st5.apps.googleusercontent.com",
      "ClientSecret": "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"
    }
  },
  "Telegram": {
    "BotToken": "8990313504:AAGUpi64ddFbrAEa8KxR97lJJ2Y-1kz14uY"
  },
  "NovaPoshta": {
    "ApiKey": "bf8900a77c105022ff2ff848cc2a5225",
    "SenderRef": "72d54d56-a7db-11ed-a60f-48df37b921db",
    "SenderContactRef": "72d762b8-a7db-11ed-a60f-48df37b921db",
    "SenderPhone": "380636686292",
    "SenderCityRef": "8d5a9813-391c-11dd-90d9-001a92567626",
    "SenderWarehouseRef": "1ec09d3e-e1c2-11e3-8c4a-0050568002cf"
  },
  "Smtp": {
    "Host": "smtp.gmail.com",
    "Port": 587,
    "User": "loopmarketua@gmail.com",
    "Pass": "diwzozlyntskvqzw",
    "From": "loopmarketua@gmail.com"
  }
}
EOF

# Також копіюємо як appsettings.Local.json
cp "$APP_DIR/TradeStorm.Api/appsettings.Production.json" "$APP_DIR/TradeStorm.Api/appsettings.Local.json"

# 6. Збірка та запуск контейнера Docker
echo "🐳 Збірка Docker образу LoopMarket (це займе 1-2 хвилини)..."
cd "$APP_DIR"
docker build -t loopmarket-app .

echo "🛑 Зупинка попереднього контейнера (якщо був)..."
docker stop loopmarket-container 2>/dev/null || true
docker rm loopmarket-container 2>/dev/null || true

echo "▶️ Запуск нового контейнера LoopMarket..."
docker run -d \
  --name loopmarket-container \
  --restart always \
  -p 127.0.0.1:8080:8080 \
  -v "$APP_DIR/TradeStorm.Api/appsettings.Production.json:/app/appsettings.Production.json:ro" \
  -v "$APP_DIR/TradeStorm.Api/appsettings.Local.json:/app/appsettings.Local.json:ro" \
  -e ASPNETCORE_ENVIRONMENT=Production \
  -e DatabaseProvider=PostgreSQL \
  -e DATABASE_URL="Host=ep-red-poetry-be9ugz1v-pooler.c-9.us-east-2.aws.neon.tech;Port=5432;Database=neondb;Username=neondb_owner;Password=npg_rW4pUfEG6PBS;SSL Mode=Require;Trust Server Certificate=true;" \
  -e TELEGRAM_BOT_TOKEN="8990313504:AAGUpi64ddFbrAEa8KxR97lJJ2Y-1kz14uY" \
  -e SiteBaseUrl="https://$DOMAIN" \
  loopmarket-app

# 7. Налаштування Nginx
echo "🌐 Налаштування зворотного проксі Nginx..."
cat << 'EOF' > /etc/nginx/sites-available/loopmarket
server {
    listen 80;
    listen [::]:80;
    server_name loopmarket.in.ua www.loopmarket.in.ua;

    client_max_body_size 50M;

    location / {
        proxy_pass http://127.0.0.1:8080;
        proxy_http_version 1.1;
        proxy_set_header Upgrade $http_upgrade;
        proxy_set_header Connection "upgrade";
        proxy_set_header Host $host;
        proxy_cache_bypass $http_upgrade;
        proxy_set_header X-Real-IP $remote_addr;
        proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto $scheme;
    }
}
EOF

ln -sf /etc/nginx/sites-available/loopmarket /etc/nginx/sites-enabled/
rm -f /etc/nginx/sites-enabled/default
nginx -t && systemctl reload nginx

# 8. Випуск безкоштовного SSL сертифіката (Let's Encrypt)
echo "🔒 Спроба автоматичного отримання SSL-сертифіката..."
certbot --nginx -d "$DOMAIN" -d "www.$DOMAIN" --non-interactive --agree-tos -m "$EMAIL" --redirect || {
    echo "⚠️ DNS-записи ще оновлюються у світі. Якщо сертифікат не випустився зараз, запустіть через 5-10 хвилин команду:"
    echo "certbot --nginx -d $DOMAIN -d www.$DOMAIN --redirect"
}

echo "=========================================================="
echo "🎉 LOOPMARKET УСПІШНО ЗАПУЩЕНО НА СЕРВЕРІ!"
echo "Адреса сайту: https://$DOMAIN"
echo "=========================================================="
