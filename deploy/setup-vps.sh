#!/usr/bin/env bash
# Run as root on a fresh Hetzner CX22 / Ubuntu 24.04 VPS.
# Do NOT put secrets in this file. Fill /etc/tradecop-portal.env on the server.
set -euo pipefail

APP_DIR=/opt/tradecop/portal
PRIVATE_DIR=/opt/tradecop/private
DATA_DIR=/opt/tradecop/portal-data
SERVICE=/etc/systemd/system/tradecopportal.service
USER_NAME=tradecop

apt-get update
apt-get install -y curl ca-certificates caddy

if ! command -v dotnet >/dev/null 2>&1; then
  curl -fsSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh
  chmod +x /tmp/dotnet-install.sh
  /tmp/dotnet-install.sh --channel 10.0 --install-dir /usr/share/dotnet
  ln -sf /usr/share/dotnet/dotnet /usr/bin/dotnet
fi

if ! id -u "$USER_NAME" >/dev/null 2>&1; then
  useradd --system --create-home --home-dir /opt/tradecop --shell /usr/sbin/nologin "$USER_NAME"
fi

mkdir -p "$APP_DIR" "$PRIVATE_DIR" "$DATA_DIR"

cat > /etc/caddy/Caddyfile <<'EOF'
tradecop.ai {
    encode zstd gzip
    reverse_proxy 127.0.0.1:5082
}

www.tradecop.ai {
    redir https://tradecop.ai{uri} permanent
}
EOF

cat > "$SERVICE" <<EOF
[Unit]
Description=TradeCopBot Portal
After=network.target

[Service]
WorkingDirectory=$APP_DIR
EnvironmentFile=/etc/tradecop-portal.env
ExecStart=/usr/bin/dotnet $APP_DIR/TradeCopPortal.dll --urls http://127.0.0.1:5082
Restart=always
RestartSec=5
User=$USER_NAME
Group=$USER_NAME
NoNewPrivileges=true
PrivateTmp=true
ProtectSystem=strict
ReadWritePaths=$DATA_DIR $APP_DIR

[Install]
WantedBy=multi-user.target
EOF

systemctl daemon-reload
systemctl enable --now caddy

echo "Copy the published portal to $APP_DIR"
echo "Copy the Linux LicenseTool and private key to $PRIVATE_DIR"
echo "Create /etc/tradecop-portal.env, then run:"
echo "  chown -R $USER_NAME:$USER_NAME /opt/tradecop"
echo "  chmod 600 /etc/tradecop-portal.env"
echo "  systemctl restart tradecopportal"
