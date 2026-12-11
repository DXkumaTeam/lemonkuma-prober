# 与 bot 契约的对齐审计（2026-12-11）

对象：`DXkumaTeam/dxkuma-bot` 的 `docs/contracts/lemonkuma.md`（dad0b8e 后的版本）。
方法：逐条对照契约文本、`src/` 实现与测试，只看一致性，不改功能。结论按「已对齐 / 缺口 / 观察」分类。

## 逐条结论

| 契约条目 | 结论 | 依据 |
| --- | --- | --- |
| 客户端登记：环境变量、`profile.read`/`records.read`、`sync.trigger` | 已对齐 | `/console` 登记与 scope 勾选；应用身份走 Basic/form |
| 设备授权第 1 步：`subject_ref=ref:<hash>`、可选 `binding_label` | 已对齐 | becb06e，形状校验，裸 hash 落库 |
| 设备轮询：`authorization_pending` / `slow_down`（+5s）/ `access_denied` / `expired_token` | 已对齐 | `TokenGrantService.DeviceCodeAsync`，`OAuthServerTests` |
| 成功后换票、bot 不存 refresh token | 已对齐（观察） | 服务端仍发 refresh token；bot 忽略即可 |
| on-behalf-of：ref 换 5 分钟票、`consent_required` | 已对齐 | `OnBehalfOfAsync`；未知主体统一 `consent_required` |
| on-behalf-of 的 `scope not granted` | 观察 | 返回 `invalid_scope` 而非 `consent_required`；bot 可映射为未绑 |
| 解绑：撤销授权并清 subject | 已对齐 | `/oauth/authorizations/revoke`、`DELETE /oauth/bind/{provider}`，授权版本号递增 |
| `POST /links/lxns/import`、401→NeedsReexchange、不覆盖 OAuth | 已对齐 | db6f7ee；契约第 6 行文字仍称「被持久化阻塞」，需改 |
| `GET /players/me`、`profile`、`bests` | 已对齐 | #21，含掩码与 10 分钟刷新 |
| `records` 分页、`records/all` | 已对齐 | #22，1 基 50 条、all 上限 10000、空数组 |
| `records/{song_id}?song_type`、409 `AMBIGUOUS_SONG` | 已对齐 | #23，契约已同步 |
| `Common` DTO 与 `mayMasked` | 已对齐（观察） | 跨用户 `mayMasked=true`；`MASKED` 绑定 `NeedsPermission`，暂无用户自助隐私开关 |
| 错误信封与九个 code、`request_id` | 部分缺口 | 信封/状态码均实现；鉴权失败的 401/403/429 由 `BearerAuthService` 直写，未进请求日志，见 #26 |
| 401 刷新重试一次、429 不重试 | 已对齐（bot 侧） | 服务端 429 带 `Retry-After` |
| 3 秒超时；5xx/超时单次重试 | **缺口** | HttpClient 默认 100 s；数据会话只在 401 重试，见 #25 |
| 静态数据由 bot 直连 | 不适用（bot 侧） | — |
| 契约测试 mock | 不适用（bot 侧） | — |

## 观察（不单独立票）

1. `/players/me` 对应用令牌按授权行的用户返回，符合 on-behalf-of 语义；对 Personal Token 返回本人。
2. `records/all` 超过 10,000 行时静默截断，响应无总数或截断标记，契约也未约定；如需要可后续加头。
3. 掩码目前没有「用户主动设为私密」的入口；跨用户可见性完全由上游 `NeedsPermission` 决定。
4. 契约列表把 `CONSENT_REQUIRED` 归为错误，但 bot 侧把它当正常流程；服务端行为与 bot 一致，无需改。

## 待办

- #25 数据面 3 秒上游超时与 5xx/超时单次重试。
- #26 鉴权失败响应的 request_id 日志贯通。
- 契约文档：删掉 import「被持久化阻塞」的过期表述，补「records/all 上限 10000」。
