# Lemonkuma Prober

maimai DX 的独立数据源（Prober）：以 OAuth 2.1 授权服务器承接第三方应用，向上游 DivingFish / Lxns
拉取与推送数据，对外提供 REST 与内嵌 MCP。生态定位与边界见 [CONTEXT.md](CONTEXT.md) 与 `docs/adr/`。

- REST 数据面：`/players/**`，错误体统一为 `{code,message,request_id,details?}`。
- 授权服务器：`/oauth/**`、`/.well-known/*`、`/console`。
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

当前是**占位登录**：除 OAuth 授权页外，后端把请求头 `X-Kuma-User`（用户 id 或显示名）当作登录态，
浏览器访问 `/console`、`/oauth/device` 时需用扩展（如 ModHeader）注入同名头。接入真实登录前，
用户行需要手工建：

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

- 首次启动在 `app` 里执行迁移（`Database__MigrateOnStart=true`）；不想让应用动库时可关掉，
  改成发布前 `dotnet ef database update --project src`。
- 端口 8080；就绪探针是 `/health`。
- `keys` 卷挂到 `/app/keys`（`DataProtection__KeysPath`）。**必须持久化**：库里的上游刷新令牌与
  待处理绑定都以数据保护密钥加密，丢卷等于全部作废。Personal Token 只存哈希，不受影响。

## 配置

环境变量用双下划线对应配置节（`OAuth__AdminUsers__0` → `OAuth:AdminUsers[0]`）。

| 配置 | 默认 | 说明 |
| --- | --- | --- |
| `ConnectionStrings:Postgres` | `Host=localhost;Database=lemonkuma` | 必填于部署 |
| `OAuth:Issuer` | 按请求推断 | 对外发行人地址；反向代理后必须显式设置 |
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

`/oauth/token` 的非 Personal Token 请求、`/oauth/device_authorization` 与授权页会被拒绝，`/console` 返回
403 提示；已发出的 Personal Token 不受影响。

## 测试

```bash
dotnet test Lemonkuma.Prober.slnx
```

需要 PostgreSQL 的用例仅在设置 `LEMONKUMA_TEST_POSTGRES` 时启用，缺省走 SQLite。
