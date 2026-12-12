# Lemonkuma Prober

maimai DX 的独立数据源（Prober）：以 OAuth 2.1 授权服务器承接第三方应用，向上游 DivingFish / Lxns
拉取与推送数据，对外提供 REST 与内嵌 MCP。生态定位与边界见 [CONTEXT.md](CONTEXT.md) 与 `docs/adr/`。

- REST 数据面：`/players/**`，错误体统一为 `{code,message,request_id,details?}`。
- 授权服务器：`/oauth/**`、`/.well-known/*`；浏览器页面在独立前端仓（ADR-0009），部署镜像内置其构建产物。
- MCP：`/mcp`（与 REST 共用同一套 Bearer 校验与 scope）。
- 健康检查：`/health`（含数据库）。

## 前置

- .NET SDK 10（本机开发）或 Docker + Docker Compose（部署）。
- PostgreSQL 17。测试会自行起 SQLite，开发/生产只用 PostgreSQL（ADR-0008）。
- 两家上游的 OAuth 客户端凭据（只要一家就留空另一家）。

## 本地开发

```bash
export ConnectionStrings__Postgres="Host=localhost;Database=lemonkuma;Username=postgres"
dotnet tool restore
dotnet ef database update --project src
dotnet run --project src --urls http://localhost:8080
```

当前是**占位登录**：后端把请求头 `X-Kuma-User`（用户 id 或显示名）当作登录态。浏览器页面
（`/authorize`、`/device`、`/console`、`/bind`）由 `DXkumaTeam/lemonkuma-frontend` 提供，前端按
`docs/frontend-contract.md` 调 `/api/authorize`、`/api/device`、`/api/apps`。本地 `dotnet run` 不带
`wwwroot`（API-only），页面开发在前端仓用 Vite 代理；容器镜像自带前端产物。接入真实登录前，用户行需要手工建：

```sql
INSERT INTO "Users" ("Id", "DisplayName", "CreatedAt")
VALUES (gen_random_uuid(), 'admin', now());
```

以该用户发一枚 Personal Token，再调用数据面验证：

```bash
TOKEN=$(curl -s -X POST localhost:8080/api/personal-token -H "X-Kuma-User: admin" | jq -r .token)
curl localhost:8080/api/me -H "Authorization: Bearer $TOKEN"
```

## 容器部署

```bash
cp .env.example .env   # 填 POSTGRES_PASSWORD、OAuth__AdminUsers__0、上游凭据
docker compose up --build
```

- 镜像内置前端：构建时按 `FRONTEND_SHA`（默认前端仓 main）克隆 `DXkumaTeam/lemonkuma-frontend` 并以
  `BASE_PATH=/v1` 构建，产物放进 `wwwroot`。页面、资产与 API 同容器同源，8080 即整站。
- 首次启动在 `app` 里执行迁移（`Database__MigrateOnStart=true`）；不想让应用动库时可关掉，
  改成发布前 `dotnet ef database update --project src`。
- 端口 8080；就绪探针是 `/health`。
- `keys` 卷挂到 `/app/keys`（`DataProtection__KeysPath`）。**必须持久化**：库里的上游刷新令牌与
  待处理绑定都以数据保护密钥加密，丢卷等于全部作废。Personal Token 只存哈希，不受影响。
- 远程 Linux 的完整部署（Cloudflare DNS + Origin CA、nginx、GHCR 私有镜像）有交互向导：
  `scripts/deploy-47.sh`，在本机 Git Bash 里跑，用 ssh 驱动服务器。

### 反向代理与子路径

应用可挂在域名根，也可挂在前缀下（如 `/v1`）。挂前缀时设置 `Hosting__PathBase=/v1` 与
`OAuth__Issuer=https://<域名>/v1`，前端页面地址、发现文档与 OpenAPI 都会带上它。代理要转发
`X-Forwarded-Proto`/`Host`/`Prefix`；`X-Forwarded-*` 默认只信任回环来源，代理在别的容器或机器时
设 `Hosting__TrustAnyProxy=true`（此时应用端口不要直接暴露）。nginx 例：

```nginx
# 页面与资产都由应用从镜像内置的 wwwroot 提供，代理无需区分路径。
location /v1/ {
    proxy_pass http://app:8080/v1/;
    proxy_set_header X-Forwarded-Proto $scheme;
    proxy_set_header X-Forwarded-Host $host;
    proxy_set_header X-Forwarded-Prefix /v1;
}
# RFC 8414 的插入式发现路径挂在域名根，也要转给应用。
location /.well-known/ {
    proxy_pass http://app:8080/.well-known/;
    proxy_set_header X-Forwarded-Proto $scheme;
    proxy_set_header X-Forwarded-Host $host;
}
```

`/api/*` 与 `/oauth/*` 落在 `/v1/` 之下由应用处理；`Hosting__FrontendBaseUrl` 缺省即发行人地址。
OpenAPI 与发现文档在 `https://<域名>/v1/openapi.json`、`https://<域名>/v1/.well-known/…`；
容器内的 `/health` 探针不受影响。

## 配置

环境变量用双下划线对应配置节（`OAuth__AdminUsers__0` → `OAuth:AdminUsers[0]`）。

| 配置 | 默认 | 说明 |
| --- | --- | --- |
| `ConnectionStrings:Postgres` | `Host=localhost;Database=lemonkuma` | 必填于部署 |
| `OAuth:Issuer` | 按请求推断 | 对外发行人地址；反向代理后必须显式设置，含子路径前缀 |
| `Hosting:PathBase` | 空（域名根） | 反代挂载前缀，如 `/v1`；链接与发现文档会带上它 |
| `Hosting:TrustAnyProxy` | `false` | 信任任意来源的 `X-Forwarded-*`；代理在回环地址外时设 `true` |
| `Hosting:FrontendBaseUrl` | 同 `OAuth:Issuer` | 前端页面（`/authorize`、`/device`、`/console`、`/bind`）的基地址 |
| `Hosting:FrontendDistPath` | `wwwroot` | 前端构建产物目录；目录里没有 `index.html` 时前端托管整体关闭 |
| `OAuth:AdminUsers` | 空 | 控制台里可批准/拒绝待审应用的用户名 |
| `OAuth:ThirdPartyAppsEnabled` | `true` | 置 `false` 只留 Personal Token 自用 |
| `OAuth:UnreviewedAuthorizedUserCap` | `50` | 未审核应用可绑定的用户上限（ADR-0006） |
| `DataProtection:KeysPath` | 框架默认目录 | 密钥环落盘路径 |
| `Database:MigrateOnStart` | `false` | 启动时执行迁移 |
| `Providers:DivingFish:ClientId` / `ClientSecret` | 空 | DivingFish OAuth 客户端 |
| `Providers:Lxns:ClientId` / `ClientSecret` / `RedirectUri` | 空 | Lxns OAuth 客户端 |
| `Providers:RequestTimeoutSeconds` | `3` | 上游数据调用超时；5xx/超时重试一次，429 不重试 |
| `OAuth:PersonalTokenCallsPerMinute` | `120` | Personal Token 每分钟调用上限 |

给第三方应用单独限流见 `OAuth:DataCallsPerUserPerDay`、`OAuth:ExchangesPerAppPerHour` 等 `OAuthOptions`
配置项，默认值即 ADR-0006 的额度。

### 只要自用（关闭第三方）

```bash
OAuth__ThirdPartyAppsEnabled=false
```

`/oauth/token` 的非 Personal Token 请求、`/oauth/device_authorization` 与授权页会被拒绝，`/console` 前端与
`/api/apps` 返回 403 提示；已发出的 Personal Token 不受影响。

## 测试

```bash
dotnet test Lemonkuma.Prober.slnx
```

需要 PostgreSQL 的用例仅在设置 `LEMONKUMA_TEST_POSTGRES` 时启用，缺省走 SQLite。
