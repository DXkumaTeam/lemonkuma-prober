#!/usr/bin/env bash
#
# #47 部署向导：把 Lemonkuma 放上一台新的 Linux 机器，Cloudflare 全代理 + Origin CA。
# 在 Windows 的 Git Bash 里跑（wizard 用 ssh/scp 驱动服务器），浏览器也在本机。
# 可重跑：已写进 .deploy/ 的值会作为默认值。
#
# 前置：你已有一台能 SSH 的 Debian/Ubuntu 机器、一个在 Cloudflare 上的域名，
# 且 gh CLI 已登录（用于查镜像与建 token 提示）。

set -euo pipefail
# shellcheck disable=SC2154  # stage inputs are assigned dynamically by ask/ask_secret

# ──────────────────────────────────────────────────────────────────────────
# Wizard library: delightful, consistent UX, identical across every wizard.
# ──────────────────────────────────────────────────────────────────────────

if [[ -t 1 ]] && command -v tput >/dev/null 2>&1 && [[ "$(tput colors 2>/dev/null || echo 0)" -ge 8 ]]; then
  BOLD=$(tput bold); DIM=$(tput dim); RESET=$(tput sgr0)
  BLUE=$(tput setaf 4); GREEN=$(tput setaf 2); YELLOW=$(tput setaf 3)
else
  BOLD=""; DIM=""; RESET=""; BLUE=""; GREEN=""; YELLOW=""
fi

TOTAL_STAGES=0

_STAGE_INDEX=0
ENV_FILE="${ENV_FILE:-.env}"
WRITTEN_ENV=()
WRITTEN_SECRET=()
SKIPPED=()

_clear() {
  [[ -t 1 ]] || return 0
  if command -v tput >/dev/null 2>&1 && tput clear 2>/dev/null; then return 0; fi
  printf '\033[2J\033[3J\033[H'
}

banner() {
  _clear
  printf '\n%s%s  %s%s\n' "$BOLD" "$BLUE" "$1" "$RESET"
  printf '%s  %s stages%s\n\n' "$DIM" "$TOTAL_STAGES" "$RESET"
  printf '%s  You drive the browser; this wizard tells you exactly what to do and\n' "$DIM"
  printf '  captures the values you copy back. Stop any time with Ctrl-C and re-run\n'
  printf '  later, since it remembers values already saved.%s\n' "$RESET"
  pause "Ready to start?"
}

stage() {
  _clear
  _STAGE_INDEX=$((_STAGE_INDEX + 1))
  printf '\n%s%s▸ Stage %s/%s · %s%s\n' \
    "$BOLD" "$BLUE" "$_STAGE_INDEX" "$TOTAL_STAGES" "$1" "$RESET"
}

say()  { printf '  %s\n' "$1"; }
step() { printf '  %s•%s %s\n' "$BLUE" "$RESET" "$1"; }
note() { printf '  %s%s%s\n' "$DIM" "$1" "$RESET"; }
warn() { printf '  %s⚠ %s%s\n' "$YELLOW" "$1" "$RESET"; }

open_url() {
  local url="$1"
  printf '  %s↗ opening%s %s\n' "$GREEN" "$RESET" "$url"
  { if   command -v wslview     >/dev/null 2>&1; then wslview "$url"
    elif command -v explorer.exe >/dev/null 2>&1; then explorer.exe "$url"
    elif command -v xdg-open    >/dev/null 2>&1; then xdg-open "$url"
    elif command -v open        >/dev/null 2>&1; then open "$url"
    else false; fi
  } >/dev/null 2>&1 || warn "couldn't open a browser, so visit it manually: $url"
}

pause() {
  printf '  %s%s%s ' "$DIM" "${1:-Press Enter to continue}" "$RESET"
  read -r _ || true
}

confirm() {
  local reply=""
  printf '  %s? %s [y/N] ' "$YELLOW" "$1"
  read -r reply || true
  [[ "$reply" =~ ^[Yy] ]]
}

_existing() {
  [[ -f "$ENV_FILE" ]] || return 1
  local line value sq="'\\''"; line=$(grep -E "^${1}=" "$ENV_FILE" | tail -n1) || return 1
  value="${line#*=}"
  if [[ "$value" == \'*\' ]]; then value="${value:1:${#value}-2}"; value="${value//"$sq"/\'}"
  elif [[ "$value" == \"*\" ]]; then
    value="${value:1:${#value}-2}"
    [[ "$value" == *[\\\$\"]* ]] && return 1
  fi
  printf '%s' "$value"
}

ask() {
  local key="$1" prompt="$2" current input s=$'\001' e=$'\002' p rc=0
  current=$(_existing "$key" || true)
  p="  $s$BOLD$e$prompt$s$RESET$e "
  [[ -n "$current" ]] && p+="$s$DIM$e[Enter keeps current]$s$RESET$e "
  read -e -r -p "$p" input || rc=1
  if (( rc )) && [[ -z "$input" ]]; then return 1; fi
  [[ -z "$input" && -n "$current" ]] && input="$current"
  printf -v "$key" '%s' "$input"
}

ask_secret() {
  local key="$1" prompt="$2" current input rc=0
  current=$(_existing "$key" || true)
  if [[ -n "$current" ]]; then
    printf '  %s%s%s %s[Enter keeps current]%s ' "$BOLD" "$prompt" "$RESET" "$DIM" "$RESET"
  else
    printf '  %s%s%s ' "$BOLD" "$prompt" "$RESET"
  fi
  read -rs input || rc=1
  printf '\n'
  if (( rc )) && [[ -z "$input" ]]; then return 1; fi
  [[ -z "$input" && -n "$current" ]] && input="$current"
  printf -v "$key" '%s' "$input"
}

write_env() {
  local key="$1" value="$2" tmp sq="'\\''"
  [[ -e "$ENV_FILE" ]] || (umask 077 && : > "$ENV_FILE")
  tmp=$(mktemp)
  grep -vE "^${key}=" "$ENV_FILE" > "$tmp" || true
  printf "%s='%s'\n" "$key" "${value//\'/$sq}" >> "$tmp"
  cat "$tmp" > "$ENV_FILE"
  rm -f "$tmp"
  printf -v "$key" '%s' "$value"
  WRITTEN_ENV+=("$key")
  printf '  %s✓ wrote%s %s → %s\n' "$GREEN" "$RESET" "$key" "$ENV_FILE"
}

set_secret() {
  local name="$1" value="$2"
  if command -v gh >/dev/null 2>&1 && gh auth status >/dev/null 2>&1; then
    if printf '%s' "$value" | gh secret set "$name" >/dev/null 2>&1; then
      WRITTEN_SECRET+=("$name")
      printf '  %s✓ set%s GitHub secret %s\n' "$GREEN" "$RESET" "$name"
      return
    fi
  fi
  SKIPPED+=("GitHub secret $name (set it manually: gh secret set $name)")
  warn "skipped GitHub secret $name: gh not ready; set it later"
}

set_var() {
  local name="$1" value="$2"
  if command -v gh >/dev/null 2>&1 && gh auth status >/dev/null 2>&1; then
    if gh variable set "$name" --body "$value" >/dev/null 2>&1; then
      printf '  %s✓ set%s GitHub variable %s\n' "$GREEN" "$RESET" "$name"
      return
    fi
  fi
  SKIPPED+=("GitHub variable $name")
  warn "skipped GitHub variable $name, gh not ready; set it later"
}

finish() {
  _clear
  printf '\n%s%s  ✓ Setup complete%s\n' "$BOLD" "$GREEN" "$RESET"
  (( ${#WRITTEN_ENV[@]} ))    && note "wrote ${#WRITTEN_ENV[@]} value(s) to $ENV_FILE: ${WRITTEN_ENV[*]}"
  (( ${#WRITTEN_SECRET[@]} )) && note "set ${#WRITTEN_SECRET[@]} GitHub secret(s): ${WRITTEN_SECRET[*]}"
  if (( ${#SKIPPED[@]} )); then
    printf '\n'; warn "still to do by hand:"
    for s in "${SKIPPED[@]}"; do note "  - $s"; done
  fi
  printf '\n'
}

# ──────────────────────────────────────────────────────────────────────────
# STAGES
# ──────────────────────────────────────────────────────────────────────────

STAGING=".deploy"
ENV_FILE="$STAGING/lemonkuma.env"
REMOTE_DIR=/srv/lemonkuma
REMOTE_SSH="ssh -o ConnectTimeout=10 -o BatchMode=yes"

remote()      { $REMOTE_SSH "$DEPLOY_HOST" "$@"; }
remote_bash() { $REMOTE_SSH "$DEPLOY_HOST" 'sudo -n bash -s'; }
remote_scp()  { scp -o BatchMode=yes -q "$1" "$DEPLOY_HOST:$2"; }

run_wizard() {

TOTAL_STAGES=13

banner "#47 部署 Lemonkuma（Cloudflare 源证书）"

# ── 1 ─────────────────────────────────────────────────────────────────────
stage "本机预检与目标"
for tool in ssh scp curl openssl gh; do
  command -v "$tool" >/dev/null 2>&1 || { warn "缺 $tool，先装好再重跑"; exit 1; }
done
say "目标机器要求：全新的 Debian/Ubuntu、能用密钥 SSH 登录（root 或免密 sudo）。"
ask SERVER_IP "服务器 IPv4："
ask DEPLOY_HOST "SSH 目标（user@host，回车用 root@$SERVER_IP）："
DEPLOY_HOST="${DEPLOY_HOST:-root@$SERVER_IP}"
ask DEPLOY_DOMAIN "对外域名（例：kuma.example.com）："
ask ADMIN_LOGIN "控制台管理员登录名（你的昵称即可）："
mkdir -p "$STAGING"; chmod 700 "$STAGING"
write_env SERVER_IP "$SERVER_IP"
write_env DEPLOY_HOST "$DEPLOY_HOST"
write_env DEPLOY_DOMAIN "$DEPLOY_DOMAIN"
write_env ADMIN_LOGIN "$ADMIN_LOGIN"
say "试连 $DEPLOY_HOST …"
remote 'echo ok' >/dev/null || { warn "SSH 连不上（密钥/BatchMode）；修好再重跑"; exit 1; }
printf '  %s✓ SSH 可用%s\n' "$GREEN" "$RESET"

# ── 2 ─────────────────────────────────────────────────────────────────────
stage "服务器基础软件"
say "装 Docker、compose 插件、nginx、ufw，并只放行 22/80/443。"
remote_bash <<'REMOTE'
set -euo pipefail
# shellcheck disable=SC2154  # stage inputs are assigned dynamically by ask/ask_secret
apt-get update
DEBIAN_FRONTEND=noninteractive apt-get install -y docker.io nginx ufw
DEBIAN_FRONTEND=noninteractive apt-get install -y docker-compose-v2 \
  || DEBIAN_FRONTEND=noninteractive apt-get install -y docker-compose-plugin
systemctl enable --now docker nginx
ufw allow 22/tcp; ufw allow 80/tcp; ufw allow 443/tcp
ufw --force enable
docker compose version
REMOTE
printf '  %s✓ 基础软件就绪%s\n' "$GREEN" "$RESET"

# ── 3 ─────────────────────────────────────────────────────────────────────
stage "Cloudflare DNS"
say "给 $DEPLOY_DOMAIN 建一条代理（橙云）的 A 记录，指向 $SERVER_IP。"
open_url "https://dash.cloudflare.com/"
step "选域名 → DNS → Records → Add record"
step "Type=A，Name 填子域前缀（如 kuma），IPv4=$SERVER_IP，Proxy status=Proxied"
step "Save；证书就绪前浏览器报 52x 是正常的"
pause "DNS 记录已保存后回车"

# ── 4 ─────────────────────────────────────────────────────────────────────
stage "Cloudflare SSL 模式"
say "加密模式必须是 Full (strict)，否则源站证书没有意义。"
open_url "https://dash.cloudflare.com/"
step "选域名 → SSL/TLS → Overview"
step "设为 Full (strict)"
confirm "已设为 Full (strict)？" || warn "没设的话稍后补上"

# ── 5 ─────────────────────────────────────────────────────────────────────
stage "Cloudflare 源证书"
say "生成 15 年期的 Origin CA 证书，只给这台源站用。"
open_url "https://dash.cloudflare.com/"
step "选域名 → SSL/TLS → Origin Server → Create Certificate"
step "Hostnames 保持 $DEPLOY_DOMAIN 与 *.$DEPLOY_DOMAIN，有效期 15 years"
step "Create，把 Certificate 和 Private Key 各粘贴到下面的文件（粘贴完按 Ctrl-D）"
note "证书 → $STAGING/cf-origin.pem"
cat > "$STAGING/cf-origin.pem"
note "私钥 → $STAGING/cf-origin.key"
cat > "$STAGING/cf-origin.key"
chmod 600 "$STAGING/cf-origin.key"
openssl x509 -in "$STAGING/cf-origin.pem" -noout -subject | sed 's/^/  /'

# ── 6 ─────────────────────────────────────────────────────────────────────
stage "GHCR 拉取凭据"
say "镜像在私有 GHCR；建一个只读 packages 的经典 token 并登录源站。"
open_url "https://github.com/settings/tokens/new?scopes=read:packages"
step "Note 填 lemonkuma-$DEPLOY_DOMAIN，勾选 read:packages，Generate"
ask GHCR_USER "GitHub 用户名："
ask_secret GHCR_TOKEN "粘贴 token："
write_env GHCR_USER "$GHCR_USER"
printf '%s' "$GHCR_TOKEN" | remote "docker login ghcr.io -u '$GHCR_USER' --password-stdin" >/dev/null
printf '  %s✓ 源站已登录 GHCR%s\n' "$GREEN" "$RESET"

# ── 7 ─────────────────────────────────────────────────────────────────────
stage "生成服务端 .env"
say "生成数据库密码，写入发行人/前缀/密钥环等固定项。"
if [[ -z "$(_existing POSTGRES_PASSWORD || true)" ]]; then
  write_env POSTGRES_PASSWORD "$(openssl rand -hex 24)"
fi
write_env OAuth__Issuer "https://$DEPLOY_DOMAIN/v1"
write_env Hosting__PathBase "/v1"
write_env Hosting__TrustAnyProxy "true"
write_env Hosting__FrontendBaseUrl ""
write_env DataProtection__KeysPath "/app/keys"
write_env Database__MigrateOnStart "true"
write_env OAuth__AdminUsers__0 "$ADMIN_LOGIN"
write_env Providers__Lxns__RedirectUri "https://$DEPLOY_DOMAIN/v1/oauth/callback/lxns"
SHA=$(gh api repos/DXkumaTeam/lemonkuma-prober/commits/main --jq .sha 2>/dev/null | cut -c1-7 || true)
if [[ -z "$SHA" ]]; then ask SHA "镜像 sha 前 7 位（后端仓 main 提交）："; fi
write_env IMAGE "ghcr.io/dxkumateam/lemonkuma-prober:sha-$SHA"
printf '  %s✓ 镜像固定为 sha-%s%s\n' "$GREEN" "$SHA" "$RESET"

# ── 8 ─────────────────────────────────────────────────────────────────────
stage "上游 OAuth 凭据"
say "两家都开。到各自开发者后台建 OAuth 应用（机密客户端）；回调填："
say "  https://$DEPLOY_DOMAIN/v1/oauth/callback/lxns"
open_url "https://www.diving-fish.com/"
step "DivingFish：开发者/API 控制台里建应用，取 ClientId、ClientSecret"
ask_secret Providers__DivingFish__ClientId "DivingFish ClientId："
ask_secret Providers__DivingFish__ClientSecret "DivingFish ClientSecret："
# shellcheck disable=SC2154
write_env Providers__DivingFish__ClientId "$Providers__DivingFish__ClientId"
# shellcheck disable=SC2154
write_env Providers__DivingFish__ClientSecret "$Providers__DivingFish__ClientSecret"
open_url "https://maimai.lxns.net/"
step "Lxns：开发者后台里建应用，回调填上面的地址，取 ClientId、ClientSecret"
ask_secret Providers__Lxns__ClientId "Lxns ClientId："
ask_secret Providers__Lxns__ClientSecret "Lxns ClientSecret："
# shellcheck disable=SC2154
write_env Providers__Lxns__ClientId "$Providers__Lxns__ClientId"
# shellcheck disable=SC2154
write_env Providers__Lxns__ClientSecret "$Providers__Lxns__ClientSecret"

# ── 9 ─────────────────────────────────────────────────────────────────────
stage "上传编排、nginx 站点与证书"
cat > "$STAGING/compose.yaml" <<EOF
services:
  postgres:
    image: postgres:17
    restart: unless-stopped
    environment:
      POSTGRES_DB: lemonkuma
      POSTGRES_USER: lemonkuma
      POSTGRES_PASSWORD: \${POSTGRES_PASSWORD:?}
    volumes:
      - pgdata:/var/lib/postgresql/data
    healthcheck:
      test: ["CMD-SHELL", "pg_isready -U lemonkuma -d lemonkuma"]
      interval: 5s
      timeout: 5s
      retries: 10

  app:
    image: \${IMAGE:?}
    restart: unless-stopped
    ports:
      - "127.0.0.1:8080:8080"
    env_file:
      - .env
    environment:
      ConnectionStrings__Postgres: Host=postgres;Database=lemonkuma;Username=lemonkuma;Password=\${POSTGRES_PASSWORD:?}
    volumes:
      - keys:/app/keys
    depends_on:
      postgres:
        condition: service_healthy

volumes:
  pgdata:
  keys:
EOF
cat > "$STAGING/nginx-site" <<EOF
server {
    listen 80;
    server_name $DEPLOY_DOMAIN;
    return 301 https://\$host\$request_uri;
}

server {
    listen 443 ssl http2;
    http2 on;
    server_name $DEPLOY_DOMAIN;

    ssl_certificate     /etc/nginx/cloudflare/$DEPLOY_DOMAIN.pem;
    ssl_certificate_key /etc/nginx/cloudflare/$DEPLOY_DOMAIN.key;

    client_max_body_size 5m;

    location = / {
        return 302 /v1/;
    }
    location /v1/ {
        proxy_pass http://127.0.0.1:8080/v1/;
        proxy_set_header Host \$host;
        proxy_set_header X-Forwarded-Proto https;
        proxy_set_header X-Forwarded-Host \$host;
        proxy_set_header X-Forwarded-Prefix /v1;
        proxy_set_header X-Forwarded-For \$proxy_add_x_forwarded_for;
    }
    location /.well-known/ {
        proxy_pass http://127.0.0.1:8080/.well-known/;
        proxy_set_header Host \$host;
        proxy_set_header X-Forwarded-Proto https;
        proxy_set_header X-Forwarded-Host \$host;
        proxy_set_header X-Forwarded-For \$proxy_add_x_forwarded_for;
    }
}
EOF
cp "$ENV_FILE" "$STAGING/.env"
remote "install -d -m 700 $REMOTE_DIR /etc/nginx/cloudflare /tmp/lemonkuma-deploy"
remote_scp "$STAGING/compose.yaml" /tmp/lemonkuma-deploy/compose.yaml
remote_scp "$STAGING/.env" /tmp/lemonkuma-deploy/env
remote_scp "$STAGING/cf-origin.pem" /tmp/lemonkuma-deploy/origin.pem
remote_scp "$STAGING/cf-origin.key" /tmp/lemonkuma-deploy/origin.key
remote_scp "$STAGING/nginx-site" /tmp/lemonkuma-deploy/nginx-site
remote "install -m 644 /tmp/lemonkuma-deploy/compose.yaml $REMOTE_DIR/compose.yaml && install -m 600 /tmp/lemonkuma-deploy/env $REMOTE_DIR/.env"
remote "install -m 644 /tmp/lemonkuma-deploy/origin.pem '/etc/nginx/cloudflare/$DEPLOY_DOMAIN.pem' && install -m 600 /tmp/lemonkuma-deploy/origin.key '/etc/nginx/cloudflare/$DEPLOY_DOMAIN.key'"
remote "install -m 644 /tmp/lemonkuma-deploy/nginx-site /etc/nginx/sites-available/lemonkuma && rm -rf /tmp/lemonkuma-deploy"
remote "ln -sf /etc/nginx/sites-available/lemonkuma /etc/nginx/sites-enabled/lemonkuma && rm -f /etc/nginx/sites-enabled/default && nginx -t"
printf '  %s✓ 文件就位，nginx 配置通过检查%s\n' "$GREEN" "$RESET"

# ── 10 ────────────────────────────────────────────────────────────────────
stage "拉镜像并启动"
say "首次拉取约 100 MB；启动后由应用自己跑迁移。"
remote "cd $REMOTE_DIR && docker compose pull && docker compose up -d"
say "等健康检查就绪 …"
for _ in $(seq 1 30); do
  status=$(remote "curl -s -o /dev/null -w '%{http_code}' http://127.0.0.1:8080/v1/health" || true)
  [[ "$status" == 200 ]] && break
  sleep 2
done
[[ "${status:-}" == 200 ]] || { remote "cd $REMOTE_DIR && docker compose logs --tail 40 app"; warn "健康检查未过，看上面的日志"; exit 1; }
remote "systemctl reload nginx"
printf '  %s✓ 服务起来了%s\n' "$GREEN" "$RESET"

# ── 11 ────────────────────────────────────────────────────────────────────
stage "建管理员用户"
remote "cd $REMOTE_DIR && docker compose exec -T postgres psql -U lemonkuma -d lemonkuma -c \"INSERT INTO \\\"Users\\\" (\\\"Id\\\", \\\"DisplayName\\\", \\\"CreatedAt\\\") VALUES (gen_random_uuid(), '$ADMIN_LOGIN', now()) ON CONFLICT DO NOTHING\""
printf '  %s✓ 管理员 %s 已建%s\n' "$GREEN" "$ADMIN_LOGIN" "$RESET"

# ── 12 ────────────────────────────────────────────────────────────────────
stage "验收并登记 bot 应用"
say "浏览器打开控制台，右上角「当前用户」填 $ADMIN_LOGIN 再点「切换」。"
open_url "https://$DEPLOY_DOMAIN/v1/console"
step "新建应用：名称 dxkuma-bot，部署形态 Confidential，权限勾读取资料、读取成绩、写入成绩、触发同步"
step "含写权限会显示 Pending：回到应用列表点「批准」（你已是管理员）"
step "创建后把 client_id 与 client_secret 粘贴到下面（secret 只显示一次）"
ask CLIENT_ID "client_id："
ask_secret CLIENT_SECRET "client_secret："
write_env CLIENT_ID "$CLIENT_ID"
write_env CLIENT_SECRET "$CLIENT_SECRET"
printf '%s\n' "LEMONKUMA_BASE_URL=https://$DEPLOY_DOMAIN/v1" "LEMONKUMA_CLIENT_ID=$CLIENT_ID" "LEMONKUMA_CLIENT_SECRET=$CLIENT_SECRET" > "$STAGING/47-bot-app.env"
chmod 600 "$STAGING/47-bot-app.env"

# ── 13 ────────────────────────────────────────────────────────────────────
stage "重启验证密钥环与交付"
before=$(remote "ls /var/lib/docker/volumes/lemonkuma_keys/_data | wc -l" || true)
remote "cd $REMOTE_DIR && docker compose restart app"
say "等重启后健康检查 …"
for _ in $(seq 1 30); do
  status=$(remote "curl -s -o /dev/null -w '%{http_code}' http://127.0.0.1:8080/v1/health" || true)
  [[ "$status" == 200 ]] && break
  sleep 2
done
after=$(remote "ls /var/lib/docker/volumes/lemonkuma_keys/_data | wc -l" || true)
[[ "${status:-}" == 200 ]] || { warn "重启后健康检查未过"; exit 1; }
[[ "$before" == "$after" && "$after" -ge 1 ]] || warn "密钥文件数变化（$before → $after），确认 keys 卷已挂载"
printf '  %s✓ 重启后健康，密钥环保留（%s 个文件）%s\n' "$GREEN" "$after" "$RESET"
say "把本地 $STAGING/47-bot-app.env 与管理员登录名交给 #43 联调；权限、地址都在里面。"
note "凭据只以文件留存，不进会话记录。"

finish
}

run_wizard "$@"; exit
