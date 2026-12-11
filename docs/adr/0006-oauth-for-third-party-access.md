# OAuth 2.1 for Third-Party Access, Replacing Scoped API Keys

DivingFish 与 Lxns 的第三方访问都已收敛到 OAuth：DivingFish 用它取代 `Developer-Token`（2027-01-01 起旧端点一律 410），Lxns 明言 OAuth 旨在取代个人 API 密钥，两家都为无浏览器的 bot 留了路（设备码 / 无回调地址授权码）。Lemonkuma 采用同一模型，而不再让第三方贴作用域 API Key：应用有独立身份、用户逐应用授权且可随时撤销、每次调用都能校验 scope，这些是粘贴式密钥无法表达的；而 Lemonkuma 本身作为客户端已经必须实现 OAuth（见 ADR-0007），鉴权与换票基础设施反正要建。

授权服务器内嵌在本服务里，与资源服务器同进程——不是单独的 auth 服务。应用登记时确定部署形态（自行部署为机密客户端、分发给用户为公开客户端），形态决定是否携带 `client_secret`，不符一律 401 `invalid_client`。支持四种 grant：`authorization_code`（PKCE S256 强制，含本机回环回调）、`device_code`（dxkuma-bot 一类无浏览器的消费者与 CLI）、`refresh_token`（轮换制）、以及仅限机密客户端的 `on-behalf-of`（应用凭据 + 用户标识换 5 分钟票，标识写作 `sub:`、`ref:` 或 `username:`；`ref:` 为 `sha256(client_id:external_id)`——`external_id` 取**应用自己的稳定用户主键**，QQ 号这类平台 ID 只放进展示用的 `binding_label`，这样换平台或用户换号都不必重绑，也不必暴露本服务的用户 ID）。授权码 60 秒一次性。`on-behalf-of` 查不到人一律返回 `consent_required`，与用户不存在不作区分，避免成为账号枚举接口。

scope 如下，读权限登记后自动批准，写权限人工审核：`profile.read`、`records.read`、`records.write`、`sync.trigger`。`sync.trigger` 是唯一会让 Lemonkuma 真的去操作玩家在水鱼/落雪账号的 scope，授权页单独展示。授权页默认按用途给预设（「只读成绩的 bot」「需要同步的工具」「完全访问」），可切换成逐项勾选。令牌为 RS256 签名的短时 JWT（5–15 分钟，`on-behalf-of` 为 5 分钟），经 JWKS 在本地验签，必须校验 `iss`/`exp`/`aud`/`scope`；refresh token 30 天有效、每次刷新轮换，用户撤销授权即作废旧 refresh token，access token 最多再活 15 分钟。配额按天：每应用对每用户 200 次、每应用 `1000 + 授权用户数 × 20` 次；换票每用户每小时 60 次、每应用 3000 次；未审核应用授权用户上限 50。

用户自己仍有一枚 Personal Token，用于自部署工具、导入脚本一类「访问自己」的场景，可轮换可撤销，不承担第三方身份。REST 中间件与 MCP 共用同一个授权服务（哈希/JWT 校验 → scope 检查 → 归属解析），不各写一套。自部署实例自带同一套授权服务器，可以关闭第三方注册只留 Personal Token。

## Considered options

- **作用域 API Key（ADR-0005 原方案）——放弃**：粘贴式、实现最省，但没有用户对应用的授权记录，应用身份只是一行自由文本；撤销只能删 key，无法表达「这个应用、这些 scope、这个用户」；应用侧也拿不到可验签的令牌。
- **`Developer-Token` 式万能凭据**：仍不采用，无逐用户同意，泄漏等同全站数据。
- **完整 OIDC（`openid` / `profile`，让第三方用 Lemonkuma 登录）——暂缓**：目前没有消费者需要 Lemonkuma 作为身份提供方，等出现「用 Lemonkuma 账号登录第三方」的真实需求再加，端点与 scope 预留。

## Consequences

- 新增授权服务器、JWKS 轮换、应用控制台、配额统计与撤销页，建设量比 API Key 大。
- 用户的操作从「贴一串字符」变成「走一次授权页 / 设备码」；预设组就是为了把这步压到一屏。
- 应用审核成为运营动作，写 scope 需要人工过。
- 第三方接入文档、MCP 工具与 scope 的映射表成为必须维护的对外契约。

## Addendum: device authorization accepts a subject ref (#24)

`/oauth/device_authorization` also takes `subject_ref=ref:<64 lowercase hex>` when the caller already computed the app-scoped ref; the shape is validated (`invalid_request` 400 otherwise), the `ref:` kind is stripped, and only the bare hash is stored on the device code and later on the authorization, so the existing `on-behalf-of` `ref:` lookup resolves it unchanged. `external_id` remains the fallback when only the caller's internal user id is known.

## Addendum: application console and review (#12)

Self-service registration is a server-rendered `/console`: the logged-in user creates and edits their own applications (name ≤20 characters, description ≤100, optional homepage, deployment kind, at most ten http(s) redirect URIs) and picks scopes. Read-only scope sets are approved immediately; any app holding `records.write` or `sync.trigger` stays `Pending` until a name in `OAuth:AdminUsers` approves it in the same console. A confidential client's secret is shown once (stored hashed); rebuilding it makes the old secret answer `invalid_client`, and deleting the app cascades its authorizations away. Ownership is currently "holds an authorization row for the app", which matches the placeholder login but should become an explicit owner column once a real login lands.

## Addendum: pages move to a separate frontend (ADR-0009)

The console, consent page and device page are no longer server-rendered. The backend keeps only JSON APIs (`/api/authorize`, `/api/device`, `/api/apps`) and the OAuth protocol endpoints; the public page paths `/authorize`, `/device`, `/console`, `/bind` belong to the frontend repo. See ADR-0009 and `docs/frontend-contract.md`.
