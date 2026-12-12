# 前端接口契约（lemonkuma-frontend）

后端只出 JSON，页面由前端仓在同域子路径提供。部署镜像会把前端构建产物内置进 `wwwroot` 并由后端托管（ADR-0009 补充），本地页面开发仍在前端仓用 Vite 代理。登录目前是占位：后端读请求头 `X-Kuma-User`（用户 id 或显示名），由前置代理注入；本地调试可手工带。所有请求与响应均为 `application/json`，除非另注。

## 页面与 API 的分工

| 公共路径（前端） | 后端 API |
| --- | --- |
| `GET /authorize?…` 同意页 | `GET /api/authorize`、`POST /api/authorize` |
| `GET /device?user_code=…` 设备确认页 | `GET /api/device`、`POST /api/device` |
| `GET /console…` 控制台 | `/api/apps…` |
| `GET /bind?status=…` 绑定结果 | 回调本身：`GET /oauth/callback/lxns` |

`/api/authorize` 与 `/api/device` 是给前端页面用的；`/oauth/authorize`、`/oauth/device` 不再由后端提供。协议端点（`/oauth/token`、`/oauth/revoke`、`/oauth/device_authorization`、`/oauth/userinfo`、`/.well-known/*`）仍是后端 JSON/form 契约，不归前端。

## 错误形

除个别端点特别说明外，失败为对应状态码 +：

```json
{ "error": "人可读消息" }
```

`/api/authorize` 的 OAuth 错误例外：回调已注册时返回 200 `{ "redirect": "…" }`，未注册时 4xx `{ "error": "<oauth_error>", "description": "…" }`。

## 同意页

### `GET /api/authorize`

查询参数与 OAuth 授权请求一致：`response_type=code`、`client_id`、`redirect_uri`、`state`、`code_challenge`、`code_challenge_method=S256`、`nonce`（可空）、`scope`（空格分隔）。

成功 200：

```json
{
  "app": { "name": "…", "description": "…或 null" },
  "user": { "displayName": "…或 null" },
  "redirectUri": "https://app.example/callback",
  "state": "…",
  "scope": ["profile.read", "records.read"]
}
```

前端把 `scope` 里的每一项渲染成可取消的勾选框（文案在前端），可附带预设组；`external_id`、`binding_label` 两个可选输入由前端提交。

### `POST /api/authorize`

```json
{
  "responseType": "code",
  "clientId": "lk_…",
  "redirectUri": "https://app.example/callback",
  "state": "…",
  "codeChallenge": "…",
  "nonce": "…",
  "scope": "profile.read records.read",
  "decision": "approve 或 deny",
  "granted": ["profile.read"],
  "externalId": "可空",
  "bindingLabel": "可空"
}
```

200 一律带 `{ "redirect": "…" }`：同意时是带 `code` 的回调地址，拒绝或出错时是带 `error` 的回调地址。前端 `location.assign(redirect)`。勾选为空视作 `invalid_scope`。

## 设备确认页

### `GET /api/device?user_code=XXXX-XXXX`

200 `{ "userCode": "…", "scope": ["…"], "appName": "…或 null" }`；验证码未知 400。

### `POST /api/device`

```json
{ "userCode": "XXXX-XXXX", "decision": "approve 或 deny", "granted": ["…"] }
```

200 `{ "message": "已同意", "state": "Approved" }` 或 `{ "message": "已拒绝", "state": "Denied" }`。
400 验证码无效/过期；401 未登录；403 上限或审核拒绝（`error` 为原因）。失败后该验证码作废（轮询得到 `access_denied`），只能重新发起设备授权。

## 控制台

`GET /api/apps` → `{ "owned": [App], "pending": [App], "admin": false, "notice": null }`（未登录 401）。
`GET /api/apps/new` → `{ "scopes": ["…"], "deploymentKinds": ["Public", "Confidential"] }`。
`GET /api/apps/{id}` → `App`。
`POST /api/apps`（创建，201）与 `POST /api/apps/{id}`（更新，200）体：

```json
{
  "name": "1–20 字",
  "description": "≤100 字，可空",
  "homepage": "≤400 字，可空",
  "deploymentKind": "Public 或 Confidential",
  "redirectUris": ["https://…"],
  "scopes": ["profile.read"]
}
```

`App`：

```json
{
  "id": "guid", "clientId": "lk_…", "name": "…", "description": null, "homepage": null,
  "deploymentKind": "Confidential", "reviewState": "Approved",
  "scopes": ["…"], "redirectUris": ["…"], "secret": null, "notice": null
}
```

- 创建响应与 `POST /api/apps/{id}/secret` 的 `secret` 非空，且只出现这一次（`lks_…`）；其余读取为 `null`。
- 含写 scope 的创建/更新会回到 `Pending`，响应 `notice` 说明；`notice` 也会从 `GET /api/apps?notice=…`、`GET /api/apps/{id}?notice=…` 回显。
- 公开客户端没有 secret，重建返回 400。
- `POST /api/apps/{id}/delete` → 200 `{ "notice": "…" }`。
- `POST /api/apps/{id}/review`（管理员）体 `{ "decision": "approve 或 reject" }` → 200 `{ "notice": "…" }`；非管理员 403。
- 不属于当前用户的应用一律 404。
- 第三方应用关闭的实例上，所有 `/api/apps` 返回 403。

## 注意

- 未登录（缺 `X-Kuma-User` 或查无此人）：同意/设备/控制台相关端点 401。
- 现在没有 cookie 会话，因而没有 CSRF token；接入真实登录后再定前端取用户的方式。
- `Hosting:FrontendBaseUrl` 决定 metadata 的 `authorization_endpoint` 与设备码的 `verification_uri`；两者缺省与发行人同址。
