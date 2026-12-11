# 上游对齐检查：DivingFish / Lxns

日期：2026-12-10
上游：`~/source/repos/diving-fish-prober`（main @ `280ec69`，2026-09-30）、`~/source/repos/lxns-prober-docs`（main @ `875e103`，2026-12-08）
本仓库：`src/DivingFish`、`src/Lxns`（端口最后改动 2026-08-20，最初 port 于 2026-07-06）

范围：把本仓库的两套 provider client 与上游当前实现/文档逐端点、逐字段对一遍。只列差异，不评业务价值。

---

## 0. 结论摘要

1. **有死线。** DivingFish 的 `Developer-Token` 与 `/dev/*`、`/query/plate`、`/channel_to_qq` 于 **2027-01-01 00:00 (UTC+8)** 停止服务，之后一律 `410 Gone`。距今天 22 天。`src/DivingFish/DfDeveloperClient.cs`（2026-12-11 已删除，端点并入 Bearer client）整个类都站在死线上，`GetRecordsInVersionAsync` 也在其中。
2. **Bearer 改变的是查询对象的确定方式。** `/player/records` 等 Bearer 端点不再接受 `qq` / `username`，用户由令牌决定。client 的形态要从「一个长生命周期 token + 每次传 qq」改成「每用户短期 token + 换票/缓存」。这是接口语义变化，不是新增参数。
3. **两家上游都已上线 OAuth。** Lxns 于 2025-08-01 上线 OAuth 并明言「旨在替代个人 API 密钥」；DivingFish 的 OAuth 为 `Developer-Token` 的唯一替代方案，且为无浏览器的 bot 准备了设备码。Lxns 还已上线带 OAuth 的远程 MCP 服务器。这直接冲击 ADR-0003（内嵌 MCP）与 ADR-0005（暂缓 OAuth）的前提（0005 已由 ADR-0006 取代）。
4. **两套 client 都落后于各自文档。** DivingFish 缺服务端过滤、ETag、单曲/牌子 Bearer 端点、写 HTML、用户资料类端点；Lxns 缺 OAuth、个人资料端点、套装进度、称号（trophy）类型与一批模型字段。
5. **尚可直连的部分没变。** 公开资源端点（`music_data`、`query/player`、`song/list` 等）与两家的鉴权头（`Import-Token`、`Developer-Token`、`Authorization: <key>`、`X-User-Token`）目前仍然有效。

---

## 1. DivingFish

### 1.1 破裂/死线

| 项 | 上游依据 | 本仓库 | 影响 |
|---|---|---|---|
| `Developer-Token` 整体废弃 | `doc/docs/developer/zh-api-document.md` §2.3；`oauth-migration.md` 顶部 warning | `DfClient.cs:30` 基地址；原 `DfDeveloperClient` 构造头（已删） | 22 天后全部 410 |
| `/dev/player/records` | §2.3 废弃清单 | 原 `DfDeveloperClient.cs:9,12`（已删） | 改 `/player/records`（Bearer） |
| `/dev/player/record` | §2.3 废弃清单 | 原 `DfDeveloperClient.cs:16-31`（已删） | 改 `/player/record`（Bearer，body `music_id`） |
| `/query/plate` | §3.1.8 标注废弃 | 原 `DfDeveloperClient.cs:36-46`（已删） | 改 `/player/plate`（Bearer，body `version` 列表），或并入 `/player/records?version=` |
| 换票后不接受 `qq`/`username` | `oauth-api-document.md` §9 | `DfBearerClient`/`DfPersonalClient` 均不收 qq/username（原 `DfDeveloperClient` 带该入参，已删） | 已改：Bearer 后按令牌身份取数，方法签名无需再传 |
| 401/403/429 语义 | §2.5 错误表；§10 配额 | `DfClient.EnsureSuccessAsync` 只取 `message` | 需要可区分的异常类型（换票、重新授权、退避） |
| 隐私用户不再 403 | `oauth-api-document.md` §9.6 | 上游行为变化，client 无需改 | 语义备忘 |

### 1.2 缺失能力

| 项 | 上游依据 | 说明 |
|---|---|---|
| OAuth 授权服务器客户端 | `oauth-api-document.md` §1、§4、§5 | 发现文档、`/oauth/token`、`/oauth/device_authorization`、`/oauth/revoke`、JWKS |
| on-behalf-of 换票 | §4.3 | `subject=ref:<sha256(client_id:external_id)>`；5 分钟令牌，必须缓存 |
| 设备码绑定 | §4.4、§5、§6.1 | 用户首次绑定/重绑的唯一途径 |
| `/player/records` 服务端过滤 | `zh-api-document.md` §3.1.5「服务端过滤」 | 数值区间、字符串多值、`plate`、`version`、`is_new`；返回 `filters` 回显 |
| `/player/record` | §3.1.6 | Bearer 单曲查询 |
| `/player/plate` | §3.1.8 | Bearer 版本成绩 |
| `/music_data` ETag / `If-None-Match` | §3.1.4 末尾 | 304 省流；当前每次都全量 |
| `/player/update_records_html` | §3.1.12 | 登录/写 scope |
| `/player/profile`、`/player/agreement`、`/player/validate`、`/player/import_token` | §3.1.1–3.1.3 | 账号资料与 Import-Token 轮换 |
| `/player/test_data` | §3.1.5 末尾 | 无鉴权参考数据，适合 fixture |
| `/proxy_meta`、`/vote_box`、`/vote2025/*`、`/maidle/*` | `database/routes/maimai.py:257,958,1209-1248,1134-1207` | 社区功能，优先级低 |
| `/covers` 作为端点 | §3.1.9 | 我们直接拼 `maimai.diving-fish.com/covers`（`Models/Song.cs:58`），未走 API |
| `Sunset` / `Deprecation` 响应头 | `database/app.py:523-531` | 当前忽略，无告警 |

### 1.3 已对齐（无需动）

- 模型字段：`Record` 已有上游当前全部输出字段（含 `cid`）；`BasicInfo` 已有 `release_date` / `is_new`；`Song` 与 `music_data` 结构一致。
- 公开查询：`query/player` 无鉴权路径（`DfResourceClient.cs:12-25`）仍有效；`b50` 参数语义未变。
- `Import-Token` 写路径（`update_records`、`update_record`、`delete_records`）仍被支持，头名未变。

### 1.4 需要留意的实现细节

- `record_json` 不输出 `cid`（`database/models/maimai.py:242-263`），`Record.ChartId` 只在 4.0 版接口里拿得到；mamic 成绩的稳定标识仍要靠 `song_id + level_index`。
- 上游 `query/plate` 的 `verlist` 用 `id` 而非 `song_id`（`platerecord_json`，同上 266-279），与 `SimpleRecord` 的 `id` 一致。
- 掩码（`mask`）仍对 Bearer 生效（§9.6）。

---

## 2. Lxns

### 2.1 缺口

| 项 | 上游依据 | 本仓库 | 说明 |
|---|---|---|---|
| OAuth 令牌端点 | `public/docs/oauth-guide.md` §4；`public/docs/api/oauth.md` | 无 | `POST /api/v0/oauth/token`，JSON 或 form |
| OAuth scope | `oauth-guide.md` 权限表 | 无 | `read_user_profile` / `read_player` / `write_player` / `read_user_token` / `openid` / `profile` / `email` |
| 个人资料 `/api/v0/user/profile` | `api/oauth.md` | 无 | `read_user_profile` |
| 个人密钥 `/api/v0/user/token` | `api/oauth.md` | 无 | `read_user_token` |
| Bearer 头支持 | `api/maimai.md` 顶部 | `LxnsClient` 只发裸 `Authorization` | 需要 `Bearer` 变体 |
| 玩家套装进度 `/{collection_type}/{collection_id}` | `api/maimai.md:332-350` | `LxnsDeveloperClient.cs:85-87` 仍用旧 `/player/{fc}/plate/{id}` | 旧端点已不在文档中 |
| `trophy` 收藏品 | `api/maimai.md:471-515`、`collection_type` 四值 | 无 Trophy 模型、无列表/详情/进度方法 | 既有 `Title : Collection` 但只有 `color` |
| `Song.release_date` | `api/maimai.md:685` | `Models/Song.cs` 无 | |
| `SongDifficulty.release_date` / `locked` | `api/maimai.md:725-726` | `Models/Chart.cs` 无 | |
| `Collection.release_date` | `api/maimai.md:814` | `Models/Collection.cs` 无 | 四种套装都缺 |
| `Bests.standard_selections` / `dx_selections` | `api/maimai.md:146-149` | `Models/Bests.cs` 无 | Selection 10 被静默丢弃 |
| 远程 MCP `/mcp`（OAuth, 15min token / 30d refresh） | `public/docs/mcp.md` | 无 | 与 ADR-0003 直接相关 |

### 2.2 已对齐

- 开发者 API 鉴权仍为 `Authorization: <key>`（`developer-guide.md:90-103`），个人 API 仍为 `X-User-Token`（`:120-128`）；我们两个头都对。
- `/best`、`/bests`、`/bests/ap`、`/score/history`、`/html` 等端点路径与参数已对齐（`LxnsDeveloperClient.cs:23-95`）。
- `POST /player`、`/scores` 的 body 包装已对齐（`{scores: [...]}`、裸 HTML）。
- `Player` 与 `Score` 结构体字段齐全，含 `upload_time`。

### 2.3 需要留意

- 玩家侧四个开关（`allow_third_party_fetch_player` / `fetch_scores` / `fetch_history` / `write_data`）会在关闭时 403，`history`/`trend` 受 `fetch_history` 控制（`developer-guide.md:107-112`）。
- 公共 API 的 `version` 默认值已改为 `24000`（changelog 2026/9/10），我们的调用大多显式传或不传，需要按语义确认。
- 收藏品可被玩家设置为「随机」，开发者每次读到的值会随机变化（`api/maimai.md` Player 提示），不能当作稳定缓存键。

---

## 3. 对既有决策的影响

| ADR | 现状 | 本次发现 |
|---|---|---|
| 0003 内嵌 MCP | 进程内、不出 HTTP | Lxns 已用远程 Streamable HTTP + OAuth 提供 MCP；上游有可直接参照的工具/scope 映射 |
| 0005 → 0006 第三方鉴权 | 原为作用域 API Key，OAuth 暂缓 | 改为 OAuth 2.1（设备码 + on-behalf-of），并记下 Lemonkuma 作为上游客户端的义务（ADR-0007） |
| 0001 同级 Prober | 同级、双向推拉 | 同级的前提下，上游两家的授权模型已经收敛到 OAuth；继续用 dev token 会逐渐不可用 |

---

## 4. 建议的改动顺序

1. **DivingFish OAuth 客户端**（发现文档 + 设备码 + 换票 + refresh + 撤销 + 令牌缓存/退避），`DfBearerClient` 替换原 `DfDeveloperClient`（已删）的读路径与 `GetRecordsInVersionAsync`。
2. **`/player/records` 服务端过滤**，替代整份拉取；`plate`/`version` 参数承接原 `query/plate`。
3. **`Import-Token` 路径保持不动**，只让它与 Bearer 共用解析层。
4. **Lxns OAuth 客户端与 Bearer 个人 client**，`read_user_profile` / `read_user_token` 端点。
5. **Lxns 模型补齐**（`release_date`、`locked`、`selections`、`trophy`、`Collection.release_date`）与套装进度端点。
6. **DivingFish 杂项**：ETag、`update_records_html`、`profile`/`agreement`/`import_token`、`test_data`。
7. **MCP 对照 ADR-0003 重评**：至少把 Lxns 的工具名、scope、错误码作为约定输入。

验收基准：现存调用（limekuma-printer 与 dxkuma-bot 里被抽出的那部分）在 2027-01-01 前能全部切到新路径；无一处仍依赖 `/dev/*` 或 `Developer-Token`。

---

## 5. 未决 / 需要人类确认

- ~~是否现在修改 ADR-0005（服务端也应提供 OAuth，而不仅是客户端接入）~~ — 已决：ADR-0006 取代之，设备码与 on-behalf-of 已写进设计。
- 是否把 `query/player` 的无鉴权路径保留为公开能力（上游保留），还是只走 Bearer。
- DivingFish 未审核应用的授权用户上限为 50（`oauth-api-document.md` §10.3），是否需要走审核。
- Lxns 的 `read_user_token` 是否值得申请（拿到用户个人密钥后可绕过 OAuth 配额）。
