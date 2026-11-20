#!/bin/bash
set -e

echo "=========================================================="
echo "🚀 LoopMarket Automated Production Deployment for VPS"
echo "=========================================================="

DOMAIN="${DOMAIN:-loopmarket.in.ua}"
EMAIL="${EMAIL:-loopmarketua@gmail.com}"
APP_DIR="/opt/loopmarket"

# 1. Налаштування файлу підкачки (Swap 2GB)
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
echo "📥 Встановлення системних пакетів (Docker, Nginx, Certbot)..."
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

# 4. Перевірка наявності коду
if [ ! -d "$APP_DIR" ]; then
    echo "❌ Директорія $APP_DIR не знайдена. Спочатку завантажте код проєкту."
    exit 1
fi

cd "$APP_DIR"

# 5. Збірка та запуск контейнера Docker
echo "🐳 Збірка Docker образу LoopMarket..."
docker build -t loopmarket-app .

echo "🛑 Зупинка попереднього контейнера (якщо був)..."
docker stop loopmarket-container 2>/dev/null || true
docker rm loopmarket-container 2>/dev/null || true

echo "▶️ Запуск нового контейнера LoopMarket..."
docker run -d \
  --name loopmarket-container \
  --restart always \
  -p 127.0.0.1:8080:8080 \
  --env-file "$APP_DIR/.env" \
  -e ASPNETCORE_ENVIRONMENT=Production \
  -e SiteBaseUrl="https://$DOMAIN" \
  loopmarket-app

# 6. Налаштування Nginx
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

# 7. Випуск безкоштовного SSL сертифіката (Let's Encrypt)
echo "🔒 Отримання офіційного SSL-сертифіката..."
certbot --nginx -d "$DOMAIN" -d "www.$DOMAIN" --non-interactive --agree-tos -m "$EMAIL" --redirect || {
    echo "⚠️ DNS-записи ще оновлюються у світі. Якщо сертифікат не випустився зараз, запустіть через 5 хвилин команду:"
    echo "certbot --nginx -d $DOMAIN -d www.$DOMAIN --redirect"
}

echo "=========================================================="
echo "🎉 LOOPMARKET УСПІШНО ЗАПУЩЕНО НА СЕРВЕРІ!"
echo "Адреса сайту: https://$DOMAIN"
echo "=========================================================="
